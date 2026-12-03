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

    /// <summary>The fake gateway with a hook on probes and on the canary.</summary>
    private sealed class CountingGateway(FakeGateway inner, Func<HttpProbe?> probe) : IProxyGateway
    {
        public Func<bool>? Canary;
        public Task<Result<string>> ReadConfigAsync(CancellationToken ct) => inner.ReadConfigAsync(ct);
        public Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct) => inner.LoadAsync(json, force, ct);
        public Task<bool> CanaryAsync(ProxySettings s, CancellationToken ct) => Task.FromResult(Canary?.Invoke() ?? true);
        public Task<HttpProbe> ProbeAsync(ProxySettings s, string host, string path, CancellationToken ct) => probe() is { } p ? Task.FromResult(p) : inner.ProbeAsync(s, host, path, ct);
        public Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct) => inner.AdaptAsync(caddyfile, ct);
    }
}
