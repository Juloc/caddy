using Caddy.Proxy;
using Microsoft.Extensions.Hosting;

namespace Caddy.Apps;

public enum AppRound { Nothing, Applied, Blocked, Failed, Busy, Unreachable, Unknown, Stale }

/// <summary>
/// The apply of the apps (ARCHITECTURE.md, section 11): one background worker takes the asks and removals of every app, waits three seconds so that asks of a moment become one apply,
/// and applies at most once a minute. It builds the data from <b>the live revision's data and settings plus the changes of apps only</b>, so the owner's unapplied work never goes along,
/// and runs the ordinary <see cref="ApplyEngine"/> (every step: lock, read live, build, secrets, verify, rollback) as a revision of kind <c>app</c>.
/// If the live proxy has drifted, or the live revision has no settings snapshot yet (an old one), nothing is applied: the asks stay asked ("blocked_by_drift") until the owner acts.
/// </summary>
public sealed class AppApplier(AppStore store, ApplyEngine engine, IRevisionStore revisions, CertificateService? certificates, TimeProvider clock, ILogger<AppApplier> log) : BackgroundService
{
    public static readonly TimeSpan Coalesce = TimeSpan.FromSeconds(3), MinGap = TimeSpan.FromMinutes(1), RetryBlocked = TimeSpan.FromMinutes(1), RetryBusy = TimeSpan.FromSeconds(30), RetryBusyUrgent = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _poke = new(0);
    private int _pending;
    private volatile bool _urgent;
    private volatile bool _blocked;
    private Guid? _blockedLive;

    /// <summary>The apply of apps is blocked right now, for the live revision that is live now (an owner's apply makes a new one and so ends the block).</summary>
    public bool IsBlocked(Guid? liveRevision) => _blocked && _blockedLive == liveRevision;

