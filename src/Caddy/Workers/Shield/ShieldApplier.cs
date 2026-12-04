using Caddy.Proxy;
using Microsoft.Extensions.Hosting;

namespace Caddy.Shield;

public enum ShieldRound { Nothing, Applied, Blocked, Failed, Busy, Unreachable, Unknown, Stale }

/// <summary>
/// The automatic apply of new list and country data (ARCHITECTURE.md, section 12), built like milestone 7's <c>AppApplier</c>: it builds from <b>the live revision's data and settings</b>
/// with only the <see cref="Shield"/> replaced (the live choice, the fresh ranges), so the owner's unapplied work never goes along, and runs the ordinary <see cref="ApplyEngine"/>
/// (lock, read live, build, verify, roll back) as a revision of kind <c>shield</c>. It applies only when something really differs from what is live, only when a list or a country rule is on
/// in the live revision, at most once a minute, and never when the live proxy has drifted or the live revision has no settings snapshot (state <c>Blocked</c>: the owner's next apply takes the data).
/// </summary>
public sealed class ShieldApplier(ShieldService shield, ApplyEngine engine, IRevisionStore revisions, CertificateService? certificates, TimeProvider clock, ILogger<ShieldApplier> log) : BackgroundService
{
    public static readonly TimeSpan MinGap = TimeSpan.FromMinutes(1), Tick = TimeSpan.FromHours(1), RetryBlocked = TimeSpan.FromMinutes(10), RetryBusy = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _poke = new(0);
    private int _pending;
    public volatile bool Blocked;

    /// <summary>New data (or a never-block entry): look at it soon.</summary>
    public void Poke() { if (Interlocked.Exchange(ref _pending, 1) == 0) _poke.Release(); }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var last = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _poke.WaitAsync(Tick, stop);   // a poke, or the hourly look (the owner's own addresses change without anything poking)
                Interlocked.Exchange(ref _pending, 0);
                if (last + MinGap - clock.GetUtcNow() is { Ticks: > 0 } wait) await Task.Delay(wait, stop);
                var round = await RunRoundAsync(stop);
                if (round is ShieldRound.Applied or ShieldRound.Failed) last = clock.GetUtcNow();
                if (round is ShieldRound.Blocked or ShieldRound.Unreachable or ShieldRound.Unknown) Later(RetryBlocked, stop);
                else if (round == ShieldRound.Busy) Later(RetryBusy, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogWarning(e, "The automatic apply of the block lists failed"); Later(RetryBusy, stop); }
        }
    }

    private void Later(TimeSpan wait, CancellationToken stop) => _ = Task.Delay(wait, stop).ContinueWith(t => { if (t.IsCompletedSuccessfully) Poke(); }, TaskScheduler.Default);

    /// <summary>One round. Public so a test can run it without the waiting.</summary>
    public async Task<ShieldRound> RunRoundAsync(CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var round = await RoundAsync(ct);
            if (round != ShieldRound.Stale) return round;
            if (attempt >= 2) return ShieldRound.Busy;   // an owner's apply sealed in between: built again from the new live revision
        }
    }

    /// <summary>Does the fresh shield differ from what the live revision runs?</summary>
    public static bool Differs(Shield live, Shield fresh) =>
        live.ListsDigest != fresh.ListsDigest || live.CountriesDigest != fresh.CountriesDigest || !live.Never.SequenceEqual(fresh.Never, StringComparer.Ordinal);

    private async Task<ShieldRound> RoundAsync(CancellationToken ct)
    {
        var live = await revisions.LiveAsync(ct);
        if (live.RevisionId is not { } id) return ShieldRound.Nothing;   // nothing was ever applied
        var settings = live.Adopt ? null : await revisions.SettingsAsync(id, ct);
        var data = live.Adopt ? null : await revisions.DataAsync(id, ct);
        if (settings is null || data is null) { Blocked = true; return ShieldRound.Blocked; }   // an old revision, or a proxy this app has only read: the owner's next apply starts it
        if (settings.Shield is not { } running || running.Lists.Count == 0 && !running.CountriesActive) { Blocked = false; return ShieldRound.Nothing; }
        var fresh = await shield.BuildAsync(ShieldService.ChoiceOf(settings), ct);
        if (!Differs(running, fresh)) { Blocked = false; return ShieldRound.Nothing; }

        var result = await engine.ApplyAsync(new ApplyRequest(null, RevisionReason.Code(RevisionReason.Shield), RevisionReason.Code(RevisionReason.Shield), Snapshot: data, Kind: "shield", Settings: settings with { Shield = fresh },
            AfterSealed: _ => { certificates?.Trigger(); return Task.CompletedTask; }, ExpectLiveRevision: live.RevisionId, KeepSecretFiles: true), ct);
        if (!result.Ok)
        {
            switch (result.Error!.Code)
            {
                case "apply.busy": return ShieldRound.Busy;
                case "apply.stale_base": return ShieldRound.Stale;
                case "apply.drift" or "apply.secrets_changed": Blocked = true; return ShieldRound.Blocked;
                case "proxy.unreachable": return ShieldRound.Unreachable;
                default: log.LogWarning("The automatic apply of the block lists was refused: {Code}", result.Error.Code); return ShieldRound.Failed;   // the build refused it (too large, no data)
            }
        }
        switch (result.Value.State)
        {
            case ApplyState.Applied or ApplyState.NoChanges: Blocked = false; return ShieldRound.Applied;
            case ApplyState.Unknown: return ShieldRound.Unknown;
            default: return ShieldRound.Failed;   // rejected, rolled back or failed: the proxy runs what it ran before
        }
    }
}

/// <summary>
/// Fetches what is due and tells the applier. The country table is not read at the start: a page that shows a country or a build that needs it loads it, and it is dropped after 15 minutes without use. Then every ten minutes it looks at what is due (lists a day after the
/// last try, the country file once a month); a clean-up of unused sets once a day. Nothing here changes the proxy: only <see cref="ShieldApplier"/> does.
/// </summary>
public sealed class ShieldBackground(ShieldService shield, ShieldApplier applier, TimeProvider clock, ILogger<ShieldBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { return; }
        CountryLookup.Loader = () => shield.LoadCountriesAsync(CancellationToken.None);   // the table is read when a page needs a country and dropped when nobody does
        var lastClean = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var changed = await shield.RefreshListsAsync(false, stop);
                var country = await shield.CountriesDueAsync(stop) ? await shield.RefreshCountriesAsync(stop) : false;
                if (changed.Count > 0 || country == true) applier.Poke();
                shield.DropCountriesIfIdle(TimeSpan.FromMinutes(15));
                if (clock.GetUtcNow() - lastClean >= TimeSpan.FromDays(1)) { lastClean = clock.GetUtcNow(); await shield.CleanupAsync(stop); }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogWarning(e, "The refresh of the block lists failed"); }
            try { await Task.Delay(TimeSpan.FromMinutes(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
