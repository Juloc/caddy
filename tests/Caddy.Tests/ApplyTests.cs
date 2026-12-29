using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>A Caddy that can be told to fail at every step: what it runs is only ever a complete document (a refused load changes nothing).</summary>
internal sealed class FakeGateway : IProxyGateway
{
    public string? Running;                                  // canonical JSON, null = no configuration
    public readonly List<(string Json, bool Force)> Loads = [];
    public readonly Queue<Func<FakeGateway, string, LoadResult>> LoadScript = new();
    public bool Reachable = true, CanaryOk = true, ReadBroken, ThrowOnNextRead;   // ThrowOnNextRead: one read throws (what a database error or an expired budget does), the next ones answer
    public Dictionary<string, HttpProbe> Probes = [];
    public Action<FakeGateway>? AfterLoad;

    public Task<Result<string>> ReadConfigAsync(CancellationToken ct, string? adminSocket = null) =>
        ThrowOnNextRead ? Task.FromException<Result<string>>(ThrowOnce()) : Task.FromResult<Result<string>>(!Reachable || ReadBroken ? new Error(ErrorKind.Failed, "proxy.unreachable", "down") : Running ?? "null");

    public Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct, string? adminSocket = null)
    {
        Loads.Add((json, force));
        if (!Reachable) return Task.FromResult(new LoadResult(LoadOutcome.Unknown, "down"));
        var result = LoadScript.Count > 0 ? LoadScript.Dequeue()(this, json) : Apply(json);
        AfterLoad?.Invoke(this);
        return Task.FromResult(result);
    }

    private Exception ThrowOnce() { ThrowOnNextRead = false; return new InvalidOperationException("database error"); }

    public LoadResult Apply(string json) { Running = Canonical.Normalize(json); return new(LoadOutcome.Loaded); }
    public Task<bool> CanaryAsync(ProxySettings s, CancellationToken ct) => Task.FromResult(Reachable && CanaryOk);
    public Task<HttpProbe> ProbeAsync(ProxySettings s, string host, string path, CancellationToken ct) => Task.FromResult(Probes.GetValueOrDefault(host, new HttpProbe(false)));
    public Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class MemoryRevisions : IRevisionStore
{
    public readonly List<(Revision Rev, Snapshot Data, string? Config)> Items = [];
    public readonly List<RevisionStep> Steps = [];
    public readonly Dictionary<Guid, ProxySettings> Settings = [];
    public Guid? LiveId; public string? LiveDigest; public bool FailSeal, LiveIsAdopt; public int Seals;

    public Task<Revision> InsertAsync(NewRevision n, CancellationToken ct)
    {
        var r = new Revision(Guid.CreateVersion7(), DateTimeOffset.UtcNow, n.ActorId, n.ActorName, n.Reason, n.Kind, n.RestoredFrom, n.State, n.ErrorCode, n.ErrorDetail, n.Digest, null, n.Changes);
        Items.Add((r, n.Data, n.ConfigJson));
        if (n.Settings is not null) Settings[r.Id] = n.Settings;
        return Task.FromResult(r);
    }
    public Task AddStepsAsync(Guid id, IReadOnlyList<RevisionStep> steps, CancellationToken ct) { Steps.Clear(); Steps.AddRange(steps); return Task.CompletedTask; }
    public Revision Get(Guid id) => Items.Single(i => i.Rev.Id == id).Rev;
    private void Set(Guid id, Func<Revision, Revision> f) { var i = Items.FindIndex(x => x.Rev.Id == id); Items[i] = (f(Items[i].Rev), Items[i].Data, Items[i].Config); }
    public Task SetStateAsync(Guid id, string state, string? code, string? detail, CancellationToken ct) { Set(id, r => r with { State = state, ErrorCode = code, ErrorDetail = detail }); return Task.CompletedTask; }
    public Task SealAppliedAsync(Guid id, string digest, CancellationToken ct, DateTimeOffset? read = null)
    {
        if (FailSeal) throw new InvalidOperationException("database down");
        Seals++;
        LiveIsAdopt = false;
        Set(id, r => r with { State = "applied", AppliedAt = DateTimeOffset.UtcNow }); LiveId = id; LiveDigest = digest; return Task.CompletedTask;
    }
    public Task<LiveState> LiveAsync(CancellationToken ct) => Task.FromResult(new LiveState(LiveId, LiveDigest, LiveIsAdopt));
    public Task<Snapshot?> DataAsync(Guid id, CancellationToken ct) => Task.FromResult<Snapshot?>(Items.Single(i => i.Rev.Id == id).Data);
    public Task<string?> ConfigAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.Single(i => i.Rev.Id == id).Config);
    public Task<ProxySettings?> SettingsAsync(Guid id, CancellationToken ct) => Task.FromResult(Settings.GetValueOrDefault(id));
    public Task<Revision?> FindUnfinishedAsync(string digest, CancellationToken ct) => Task.FromResult<Revision?>(Items.LastOrDefault(i => i.Rev.Digest == digest && i.Rev.State is "applying" or "unknown").Rev);
    public Task AdoptAsync(Snapshot data, string config, string digest, CancellationToken ct)
    {
        var r = new Revision(Guid.CreateVersion7(), DateTimeOffset.UtcNow, null, "app", "", "adopt", null, "applied", null, null, digest, DateTimeOffset.UtcNow);
        Items.Add((r, data, config)); LiveId = r.Id; LiveDigest = digest; LiveIsAdopt = true; return Task.CompletedTask;
    }
}