    /// <summary>Something asked or was removed: look at it soon. <paramref name="urgent"/> (a grant was switched off) skips the waiting.</summary>
    public void Poke(bool urgent = false)
    {
        if (urgent) _urgent = true;
        if (Interlocked.Exchange(ref _pending, 1) == 0) _poke.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Poke();   // asks that were waiting when the app stopped
        var lastApply = DateTimeOffset.MinValue; var lastTrim = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var poked = await _poke.WaitAsync(TimeSpan.FromHours(1), stop);
                if (clock.GetUtcNow() - lastTrim >= TimeSpan.FromHours(1)) { lastTrim = clock.GetUtcNow(); await store.TrimAuditAsync(stop); }
                if (!poked) continue;
                var urgent = _urgent;
                if (!urgent)
                {
                    await WaitUnlessUrgent(Coalesce, stop);
                    if (lastApply + MinGap - clock.GetUtcNow() is { Ticks: > 0 } wait) await WaitUnlessUrgent(wait, stop);
                }
                urgent |= _urgent;   // an urgent poke that came while it waited
                _urgent = false; Interlocked.Exchange(ref _pending, 0);
                var round = await RunRoundAsync(stop);
                if (round is AppRound.Applied or AppRound.Failed) lastApply = clock.GetUtcNow();
                if (round is AppRound.Blocked or AppRound.Unreachable or AppRound.Unknown) Later(RetryBlocked, stop, false);
                else if (round == AppRound.Busy) Later(urgent ? RetryBusyUrgent : RetryBusy, stop, urgent);   // the wait page is wanted before the app stops: an apply that is running is waited for in seconds
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning(e, "The apply of the apps failed");
                Later(RetryBusy, stop);
            }
        }
    }

    private void Later(TimeSpan wait, CancellationToken stop, bool urgent = false) => _ = Task.Delay(wait, stop).ContinueWith(t => { if (t.IsCompletedSuccessfully) Poke(urgent); }, TaskScheduler.Default);

    /// <summary>Waits as <see cref="Task.Delay(TimeSpan, CancellationToken)"/> does, but ends at once when an urgent poke (the wait page, a grant switched off) comes meanwhile.</summary>
    private async Task WaitUnlessUrgent(TimeSpan span, CancellationToken stop)
    {
        var step = TimeSpan.FromMilliseconds(100);
        for (var left = span; left > TimeSpan.Zero && !_urgent; left -= step) await Task.Delay(left < step ? left : step, stop);
    }

    /// <summary>One round: what the apps asked since the live revision, applied as one revision. Public so a test can run it without the waiting.</summary>
    public async Task<AppRound> RunRoundAsync(CancellationToken ct)
    {
        // an owner's apply can seal between reading the live revision and taking the lock: the engine says so (stale_base) and the round is built again from the new live one
        for (var attempt = 0; ; attempt++)
        {
            var round = await RoundAsync(ct);
            if (round != AppRound.Stale) return round;
            if (attempt >= 2) return AppRound.Busy;
        }
    }

    private async Task<AppRound> RoundAsync(CancellationToken ct)
    {
        var rows = await store.AllAppRoutesAsync(ct);
        var marks = await store.MarkedRoutesAsync(ct);   // the wait page (section 15): any route, the owner's too
        var live = await revisions.LiveAsync(ct);
        // an old revision has no settings snapshot, and the first read of a foreign proxy has no data of ours: nothing to build from, so nothing is applied until the owner's next apply
        var settings = live.RevisionId is { } id && !live.Adopt ? await revisions.SettingsAsync(id, ct) : null;
        var data = live.RevisionId is { } id2 && !live.Adopt ? await revisions.DataAsync(id2, ct) : null;
        // nothing of any app and no wait page mark in the tables or in what runs: nothing to do
        if (rows.Count == 0 && marks.Count == 0 && data?.Routes.Any(r => r.Maintenance) != true) { _blocked = false; return AppRound.Nothing; }
        // a row an app asked to delete that never went live goes at once (nothing to take out of the proxy)
        var dead = rows.Where(r => r.RemovalAsked && (data is null || data.Routes.All(x => x.Id != r.Route.Id))).Select(r => r.Route.Id).ToList();
        if (dead.Count > 0) { await store.DeleteRemovedAsync(dead, ct); rows = [.. rows.Where(r => !dead.Contains(r.Route.Id))]; }
        if (rows.Count == 0 && marks.Count == 0 && data?.Routes.Any(r => r.Maintenance) != true) { _blocked = false; return AppRound.Nothing; }
        if (settings is null || data is null) return Block(live.RevisionId, rows.Any(r => Pending(r)) || marks.Count > 0);

        var grants = (await store.GrantsAsync(ct)).ToDictionary(g => g.Id);
        var plan = AppApplyPlan.Build(data, rows, grants.ToDictionary(g => g.Key, g => g.Value.Enabled), marks);
        if (plan.Collided.Count > 0) await store.FailAddedAsync(plan.Collided, AppReasons.NameUnavailable, ct);   // the owner took the name since the ask
        if (plan.Items.Count == 0 && plan.RemovedRouteIds.Count == 0 && (plan.Marks?.Count ?? 0) == 0) { _blocked = false; return AppRound.Nothing; }

        // only wait page marks changed: the actor is the wait page itself (no app made a route change)
        var actor = plan.Items.Count == 0 && plan.RemovedRouteIds.Count == 0 ? RevisionReason.Code("wait") : string.Join(", ", plan.Items.Select(i => grants[i.GrantId].Label).Distinct()) + " (App)";
        var reason = AppApplyPlan.Reason(plan.Items, grants.ToDictionary(g => g.Key, g => g.Value.Name), plan.Marks);
        var result = await engine.ApplyAsync(new ApplyRequest(null, actor, reason, Snapshot: plan.Data, Kind: "app", Settings: settings, AfterSealed: _ => { certificates?.Trigger(); return Task.CompletedTask; },
            ExpectLiveRevision: live.RevisionId, KeepSecretFiles: true, Force: plan.Adopted is { Count: > 0 }), ct);   // a take-over is a history entry even when the proxy runs the same document
        if (!result.Ok)
        {
            switch (result.Error!.Code)
            {
                case "apply.busy": return AppRound.Busy;
                case "apply.stale_base": return AppRound.Stale;
                // the proxy was changed by hand, or the secret files are not what the live revision used (the owner has credentials that are not applied): nothing goes along
                case "apply.drift" or "apply.secrets_changed": return Block(live.RevisionId, true);
                case "proxy.unreachable": return AppRound.Unreachable;
                default: await FailAsync(plan, ct); return AppRound.Failed;   // the proxy would not take it (the build refused it)
            }
        }
        switch (result.Value.State)
        {
            case ApplyState.Applied or ApplyState.NoChanges:
                await store.DeleteRemovedAsync(plan.RemovedRouteIds, ct);   // the app's own writes are in the tables already; the removals go now
                _blocked = false;
                return AppRound.Applied;
            case ApplyState.Unknown: return AppRound.Unknown;
            default: await FailAsync(plan, ct); return AppRound.Failed;   // rejected, rolled back or failed: the proxy runs what it ran before
        }
    }

    private async Task FailAsync(AppPlan plan, CancellationToken ct)
    {
        await store.FailAddedAsync(plan.Added, AppReasons.ApplyFailed, ct);
        if (plan.Adopted is { Count: > 0 } taken) await store.FailAdoptedAsync(taken, ct);   // a route that was taken over goes back to the owner as it was
    }

    private static bool Pending(AppRouteRow r) => r.RemovalAsked || r.Route.Enabled;

    private AppRound Block(Guid? live, bool anything)
    {
        if (!anything) return AppRound.Nothing;
        _blockedLive = live; _blocked = true;
        return AppRound.Blocked;
    }
}
