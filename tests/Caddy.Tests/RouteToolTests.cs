using Base.Core;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>What protects the owner's way in (docs/ROUTE-TOOLS.md): locked hosts, the guard of a tool's apply, the digest, the watch and its rollback. Against the fakes of the apply tests.</summary>
public class RouteToolTests
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private readonly FakeGateway _gw = new();
    private readonly MemoryRevisions _rev = new();
    private readonly FakeData _data = new();
    private readonly ApplyEngine _engine;

    public RouteToolTests()
    {
        _engine = new ApplyEngine(_gw, new FakeLock(), _data, _data, _data, _rev) { UnknownWindow = TimeSpan.FromSeconds(3), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask,
            WatchWindow = TimeSpan.FromSeconds(60), WatchInterval = TimeSpan.FromSeconds(5) };
        _data.Settings = new ProxySettings(LockedHosts: ["julos.example.com"]);
        _gw.Probes["julos.example.com"] = new HttpProbe(true, 302);
    }

    private static DomainData Domain(bool enabled = true) => new(DomainId, "example.com", "single", true, "http", null, enabled);
    private static RouteData Proxy(string label, int port = 9000, bool enabled = true, int position = 0, string note = "") =>
        new(Guid.CreateVersion7(), DomainId, label, "/", "proxy", position, enabled, "inherit", "up", port, false, false, false, null, false, null, null, null, null, note);
    private static Snapshot Snap(params RouteData[] r) => new([], [Domain()], r);
    private static ApplyRequest Plain(string? expect = null) => new(null, "owner", "", expect, AcceptDrift: false);
    private static ApplyRequest Tool(string? expect = null) => new(null, "chief", "tool", expect, KeepSecretFiles: true, GuardLocked: true, Watch: true);

    /// <summary>The owner's own apply puts the first state live (the page may change locked hosts).</summary>
    private async Task<RouteData> Live(params RouteData[] routes)
    {
        _data.Data = Snap(routes);
        var done = await _engine.ApplyAsync(Plain(), CancellationToken.None);
        Assert.Equal(ApplyState.Applied, done.Value.State);
        return routes[0];
    }

    // ---------- the rule

    [Fact]
    public void Locked_hosts_are_compared_by_what_the_proxy_sees()
    {
        var s = new ProxySettings(LockedHosts: ["julos.example.com"]);
        var julos = Proxy("julos");
        var before = Snap(julos, Proxy("other"));
        Assert.Empty(LockedRoutes.Differences(before, Snap(julos with { Position = 5, Note = "x", Id = Guid.CreateVersion7() }, Proxy("other", 1)), s));   // not seen by the proxy, or not locked
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(before, Snap(julos with { UpstreamPort = 1 }, Proxy("other")), s));
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(before, Snap(julos with { Enabled = false }, Proxy("other")), s));
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(before, Snap(Proxy("other")), s));
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(before, new Snapshot([], [Domain(enabled: false)], [julos, Proxy("other")]), s));
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(Snap(Proxy("other")), Snap(julos, Proxy("other")), s));   // a new route for a locked host
    }

    [Fact]
    public void The_tools_refuse_a_locked_host_and_no_other()
    {
        var s = new ProxySettings(LockedHosts: ["JulOS.example.com "]);
        Assert.Equal("route.locked", RouteToolRules.Refused(s, "julos.example.com")!.Code);
        Assert.Null(RouteToolRules.Refused(s, "app.example.com"));
        Assert.Null(RouteToolRules.Refused(new ProxySettings(), "julos.example.com"));
    }

    // ---------- the guard of a tool's apply

    [Fact]
    public async Task A_tool_apply_that_changes_a_locked_host_is_refused_before_anything_is_loaded()
    {
        await Live(Proxy("julos"), Proxy("app"));
        var loads = _gw.Loads.Count;
        _data.Data = Snap(Proxy("julos", 1234), Proxy("app"));
        var done = await _engine.ApplyAsync(Tool(), CancellationToken.None);
        Assert.Equal("apply.locked", done.Error!.Code);
        Assert.Equal(loads, _gw.Loads.Count);
        // the owner's own apply from the page may do it (the rollback still guards him)
        Assert.Equal(ApplyState.Applied, (await _engine.ApplyAsync(Plain(), CancellationToken.None)).Value.State);
    }

    [Fact]
    public async Task A_tool_apply_without_locked_hosts_set_is_refused()
    {
        await Live(Proxy("julos"));
        _data.Settings = new ProxySettings();
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        Assert.Equal("apply.no_locked_hosts", (await _engine.ApplyAsync(Tool(), CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task A_tool_apply_of_another_route_goes_through_and_needs_the_digest_of_the_preview()
    {
        await Live(Proxy("julos"));
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        var digest = ConfigBuilder.ExpectDigest(_data.Data, _data.Settings, ConfigBuilder.Build(_data.Data, _data.Settings).Value.Digest);
        Assert.Equal("apply.changed_since_preview", (await _engine.ApplyAsync(Tool("wrong"), CancellationToken.None)).Error!.Code);
        var done = await _engine.ApplyAsync(Tool(digest), CancellationToken.None);
        Assert.Equal(ApplyState.Applied, done.Value.State);
        Assert.Contains(done.Value.Steps, s => s.Name == "watch" && s.State == "ok");
    }

    // ---------- the watch

    [Fact]
    public async Task Three_red_rounds_of_a_locked_host_roll_the_apply_back_and_the_old_revision_is_live_again()
    {
        await Live(Proxy("julos"));
        var before = _gw.Running;
        var beforeId = _rev.LiveId;
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        // the load itself is fine; after it the locked host stops answering
        _gw.AfterLoad = g => { if (g.Loads.Count == 2) g.Probes["julos.example.com"] = new HttpProbe(true, 502); };
        var done = await _engine.ApplyAsync(Tool(), CancellationToken.None);
        Assert.Equal(ApplyState.RolledBack, done.Value.State);
        Assert.Equal("watch.host_down", done.Value.ErrorCode);
        Assert.Equal(before, _gw.Running);
        Assert.Equal(beforeId, _rev.LiveId);
        Assert.Equal("rolled_back", _rev.Get(done.Value.RevisionId!.Value).State);
    }

    [Fact]
    public async Task Two_red_rounds_are_a_restart_and_no_rollback()
    {
        await Live(Proxy("julos"));
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        var calls = 0;
        _gw.Probes["julos.example.com"] = new HttpProbe(true, 302);
        var gw = new CountingGateway(_gw, () => ++calls is 4 or 5 ? new HttpProbe(false) : null);   // the 4th and the 5th round of the watch (the first probe of the apply is the verify)
        var engine = new ApplyEngine(gw, new FakeLock(), _data, _data, _data, _rev) { Delay = (_, _) => Task.CompletedTask };
        var done = await engine.ApplyAsync(Tool(), CancellationToken.None);
        Assert.Equal(ApplyState.Applied, done.Value.State);
    }

    [Fact]
    public async Task A_canary_that_stays_silent_during_the_watch_rolls_back_too()
    {
        await Live(Proxy("julos"));
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        var canaries = 0;
        var gw = new CountingGateway(_gw, () => null) { Canary = () => ++canaries <= 2 };   // answers for the verify and the first round, then not
        var engine = new ApplyEngine(gw, new FakeLock(), _data, _data, _data, _rev) { Delay = (_, _) => Task.CompletedTask };
        var done = await engine.ApplyAsync(Tool(), CancellationToken.None);
        // the canary dies after the verify: the watch sees it red three times and goes back; the rollback's own canary check then fails too, which is said as "failed", never as applied
        Assert.NotEqual(ApplyState.Applied, done.Value.State);
    }

    // ---------- the watch comes before the seal (review 1 and 2)

    [Fact]
    public async Task A_failing_after_step_does_not_skip_the_watch()
    {
        await Live(Proxy("julos"));
        var before = _gw.Running;
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        _gw.AfterLoad = g => { if (g.Loads.Count == 2) g.Probes["julos.example.com"] = new HttpProbe(true, 502); };
        var request = Tool() with { AfterSealed = _ => throw new InvalidOperationException("tables") };
        var done = await _engine.ApplyAsync(request, CancellationToken.None);
        Assert.Equal(ApplyState.RolledBack, done.Value.State);   // the watch ran although the after step would have failed
        Assert.Equal(before, _gw.Running);
        // and with the host up the apply is applied, with the failed after step said
        _gw.Probes["julos.example.com"] = new HttpProbe(true, 302); _gw.AfterLoad = null;
        var again = await _engine.ApplyAsync(request, CancellationToken.None);
        Assert.Equal(ApplyState.Applied, again.Value.State);
        Assert.Equal("apply.after_failed", again.Value.ErrorCode);
    }

    [Fact]
    public async Task The_revision_is_not_live_until_the_window_has_passed_and_a_probe_that_throws_is_red()
    {
        await Live(Proxy("julos"));
        var beforeId = _rev.LiveId;
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        var seenLiveInWindow = new List<Guid?>();
        var gw = new CountingGateway(_gw, () => { seenLiveInWindow.Add(_rev.LiveId); throw new HttpRequestException("down"); });
        var engine = new ApplyEngine(gw, new FakeLock(), _data, _data, _data, _rev) { Delay = (_, _) => Task.CompletedTask };
        var done = await engine.ApplyAsync(Tool(), CancellationToken.None);
        Assert.All(seenLiveInWindow, id => Assert.Equal(beforeId, id));   // sealed only after the window
        Assert.Equal(ApplyState.RolledBack, done.Value.State);
    }

    [Fact]
    public async Task A_process_that_stops_in_the_watch_leaves_a_revision_that_the_next_start_rolls_back()
    {
        await Live(Proxy("julos"));
        var before = _gw.Running; var beforeId = _rev.LiveId;
        _data.Data = Snap(Proxy("julos"), Proxy("app"));
        // a process that dies in the window does not run its own rollback (an exception would: X1), so the probe never answers and the apply is left behind
        var inWindow = new TaskCompletionSource();
        var gw = new CountingGateway(_gw, () => null);
        gw.ProbeNever = () => { var watching = _rev.Items.Last().Rev.ErrorCode == ApplyEngine.WatchingMark; if (watching) inWindow.TrySetResult(); return watching; };
        var engine = new ApplyEngine(gw, new FakeLock(), _data, _data, _data, _rev) { Delay = (_, _) => Task.CompletedTask };
        _ = engine.ApplyAsync(Tool(), CancellationToken.None);
        await inWindow.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual(before, _gw.Running);                                           // the new configuration runs
        Assert.Equal(beforeId, _rev.LiveId);                                            // but nothing called it applied
        var stuck = _rev.Items.Last().Rev;
        Assert.Equal(("applying", ApplyEngine.WatchingMark), (stuck.State, stuck.ErrorCode));
        await _engine.ReconcileAsync(_gw.Running!, CancellationToken.None);               // the next start
        Assert.Equal(before, _gw.Running);
        Assert.Equal("rolled_back", _rev.Get(stuck.Id).State);
        Assert.Equal(beforeId, _rev.LiveId);
    }

    // ---------- wildcards, custom routes, spelling (review 3)

    [Fact]
    public void A_wildcard_that_covers_a_locked_host_is_locked_and_counts_in_the_guard()
    {
        var s = new ProxySettings(LockedHosts: ["julos.example.com"]);
        Assert.Equal("route.locked", RouteToolRules.Refused(s, "*.example.com")!.Code);
        Assert.Equal("route.locked", RouteToolRules.Refused(s, "*.example.com", "proxy")!.Code);
        Assert.Null(RouteToolRules.Refused(s, "*.other.example.com"));
        Assert.Equal("route.kind_not_for_tools", RouteToolRules.Refused(s, "app.example.com", "custom")!.Code);   // a custom route is the owner's, for every tool
        var wildcard = Proxy("*");
        Assert.Equal(["julos.example.com"], LockedRoutes.Differences(Snap(wildcard), Snap(wildcard with { UpstreamPort = 1 }), s));
    }

    [Fact]
    public void Names_are_compared_as_lower_case_without_a_trailing_dot()
    {
        var s = new ProxySettings(LockedHosts: ["JulOS.Example.com."]);
        Assert.True(LockedRoutes.IsLocked(s, "julos.example.com"));
        Assert.True(LockedRoutes.IsLocked(s, "JULOS.example.com."));
        Assert.False(LockedRoutes.IsLocked(s, "xn--julos-x.example.com"));
        // a route can only be written in that form: Unicode, capitals and dots are refused by the validator
        Assert.False(ProxyValidator.IsRouteLabel("jülos")); Assert.False(ProxyValidator.IsRouteLabel("julos.")); Assert.False(ProxyValidator.IsDomainName("example.com."));
    }

    // ---------- the last good state (review 4)

    [Fact]
    public void A_second_rollback_never_re_applies_the_state_the_first_one_left()
    {
        var n = 0;   // ids in the order they were made (a UUID v7 of the same millisecond is not ordered)
        Revision Rev(string kind, Guid? from = null, string state = "applied") => new(Guid.Parse($"00000000-0000-7000-8000-{++n:D12}"), DateTimeOffset.UtcNow, null, "x", "", kind, from, state, null, null, "d", null);
        var a = Rev("apply"); var b = Rev("apply"); var c = Rev("back_to", a.Id);            // A good, B applied, rollback C = A
        var rolledBack = Rev("apply", state: "rolled_back");
        Assert.Equal(a.Id, RollbackTarget.Pick(b, [b, a]));                                  // from B: back to A
        Assert.Null(RollbackTarget.Pick(c, [c, b, a]));                                      // from C (= A): nothing before A, never B
        var d = Rev("apply");
        Assert.Equal(b.Id, RollbackTarget.Pick(Rev("back_to", d.Id), [d, b, a]));            // from a restore of D: the plain revision before D
        Assert.Equal(b.Id, RollbackTarget.Pick(d, [d, rolledBack, b, a]));                   // a rolled-back revision is never the target
    }

    // ---------- what a tool may drop, and what the history may say

    [Fact]
    public void Discard_refuses_what_the_owner_changed_in_the_page()
    {
        var mine = Proxy("app"); var theirs = Proxy("page");
        var changes = Changes.Compute(Snap(), Snap(mine, theirs));
        Assert.Equal(["page.example.com"], DraftAttribution.Foreign(changes, new HashSet<string> { mine.Id.ToString() }));
        Assert.Empty(DraftAttribution.Foreign(changes, new HashSet<string> { mine.Id.ToString(), theirs.Id.ToString() }));
        Assert.Single(DraftAttribution.Foreign(Changes.Compute(new Snapshot([], [], []), new Snapshot([], [Domain()], [])), new HashSet<string>()));   // a domain is never the tools'
    }

    [Fact]
    public void The_history_reason_names_host_and_target_and_nothing_that_could_be_a_secret()
    {
        var redirect = Proxy("go") with { Kind = "redirect", UpstreamHost = null, UpstreamPort = null, RedirectTarget = "https://user:pw@target.example.net:8443/path?token=SECRET" };
        var answer = Proxy("say") with { Kind = "answer", UpstreamHost = null, UpstreamPort = null, AnswerStatus = 200, AnswerBody = "BODYSECRET" };
        var after = Snap(redirect, answer, Proxy("app"));
        var reason = RouteToolHistory.Reason(Changes.Compute(Snap(), after), after, "apply");
        Assert.Contains("go.example.com -> https://target.example.net:8443", reason);
        Assert.Contains("app.example.com -> up:9000", reason);
        Assert.DoesNotContain("SECRET", reason); Assert.DoesNotContain("pw", reason); Assert.DoesNotContain("token", reason); Assert.DoesNotContain("/path", reason);
    }

    /// <summary>The fake gateway with a hook on probes and on the canary.</summary>
    private sealed class CountingGateway(FakeGateway inner, Func<HttpProbe?> probe) : IProxyGateway
    {
        public Func<bool>? Canary;
        public Func<bool>? ProbeNever;   // the probe is asked and never answers: a process that stopped
        public Task<Result<string>> ReadConfigAsync(CancellationToken ct, string? adminSocket = null) => inner.ReadConfigAsync(ct);
        public Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct, string? adminSocket = null) => inner.LoadAsync(json, force, ct);
        public Task<bool> CanaryAsync(ProxySettings s, CancellationToken ct) => Task.FromResult(Canary?.Invoke() ?? true);
        public Task<HttpProbe> ProbeAsync(ProxySettings s, string host, string path, CancellationToken ct) => probe() is { } p ? Task.FromResult(p) : ProbeNever?.Invoke() == true ? new TaskCompletionSource<HttpProbe>().Task : inner.ProbeAsync(s, host, path, ct);
        public Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct) => inner.AdaptAsync(caddyfile, ct);
    }
}