internal sealed class FakeLock : IApplyLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct) => await _gate.WaitAsync(0, ct) ? new Release(_gate) : null;
    private sealed class Release(SemaphoreSlim g) : IAsyncDisposable { public ValueTask DisposeAsync() { g.Release(); return ValueTask.CompletedTask; } }
}

internal sealed class FakeData : ISnapshotSource, IProxySettingsSource, ISecretFiles
{
    public Snapshot Data = new([], [], []);
    public bool SecretsChanged; public Error? SecretError; public int Restored, Committed;
    public Task<Snapshot> ReadAsync(CancellationToken ct) => Task.FromResult(Data);
    public ProxySettings Settings = new();
    Task<ProxySettings> IProxySettingsSource.ReadAsync(CancellationToken ct) => Task.FromResult(Settings);
    public bool WouldChangeSecrets { get; set; }
    public Task<Result<SecretSync>> SyncAsync(Snapshot data, ProxySettings settings, CancellationToken ct, bool readOnly = false) =>
        readOnly && WouldChangeSecrets ? Task.FromResult<Result<SecretSync>>(new Error(ErrorKind.Conflict, "secrets.would_change", "x")) :
        Task.FromResult(SecretError is { } e ? (Result<SecretSync>)e : new SecretSync(SecretsChanged, _ => { Restored++; return Task.CompletedTask; }, _ => { Committed++; return Task.CompletedTask; }));
}

/// <summary>The state machine of the apply (TEST-01): what is live after every way a step can fail.</summary>
public class ApplyTests
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private readonly FakeGateway _gw = new();
    private readonly MemoryRevisions _rev = new();
    private readonly FakeData _data = new();
    private readonly FakeLock _lock = new();
    private readonly ApplyEngine _engine;

    public ApplyTests()
    {
        _engine = new ApplyEngine(_gw, _lock, _data, _data, _data, _rev) { UnknownWindow = TimeSpan.FromSeconds(3), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        _data.Data = Snap(Proxy("app"));
    }

    private static DomainData Domain() => new(DomainId, "example.com", "single", true, "http", null, true);
    private static RouteData Proxy(string label, string host = "up", int port = 9000) =>
        new(Guid.CreateVersion7(), DomainId, label, "/", "proxy", 0, true, "inherit", host, port, false, false, false, null, false, null, null, null, null);
    private static RouteData Redirect(string label, string target = "https://example.net/x", bool permanent = true) =>
        new(Guid.CreateVersion7(), DomainId, label, "/", "redirect", 0, true, "inherit", null, null, false, false, false, target, permanent, null, null, null, null);
    private static Snapshot Snap(params RouteData[] r) => new([], [Domain()], r);
    private Task<Result<ApplyOutcome>> Apply(string? expect = null, bool drift = false, bool force = false) =>
        _engine.ApplyAsync(new ApplyRequest(Guid.NewGuid(), "owner", "", expect, drift, force), CancellationToken.None);
    private string Candidate() => ConfigBuilder.Build(_data.Data, new ProxySettings()).Value.Json;
    private string[] StepNames() => [.. _rev.Steps.Select(s => s.Name + ":" + s.State)];

    [Fact]
    public async Task A_good_apply_loads_verifies_and_seals()
    {
        var r = await Apply();
        Assert.True(r.Ok); Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Equal(Candidate(), _gw.Running);
        Assert.Equal(["lock:ok", "read_live:ok", "build:ok", "secrets:ok", "record:ok", "load:ok", "verify:ok", "seal:ok"], StepNames());
        Assert.Equal("applied", _rev.Get(r.Value.RevisionId!.Value).State);
        Assert.Equal(ConfigBuilder.Build(_data.Data, new ProxySettings()).Value.Digest, _rev.LiveDigest);
    }

    [Fact]
    public async Task A_revision_keeps_what_it_changed_in_words_data()
    {
        var first = await Apply();
        var added = Assert.Single(_rev.Get(first.Value.RevisionId!.Value).Changes!, c => c.Code == "route.added");   // against nothing: the domain and the route are new
        Assert.Equal("route.added", added.Code); Assert.NotNull(added.After); Assert.Null(added.Before);
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        var second = await Apply();
        var changes = _rev.Get(second.Value.RevisionId!.Value).Changes!;
        Assert.DoesNotContain(changes, c => c.Code == "domain.added");                  // only what differs from the live revision, not the whole state
        Assert.Contains(changes, c => c.Code == "route.added" && c.Subject.StartsWith("two.") && c.After == "up:9000");
    }

    [Fact]
    public async Task A_load_that_caddy_refuses_changes_nothing()
    {
        await Apply();
        var before = _gw.Running;
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "loading module: missing secret file"));
        var r = await Apply();
        Assert.Equal(ApplyState.Rejected, r.Value.State); Assert.Equal("proxy.rejected", r.Value.ErrorCode); Assert.Contains("missing secret file", r.Value.Detail);
        Assert.Equal(before, _gw.Running);
        Assert.Equal("rejected", _rev.Get(r.Value.RevisionId!.Value).State);
    }

    [Fact]
    public async Task A_failed_verify_rolls_back_to_exactly_what_ran_before()
    {
        await Apply();
        var before = _gw.Running;
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.AfterLoad = g => { if (g.Loads.Count == 2) g.CanaryOk = false; };   // the canary dies right after the new document is loaded
        _gw.LoadScript.Enqueue((g, j) => g.Apply(j));
        _gw.LoadScript.Enqueue((g, j) => { g.CanaryOk = true; return g.Apply(j); });   // the rollback load brings it back
        var r = await Apply();
        Assert.Equal(ApplyState.RolledBack, r.Value.State); Assert.Equal("verify.canary", r.Value.ErrorCode);
        Assert.Equal(before, _gw.Running);
        Assert.Equal("rolled_back", _rev.Get(r.Value.RevisionId!.Value).State);
        Assert.Contains("rollback:ok", StepNames());
        Assert.Equal(_rev.LiveDigest, Canonical.Digest(before!));   // the live revision is still the old one
    }

    [Fact]
    public async Task An_error_after_the_load_still_rolls_back_and_the_revision_does_not_stay_applying()
    {
        await Apply();
        var before = _gw.Running;
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.AfterLoad = g => { if (g.Loads.Count == 2) g.ThrowOnNextRead = true; };   // the verify read throws
        var r = await Apply();
        Assert.Equal(ApplyState.RolledBack, r.Value.State); Assert.Equal("verify.error", r.Value.ErrorCode);
        Assert.Equal(before, _gw.Running);
        Assert.Equal("rolled_back", _rev.Get(r.Value.RevisionId!.Value).State);
    }

    [Fact]
    public async Task A_rollback_to_a_configuration_without_the_canary_is_not_called_failed()
    {
        _gw.CanaryOk = false;   // the first apply on an empty proxy: verify fails, and the admin-only document it goes back to has no canary to ask
        var r = await Apply();
        Assert.Equal(ApplyState.RolledBack, r.Value.State); Assert.Equal("verify.canary", r.Value.ErrorCode);
        Assert.DoesNotContain("rollback:failed", StepNames());
        Assert.Equal((1, 0), (_data.Restored, _data.Committed));
    }

    /// <summary>A tool's apply that was cut off in its watch: the proxy runs its document, the record says "applying, watching" and still names the earlier revision as the live one.</summary>
    private async Task<(Guid Earlier, Guid Cut)> CutOffInWatch()
    {
        var earlier = (await Apply()).Value.RevisionId!.Value;
        var data = Snap(Proxy("app"), Proxy("cut"));
        var built = ConfigBuilder.Build(data, new ProxySettings()).Value;
        var cut = await _rev.InsertAsync(new(null, "chief", "tool", "apply", null, data, built.Json, built.Digest, "applying", ApplyEngine.WatchingMark, earlier.ToString()), CancellationToken.None);
        _gw.Running = Canonical.Normalize(built.Json);
        return (earlier, cut.Id);
    }

    [Fact]
    public async Task An_apply_after_a_cut_off_watch_reads_the_live_configuration_again()
    {
        var (earlier, cut) = await CutOffInWatch();
        _data.Data = Snap(Proxy("app"), Proxy("next"));
        var r = await Apply();   // the reconcile rolls the watch back first; what runs then is the earlier revision: no drift
        Assert.True(r.Ok, r.Error?.Code); Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Equal("rolled_back", _rev.Get(cut).State);
        Assert.Equal(r.Value.RevisionId, _rev.LiveId);
    }

    [Fact]
    public async Task The_rollback_of_a_cut_off_watch_does_not_seal_the_earlier_revision_again()
    {
        var (earlier, cut) = await CutOffInWatch();
        var seals = _rev.Seals;   // a seal also clears what a tool staged (tool_staged)
        await _engine.ReconcileAsync(_gw.Running!, CancellationToken.None);
        Assert.Equal("rolled_back", _rev.Get(cut).State);
        Assert.Equal(seals, _rev.Seals);
        Assert.Equal(earlier, _rev.LiveId);
        Assert.Equal(Canonical.Normalize(_rev.Items.Single(i => i.Rev.Id == earlier).Config!), _gw.Running);
    }

    [Fact]
    public async Task A_rollback_that_fails_ends_failed_and_shows_a_banner_state()
    {
        await Apply();
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.CanaryOk = false;   // verify fails and stays failing, so the rollback cannot be verified either
        var r = await Apply();
        Assert.Equal(ApplyState.Failed, r.Value.State); Assert.Equal("rollback.failed", r.Value.ErrorCode);
        Assert.Equal("failed", _rev.Get(r.Value.RevisionId!.Value).State);
        Assert.Contains("rollback:failed", StepNames());
    }

    [Fact]
    public async Task A_load_without_an_answer_is_looked_up_again_and_never_assumed()
    {
        // the load took effect but the answer got lost: go on to verify
        _gw.LoadScript.Enqueue((g, j) => { g.Apply(j); return new LoadResult(LoadOutcome.Unknown, "timeout"); });
        Assert.Equal(ApplyState.Applied, (await Apply()).Value.State);

        // it did not take effect: rejected
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Unknown, "timeout"));
        Assert.Equal(ApplyState.Rejected, (await Apply()).Value.State);

        // nobody knows: the state is unknown, and the next apply starts again from a fresh read
        _data.Data = Snap(Proxy("app"), Proxy("three"));
        _gw.LoadScript.Enqueue((g, _) => { g.ReadBroken = true; return new LoadResult(LoadOutcome.Unknown, "timeout"); });
        var unknown = await Apply();
        Assert.Equal(ApplyState.Unknown, unknown.Value.State);
        Assert.Equal("unknown", _rev.Get(unknown.Value.RevisionId!.Value).State);
        _gw.ReadBroken = false;
        Assert.Equal(ApplyState.Applied, (await Apply()).Value.State);
    }

    [Fact]
    public async Task A_forced_reload_of_the_same_document_that_gets_no_answer_is_repeated_and_ends_unknown()
    {
        await Apply();
        _data.SecretsChanged = true;   // the document is the same: only the load is forced
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Unknown, "timeout"));
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Unknown, "timeout"));
        var r = await Apply();
        Assert.Equal(ApplyState.Unknown, r.Value.State);
        Assert.Equal("unknown", _rev.Get(r.Value.RevisionId!.Value).State);

        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Unknown, "timeout"));   // the repeat is answered
        Assert.Equal(ApplyState.Applied, (await Apply()).Value.State);
    }

    [Fact]
    public async Task Two_applies_at_once_run_one()
    {
        var gate = new TaskCompletionSource();
        _gw.LoadScript.Enqueue((g, j) => { gate.Task.Wait(); return g.Apply(j); });
        var first = Task.Run(() => Apply());
        while (_gw.Loads.Count == 0) await Task.Delay(5, TestContext.Current.CancellationToken);
        var second = await Apply();
        Assert.False(second.Ok); Assert.Equal("apply.busy", second.Error!.Code);
        gate.SetResult();
        Assert.Equal(ApplyState.Applied, (await first).Value.State);
    }

    [Fact]
    public async Task A_stale_preview_is_refused_and_nothing_is_loaded()
    {
        var r = await Apply(expect: "0000");
        Assert.Equal("apply.changed_since_preview", r.Error!.Code);
        Assert.Empty(_gw.Loads);
        Assert.Equal(ApplyState.Applied, (await Apply(expect: ConfigBuilder.Build(_data.Data, new ProxySettings()).Value.Digest)).Value.State);
    }

    [Fact]
    public async Task A_change_by_hand_is_noticed_and_restored_exactly_if_the_apply_fails()
    {
        await Apply();
        _gw.Running = Canonical.Normalize("""{"admin":{"listen":"unix//run/caddy/admin/admin.sock|0660"},"apps":{"http":{"servers":{"hand":{"listen":[":8080"]}}}}}""");
        var byHand = _gw.Running;
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        var refused = await Apply();
        Assert.Equal("apply.drift", refused.Error!.Code);
        Assert.Equal(byHand, _gw.Running);

        _gw.LoadScript.Enqueue((g, j) => g.Apply(j));
        _gw.LoadScript.Enqueue((g, j) => g.Apply(j));
        _gw.CanaryOk = false;
        var r = await Apply(drift: true);
        Assert.Equal(ApplyState.RolledBack, r.Value.State);   // the hand-made config has no canary, so the rollback is confirmed without asking it (X2)
        Assert.Equal(byHand, _gw.Running);                  // but what ran before was restored exactly
    }

    [Fact]
    public async Task A_build_that_is_not_valid_is_recorded_and_nothing_is_loaded()
    {
        _data.Data = Snap(Proxy("BAD LABEL"));
        var r = await Apply();
        Assert.False(r.Ok); Assert.Equal("invalid", r.Error!.Code);
        Assert.Empty(_gw.Loads);
        Assert.Equal("rejected", _rev.Items.Single().Rev.State);
    }

    [Fact]
    public async Task A_redirect_that_answers_wrongly_rolls_back_but_a_pending_certificate_does_not()
    {
        var route = Redirect("old");
        _data.Data = Snap(route);
        _gw.Probes["old.example.com"] = new HttpProbe(true, 301, "https://example.net/WRONG");
        var bad = await Apply();
        Assert.Equal(ApplyState.RolledBack, bad.Value.State); Assert.Equal("verify.route", bad.Value.ErrorCode);
        // the first apply came from "no configuration": the rollback loads the minimal one with the admin block only
        Assert.Contains("admin", _gw.Running!); Assert.DoesNotContain("apps", _gw.Running!);

        _gw.Probes["old.example.com"] = new HttpProbe(false);   // no handshake yet: certificate pending
        var pending = await Apply();
        Assert.Equal(ApplyState.Applied, pending.Value.State);
        Assert.Equal(["old.example.com"], pending.Value.PendingHosts);

        _gw.Probes["old.example.com"] = new HttpProbe(true, 301, "https://example.net/x");
        _data.Data = Snap(route, Proxy("b"));
        Assert.Empty((await Apply()).Value.PendingHosts);
    }

    [Fact]
    public async Task A_record_that_cannot_be_sealed_leaves_the_proxy_right_and_is_finished_later()
    {
        _rev.FailSeal = true;
        var r = await Apply();
        Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Contains("seal:failed", StepNames());
        Assert.Equal("applying", _rev.Get(r.Value.RevisionId!.Value).State);
        _rev.FailSeal = false;
        await _engine.ReconcileAsync(_gw.Running!, CancellationToken.None);   // the next start reads the live config and finds the unfinished revision
        Assert.Equal("applied", _rev.Get(r.Value.RevisionId!.Value).State);
        Assert.Equal(r.Value.RevisionId, _rev.LiveId);
    }

    [Fact]
    public async Task Nothing_to_do_records_nothing()
    {
        await Apply();
        var count = _rev.Items.Count; var loads = _gw.Loads.Count;
        Assert.Equal(ApplyState.NoChanges, (await Apply()).Value.State);
        Assert.Equal(count, _rev.Items.Count); Assert.Equal(loads, _gw.Loads.Count);
    }

    [Fact]
    public async Task A_changed_secret_forces_the_load_and_a_secret_that_cannot_be_written_stops_before_it()
    {
        await Apply();
        Assert.False(_gw.Loads.Last().Force);
        _data.SecretsChanged = true;
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        await Apply();
        Assert.True(_gw.Loads.Last().Force);

        var loads = _gw.Loads.Count;
        _data.Data = Snap(Proxy("app"), Proxy("three"));
        _data.SecretError = new Error(ErrorKind.Failed, "secrets.write_failed", "read-only");
        var r = await Apply();
        Assert.Equal(ApplyState.Rejected, r.Value.State); Assert.Equal("secrets.write_failed", r.Value.ErrorCode);
        Assert.Equal(loads, _gw.Loads.Count);
    }

    [Fact]
    public async Task A_changed_secret_alone_is_applied_with_a_forced_load()
    {
        await Apply();
        var loads = _gw.Loads.Count;
        _data.SecretsChanged = true;   // the document is the same, but a secret file was rewritten
        var r = await Apply();
        Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Equal(loads + 1, _gw.Loads.Count); Assert.True(_gw.Loads.Last().Force);
    }

    [Fact]
    public async Task A_proxy_that_does_not_answer_stops_the_apply_before_anything_is_recorded()
    {
        _gw.Reachable = false;
        var r = await Apply();
        Assert.Equal("proxy.unreachable", r.Error!.Code);
        Assert.Empty(_rev.Items);
    }

    [Fact]
    public async Task The_start_up_reconcile_waits_for_the_apply_lock_and_for_a_proxy_that_answers()
    {
        _gw.Running = Canonical.Normalize("""{"admin":{"listen":"x"},"apps":{"http":{"servers":{"hand":{"listen":[":8080"]}}}}}""");
        await using (await _lock.TryAcquireAsync(CancellationToken.None))   // an apply holds the lock
        {
            Assert.True(await _engine.ReconcileAtStartAsync(CancellationToken.None));
            Assert.Empty(_rev.Items);                                        // nothing was read into the record
        }
        _gw.Reachable = false;
        Assert.False(await _engine.ReconcileAtStartAsync(CancellationToken.None));   // the caller tries again
        Assert.Empty(_rev.Items);
        _gw.Reachable = true;
        Assert.True(await _engine.ReconcileAtStartAsync(CancellationToken.None));
        Assert.Equal("adopt", Assert.Single(_rev.Items).Rev.Kind);
    }

    [Fact]
    public async Task A_running_proxy_that_was_never_read_is_adopted()
    {
        _gw.Running = Canonical.Normalize("""{"admin":{"listen":"x"},"apps":{"http":{"servers":{"hand":{"listen":[":8080"]}}}}}""");
        await _engine.ReconcileAsync(_gw.Running, CancellationToken.None);
        Assert.Single(_rev.Items); Assert.Equal("adopt", _rev.Items[0].Rev.Kind); Assert.Equal(_rev.Items[0].Rev.Id, _rev.LiveId);
    }

    [Fact]
    public async Task Secret_files_are_put_back_after_a_rejected_or_rolled_back_apply_and_stale_ones_go_only_after_the_seal()
    {
        await Apply();
        Assert.Equal((0, 1), (_data.Restored, _data.Committed));   // sealed: the stale files are deleted now
        _data.Data = Snap(Proxy("app"), Proxy("two"));
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "no"));
        await Apply();
        Assert.Equal((1, 1), (_data.Restored, _data.Committed));   // rejected: restored, nothing deleted
        _gw.AfterLoad = g => { if (g.Loads.Count == 3) g.CanaryOk = false; };
        _gw.LoadScript.Enqueue((g, j) => g.Apply(j));
        _gw.LoadScript.Enqueue((g, j) => { g.CanaryOk = true; return g.Apply(j); });
        Assert.Equal(ApplyState.RolledBack, (await Apply()).Value.State);
        Assert.Equal((2, 1), (_data.Restored, _data.Committed));   // rolled back: restored, nothing deleted
    }

    [Fact]
    public async Task A_closed_tab_does_not_stop_an_apply_after_the_lock_is_taken()
    {
        using var cts = new CancellationTokenSource();
        _gw.AfterLoad = _ => cts.Cancel();   // the browser goes away right after the load
        var r = await _engine.ApplyAsync(new ApplyRequest(Guid.NewGuid(), "owner"), cts.Token);
        Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Contains("verify:ok", StepNames()); Assert.Contains("seal:ok", StepNames());
    }

    [Fact]
    public async Task A_revision_that_was_cut_off_is_verified_before_the_reconcile_calls_it_applied()
    {
        _rev.FailSeal = true;
        var r = await Apply();
        _rev.FailSeal = false;
        _gw.CanaryOk = false;   // the proxy runs the loaded configuration, but it does not answer its check
        await _engine.ReconcileAsync(_gw.Running!, CancellationToken.None);
        Assert.Equal("failed", _rev.Get(r.Value.RevisionId!.Value).State);
        Assert.Null(_rev.LiveId);
    }

    [Fact]
    public async Task The_first_apply_after_the_first_read_of_a_foreign_proxy_asks_like_a_change_by_hand()
    {
        _gw.Running = Canonical.Normalize("""{"admin":{"listen":"x"},"apps":{"http":{"servers":{"hand":{"listen":[":8080"]}}}}}""");
        await _engine.ReconcileAsync(_gw.Running, CancellationToken.None);
        Assert.True((await _rev.LiveAsync(CancellationToken.None)).Adopt);
        var asked = await Apply();
        Assert.Equal("apply.drift", asked.Error!.Code);
        Assert.Equal(ApplyState.Applied, (await Apply(drift: true)).Value.State);
        Assert.False((await _rev.LiveAsync(CancellationToken.None)).Adopt);
    }

    [Fact]
    public async Task What_has_to_follow_a_sealed_apply_is_reported_when_it_fails()
    {
        var r = await _engine.ApplyAsync(new ApplyRequest(Guid.NewGuid(), "owner", AfterSealed: _ => throw new InvalidOperationException("restore failed")), CancellationToken.None);
        Assert.Equal(ApplyState.Applied, r.Value.State); Assert.Equal("apply.after_failed", r.Value.ErrorCode);
        Assert.Contains("after:failed", StepNames());
    }
}
