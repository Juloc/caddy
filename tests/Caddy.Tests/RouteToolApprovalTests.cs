using System.Reflection;
using Base.Core;
using Base.Service;
using Caddy.Proxy;
using Caddy.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>A change at a host with a sign-in or an access group is applied by a tool only with the owner's approval (docs/ROUTE-TOOLS.md): the rule, the two apply tools and what the owner is shown.</summary>
public sealed class RouteToolApprovalTests : IDisposable
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static readonly Guid Group = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-tool-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static DomainData Domain() => new(DomainId, "example.com", "single", true, "http", null, true);
    // every route leads to a target of its own unless a test names the port (two routes to one target are near a gate when one is gated)
    private static int _nextPort = 20000;
    private static RouteData Route(string label, string path = "/", int? port = null, bool signIn = false, Guid? group = null) =>
        new(Guid.CreateVersion7(), DomainId, label, path, "proxy", 0, true, "inherit", "up", port ?? Interlocked.Increment(ref _nextPort), false, false, false, null, false, null, null, null, null, "", signIn, group);
    private static Snapshot Snap(params RouteData[] r) => new([], [Domain()], r);
    private static string[] Hosts(Snapshot? live, Snapshot next) => [.. GatedHosts.Touched(live, next, TargetReach.Unknown).Select(h => h.Host).Distinct()];

    // ---------- the rule: near a gate

    [Fact]
    public void An_unprotected_new_path_on_a_protected_host_is_near_a_gate()
    {
        var door = Route("app", signIn: true);
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door, Route("app", "/open"))));
    }

    [Fact]
    public void A_longer_path_beside_a_gated_host_is_near_a_gate()
    {
        var door = Route("app", group: Group);
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door, Route("app", "/a/b/c/d"))));
    }

    [Fact]
    public void Switching_the_sign_in_off_is_near_a_gate()
    {
        var door = Route("app", signIn: true);
        var hits = GatedHosts.Touched(Snap(door), Snap(door with { Protected = false }), TargetReach.Unknown);
        Assert.Equal(["app.example.com"], hits.Select(h => h.Host).Distinct());
        Assert.Contains(hits, h => h.Why.Contains("switched off"));
    }

    [Fact]
    public void Taking_an_access_group_away_is_near_a_gate()
    {
        var door = Route("app", group: Group);
        var hits = GatedHosts.Touched(Snap(door), Snap(door with { AccessGroupId = null }), TargetReach.Unknown);
        Assert.Equal(["app.example.com"], hits.Select(h => h.Host).Distinct());
        Assert.Contains(hits, h => h.Why.Contains("access group"));
    }

    [Fact]
    public void Changing_where_a_protected_route_leads_is_near_its_gate()
    {
        // the sign-in stays, but the protected host now leads to another upstream (host, port or the switch to TLS): the owner decides
        var door = Route("app", signIn: true);
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { UpstreamHost = "elsewhere" })));
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { UpstreamPort = 1 })));
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { UpstreamTls = true })));
        var grouped = Route("team", group: Group);
        Assert.Equal(["team.example.com"], Hosts(Snap(grouped), Snap(grouped with { UpstreamHost = "elsewhere" })));
        // a protected route made a redirect or an answer leads nowhere protected any more: the same
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { Kind = "redirect", UpstreamHost = null, UpstreamPort = null, RedirectTarget = "https://example.org" })));
    }

    [Fact]
    public void Moving_a_protected_route_to_another_host_or_path_is_near_its_gate()
    {
        // the protected host loses its gated route, and the new host gets one: both are named
        var door = Route("app", signIn: true);
        Assert.Equal(["app.example.com", "other.example.com"], Hosts(Snap(door), Snap(door with { Label = "other" })));
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { PathPrefix = "/inner" })));
        // an unprotected route on the protected host that is pointed elsewhere is near the gate as well
        var beside = Route("app", "/open");
        Assert.Equal(["app.example.com"], Hosts(Snap(door, beside), Snap(door, beside with { UpstreamHost = "elsewhere" })));
    }

    [Fact]
    public void A_wildcard_route_that_covers_a_protected_host_is_near_a_gate()
    {
        var door = Route("admin", signIn: true);
        Assert.Equal(["admin.example.com"], Hosts(Snap(door), Snap(door, Route("*"))));
        Assert.Contains("(unknown host)", Hosts(Snap(door), Snap(door, Route("x") with { DomainId = Guid.Empty })));   // a route of a domain nobody knows is told apart, never skipped
    }

    [Fact]
    public void Deleting_a_protected_route_is_near_a_gate()
    {
        var door = Route("app", signIn: true);
        var hits = GatedHosts.Touched(Snap(door, Route("other")), Snap(Route("other")), TargetReach.Unknown);
        Assert.Equal(["app.example.com"], hits.Select(h => h.Host).Distinct());
        Assert.Contains(hits, h => h.Why.Contains("deleted"));
    }

    [Fact]
    public void A_route_that_is_switched_on_or_off_beside_a_gate_is_near_and_a_gate_that_is_switched_off_still_counts()
    {
        var door = Route("app", signIn: true) with { Enabled = false };
        Assert.Equal(["app.example.com"], Hosts(Snap(door), Snap(door with { Enabled = true })));
        var plain = Route("app", "/x");
        Assert.Equal(["app.example.com"], Hosts(Snap(door, plain), Snap(door, plain with { Enabled = false })));
    }

    [Fact]
    public void A_domain_that_changes_under_a_protected_route_is_near_a_gate()
    {
        var door = Route("app", signIn: true);
        Assert.Equal(["app.example.com"], Hosts(Snap(door), new Snapshot([], [Domain() with { Enabled = false }], [door])));
    }

    [Fact]
    public void A_new_route_on_a_fresh_host_or_on_a_host_with_only_unprotected_routes_is_not_near_a_gate()
    {
        var door = Route("admin", signIn: true);
        var plain = Route("app", port: 9002);
        Assert.Empty(GatedHosts.Touched(Snap(door), Snap(door, Route("fresh", port: 9001)), TargetReach.Unknown));                       // a fresh host, a gate elsewhere
        Assert.Empty(GatedHosts.Touched(Snap(door, plain), Snap(door, plain, Route("app", "/api", port: 9002)), TargetReach.Unknown));   // a host of unprotected routes
        Assert.Empty(GatedHosts.Touched(Snap(door, plain), Snap(door, plain with { UpstreamPort = 1 }), TargetReach.Unknown));
        Assert.Empty(GatedHosts.Touched(null, Snap(plain), TargetReach.Unknown));                                              // nothing live, no gate at all
        Assert.Empty(GatedHosts.Touched(Snap(door, plain), Snap(door, plain with { Note = "x" }), TargetReach.Unknown));       // nothing the proxy sees
    }

    [Fact]
    public void A_route_to_the_same_target_as_a_protected_route_is_near_that_gate()
    {
        var door = Route("admin", port: 9000, signIn: true);
        var hits = GatedHosts.Touched(Snap(door), Snap(door, Route("second", port: 9000)), TargetReach.Unknown);                       // a new name for the protected app
        Assert.Contains(hits, h => h.Host == "admin.example.com" && h.Why == "a route leads to the same target as a protected route");
        var other = Route("other", port: 9001);
        Assert.Equal(["admin.example.com"], Hosts(Snap(door, other), Snap(door, other with { UpstreamPort = 9000 })));   // an existing route turned to it
        var grouped = Route("team", port: 9003, group: Guid.CreateVersion7());
        Assert.Equal(["team.example.com"], Hosts(Snap(grouped), Snap(grouped, Route("side", port: 9003) with { UpstreamHost = "UP" })));   // an access group counts, the host without case
    }

    [Fact]
    public void A_protected_or_switched_off_route_to_the_same_target_and_a_route_already_there_are_no_second_door()
    {
        var door = Route("admin", port: 9000, signIn: true);
        Assert.DoesNotContain(GatedHosts.Touched(Snap(door), Snap(door, Route("admin2", port: 9000, signIn: true)), TargetReach.Unknown), h => h.Why.Contains("same target"));   // asks for the sign-in itself
        Assert.Empty(GatedHosts.Touched(Snap(door), Snap(door, Route("off", port: 9000) with { Enabled = false }), TargetReach.Unknown));
        var twin = Route("twin", port: 9000);
        Assert.Empty(GatedHosts.Touched(Snap(door, twin), Snap(door, twin with { Note = "x" }), TargetReach.Unknown));          // unchanged for the proxy: nothing new
    }

    // ---------- the two apply tools, with the real engine and fakes

    private readonly FakeGateway _gw = new();
    private readonly MemoryRevisions _rev = new();
    private readonly FakeData _data = new();
    private readonly List<(string Reason, string? Expect)> _starts = [];
    private int _stamps;

    private ApplyEngine Engine() => new(_gw, new FakeLock(), _data, _data, _data, _rev) { UnknownWindow = TimeSpan.FromSeconds(3), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask,
        WatchWindow = TimeSpan.FromSeconds(60), WatchInterval = TimeSpan.FromSeconds(5) };

    private Snapshot? LiveData() => _rev.LiveId is { } id ? _rev.Items.Single(i => i.Rev.Id == id).Data : null;

    private ToolApplyPorts Ports(ApplyEngine engine, bool recently = false) => new(
        _ => Task.FromResult(_data.Data), _ => Task.FromResult(LiveData()), (_, _) => Task.FromResult(recently),
        async (reason, expect, ct) =>
        {
            _starts.Add((reason, expect));
            var done = await engine.ApplyAsync(new ApplyRequest(null, "chief", reason, expect, KeepSecretFiles: true, GuardLocked: true, Watch: true), ct);
            return done.Ok ? new ApplyStarted(done.Value.RevisionId, done.Value) : done.Error!;
        }, _ => { _stamps++; return Task.CompletedTask; }, (_, _) => Task.FromResult(TargetReach.Unknown));

    private async Task<(ApplyEngine Engine, RouteData Door, RouteData Julos)> Live()
    {
        _data.Settings = new ProxySettings(LockedHosts: ["julos.example.com"], AppUrl: "https://caddy.example.com");
        _gw.Probes["julos.example.com"] = new HttpProbe(true, 302);
        var engine = Engine();
        var julos = Route("julos"); var door = Route("app", signIn: true) with { Position = 1 };
        _data.Data = Snap(julos, door);
        Assert.Equal(ApplyState.Applied, (await engine.ApplyAsync(new ApplyRequest(null, "owner", "", null, AcceptDrift: false), default)).Value.State);
        return (engine, door, julos);
    }

    private string Digest() => ConfigBuilder.ExpectDigest(_data.Data, _data.Settings, ConfigBuilder.Build(_data.Data, _data.Settings).Value.Digest);

    [Fact]
    public async Task The_routine_apply_refuses_a_change_near_a_gate_and_applies_nothing()
    {
        var (engine, door, julos) = await Live();
        var loads = _gw.Loads.Count;
        _data.Data = Snap(julos, door, Route("app", "/open"));
        var done = await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default);
        Assert.Equal("route.needs_owner", done.Error!.Code);
        Assert.Contains("apply_staged_with_approval", done.Error.Message);
        Assert.Empty(_starts);
        Assert.Equal(0, _stamps);
        Assert.Equal(loads, _gw.Loads.Count);
        // switching the sign-in off is refused the same way
        _data.Data = Snap(julos, door with { Protected = false });
        Assert.Equal("route.needs_owner", (await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default)).Error!.Code);
        Assert.Empty(_starts);
        // and so is a protected route that keeps its sign-in but leads elsewhere, or moves to another host
        _data.Data = Snap(julos, door with { UpstreamHost = "elsewhere" });
        Assert.Equal("route.needs_owner", (await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default)).Error!.Code);
        _data.Data = Snap(julos, door with { Label = "moved" });
        Assert.Equal("route.needs_owner", (await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default)).Error!.Code);
        Assert.Empty(_starts);
        Assert.Equal(loads, _gw.Loads.Count);
    }

    [Fact]
    public async Task The_routine_apply_refuses_a_set_that_opens_an_address()
    {
        var (engine, door, julos) = await Live();
        _data.Data = Snap(julos, door, Route("fresh"));
        var done = await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default);
        Assert.Equal("route.needs_owner", done.Error!.Code);
        Assert.Empty(_starts);
        Assert.True((await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", true, Ports(engine), default)).Ok);   // the approved one may
    }

    [Fact]
    public async Task The_routine_apply_refuses_a_moved_route_whose_old_address_falls_open()
    {
        var (engine, door, julos) = await Live();
        var under = Route("box");
        var home = Route("box", "/secret") with { HomeOnly = true };
        _data.Data = Snap(julos, door, under, home);
        Assert.True((await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", true, Ports(engine), default)).Ok);
        _starts.Clear();
        _data.Data = Snap(julos, door, under, home with { PathPrefix = "/other" });
        var shown = ApprovalPreviewBuilder.Build(LiveData(), _data.Data, Digest(), Digest(), Changes.Compute(LiveData(), _data.Data), TargetReach.Unknown);
        Assert.Equal(["box.example.com/secret"], shown.Opens);
        Assert.Contains("box.example.com/secret", shown.Summary);
        Assert.Equal("route.needs_owner", (await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default)).Error!.Code);
        Assert.Empty(_starts);
    }

    [Fact]
    public async Task A_routine_change_still_applies_through_the_routine_tool()
    {
        var (engine, door, julos) = await Live();
        _data.Data = Snap(julos, door, Route("fresh") with { HomeOnly = true });   // nothing becomes reachable to everybody
        var done = await RouteToolApply.RunAsync(new ToolApplyIn(Digest()), "key", false, Ports(engine), default);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(ApplyState.Applied, done.Value.Done!.State);
        Assert.Single(_starts);
        Assert.Equal(1, _stamps);
    }

    [Fact]
    public async Task The_approved_apply_applies_exactly_the_set_the_preview_described()
    {
        var (engine, door, julos) = await Live();
        _data.Data = Snap(julos, door, Route("app", "/open", port: 9100));
        var digest = Digest();
        var preview = ApprovalPreviewBuilder.Build(LiveData(), _data.Data, digest, digest, Changes.Compute(LiveData(), _data.Data), TargetReach.Unknown);
        Assert.True(preview.DigestMatches);
        Assert.Equal(["app.example.com: a route is added beside a protected route"], preview.ProtectedHosts);
        Assert.Equal(["Add the route app.example.com/open -> up:9100"], preview.Changes);

        // a change staged after the preview is refused, nothing is loaded
        var loads = _gw.Loads.Count;
        var staged = _data.Data;
        _data.Data = Snap(julos, door, Route("app", "/open"), Route("app", "/more"));
        var late = await RouteToolApply.RunAsync(new ToolApplyIn(digest), "key", true, Ports(engine), default);
        Assert.Equal("apply.changed_since_preview", late.Error!.Code);
        Assert.Equal(loads, _gw.Loads.Count);
        Assert.False(ApprovalPreviewBuilder.Build(LiveData(), _data.Data, Digest(), digest, Changes.Compute(LiveData(), _data.Data), TargetReach.Unknown).DigestMatches);

        // the described set runs
        _data.Data = staged;
        var done = await RouteToolApply.RunAsync(new ToolApplyIn(digest), "key", true, Ports(engine), default);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(ApplyState.Applied, done.Value.Done!.State);
        Assert.Equal(digest, _starts.Last().Expect);
        Assert.Contains("(approved)", _starts.Last().Reason);
    }

    [Fact]
    public async Task The_gap_and_the_twenty_changes_hold_for_both_tools()
    {
        var (engine, door, julos) = await Live();
        _data.Data = Snap(julos, door, Route("fresh"));
        Assert.Equal("apply.too_soon", (await RouteToolApply.RunAsync(new ToolApplyIn("x"), "key", false, Ports(engine, recently: true), default)).Error!.Code);
        Assert.Equal("apply.too_soon", (await RouteToolApply.RunAsync(new ToolApplyIn("x"), "key", true, Ports(engine, recently: true), default)).Error!.Code);
        _data.Data = Snap([julos, door, .. Enumerable.Range(0, 21).Select(i => Route("n" + i))]);
        Assert.Equal("apply.too_many", (await RouteToolApply.RunAsync(new ToolApplyIn("x"), "key", true, Ports(engine), default)).Error!.Code);
        Assert.Empty(_starts);
    }

    // ---------- the rollback tools, with fakes

    private sealed class RollbackWorld
    {
        public readonly Revision Old, Live;
        public readonly Dictionary<Guid, Snapshot> Data = [];
        public readonly List<(Guid Before, string Reason)> Starts = [];
        private int _n;

        public RollbackWorld(Snapshot old, Snapshot live)
        {
            Old = Make(); Live = Make();
            Data[Old.Id] = old; Data[Live.Id] = live;
        }

        private Revision Make() => new(Guid.Parse($"00000000-0000-7000-8000-{++_n:D12}"), DateTimeOffset.UtcNow, null, "x", "", "apply", null, "applied", null, null, "d", DateTimeOffset.UtcNow);

        public ToolRollbackPorts Ports(Revision? current = null) => new(
            _ => Task.FromResult(new LiveState((current ?? Live).Id, "d")),
            (id, _) => Task.FromResult<Revision?>(new[] { Old, Live }.Single(r => r.Id == id)),
            _ => Task.FromResult<IReadOnlyList<Revision>>([Live, Old]),
            (id, _) => Task.FromResult(Data.TryGetValue(id, out var d) ? d : null),
            (before, reason, _) => { Starts.Add((before, reason)); return Task.FromResult<Result<ApplyStarted>>(new ApplyStarted(Guid.NewGuid(), null)); },
            (_, _) => Task.FromResult(TargetReach.Unknown));
    }

    [Fact]
    public async Task The_routine_rollback_refuses_a_way_back_that_touches_a_gate_and_loads_nothing()
    {
        var door = Route("app", signIn: true);
        var w = new RollbackWorld(Snap(door with { Protected = false }), Snap(door));   // the old state had no sign-in
        var done = await RouteToolRollback.RunAsync(null, false, w.Ports(), default);
        Assert.Equal("route.needs_owner", done.Error!.Code);
        Assert.Contains("rollback_to_last_good_with_approval", done.Error.Message);
        Assert.Contains(w.Old.Id.ToString(), done.Error.Message);
        Assert.Empty(w.Starts);
        // the way back adds a route beside the gate (the live state had deleted it): near too
        var w2 = new RollbackWorld(Snap(door, Route("app", "/old")), Snap(door));
        Assert.Equal("route.needs_owner", (await RouteToolRollback.RunAsync(null, false, w2.Ports(), default)).Error!.Code);
        Assert.Empty(w2.Starts);
    }

    [Fact]
    public async Task A_routine_rollback_away_from_a_gate_still_runs()
    {
        var door = Route("admin", signIn: true);
        var w = new RollbackWorld(Snap(door, Route("app")), Snap(door, Route("app"), Route("fresh")));
        var done = await RouteToolRollback.RunAsync(null, false, w.Ports(), default);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(w.Old.Id, w.Starts.Single().Before);
        Assert.DoesNotContain("approved", w.Starts.Single().Reason);
    }

    [Fact]
    public async Task The_approved_rollback_runs_exactly_the_revision_the_preview_named()
    {
        var door = Route("app", signIn: true);
        var w = new RollbackWorld(Snap(door with { Protected = false }), Snap(door));
        var plan = (await RouteToolRollback.PlanAsync(w.Ports(), default)).Value;
        var preview = RouteToolRollback.Preview(plan, w.Old.Id);
        Assert.Equal(w.Old.Id, preview.Revision);
        Assert.True(preview.RevisionMatches);
        Assert.Equal(["app.example.com: the sign-in is switched off"], preview.ProtectedHosts);
        Assert.Single(preview.Changes);
        Assert.False(RouteToolRollback.Preview(plan, Guid.NewGuid()).RevisionMatches);

        // the last good revision is another one now: refused, nothing loaded
        var late = await RouteToolRollback.RunAsync(Guid.NewGuid(), true, w.Ports(), default);
        Assert.Equal("rollback.changed_since_preview", late.Error!.Code);
        Assert.Empty(w.Starts);
        Assert.Equal("rollback.changed_since_preview", (await RouteToolRollback.RunAsync(null, true, w.Ports(), default)).Error!.Code);

        var done = await RouteToolRollback.RunAsync(w.Old.Id, true, w.Ports(), default);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(w.Old.Id, w.Starts.Single().Before);
        Assert.Contains("(approved)", w.Starts.Single().Reason);
    }

    [Fact]
    public async Task A_rollback_with_no_earlier_revision_says_so_for_both_tools()
    {
        var w = new RollbackWorld(Snap(), Snap());
        var adopt = w.Ports() with { Live = _ => Task.FromResult(new LiveState(w.Live.Id, "d", Adopt: true)) };
        Assert.Equal("rollback.none", (await RouteToolRollback.RunAsync(null, false, adopt, default)).Error!.Code);
        Assert.Equal("rollback.none", (await RouteToolRollback.RunAsync(w.Old.Id, true, adopt, default)).Error!.Code);
    }

    // ---------- the tools as the host lists them

    private WebApplicationHolder Host()
    {
        Directory.CreateDirectory(_dir);
        var app = CaddyHost.Build([], b => { b.Configuration["BASE_SECRET_KEY"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()); b.Configuration["BASE_DATA"] = _dir; });
        return new WebApplicationHolder(app.Services.GetServices<IService>().ToList(), app.Services.GetRequiredService(typeof(Base.Web.BaseApp).Assembly.GetType("Base.Web.ToolCatalog")!));
    }

    private sealed record WebApplicationHolder(IReadOnlyList<IService> Services, object Catalog);

    [Fact]
    public void Both_apply_tools_and_both_rollback_tools_are_dangerous_and_the_apply_tools_name_a_preview()
    {
        var all = Host().Services;
        var approved = all.Single(s => s is ApplyStagedWithApproval).Info;
        Assert.Equal(Danger.Dangerous, approved.Danger);
        Assert.Equal(typeof(PreviewApplyStagedWithApproval), approved.Preview);
        Assert.Equal(Danger.Dangerous, all.Single(s => s is ApplyStaged).Info.Danger);   // the owner's rule of 22 Dec: applying to the live proxy is dangerous
        Assert.Equal(typeof(PreviewApplyStagedWithApproval), all.Single(s => s is ApplyStaged).Info.Preview);
        var rollback = all.Single(s => s is RollbackToLastGoodWithApproval).Info;
        Assert.Equal(Danger.Dangerous, rollback.Danger);
        Assert.Equal(typeof(PreviewRollbackToLastGoodWithApproval), rollback.Preview);
        Assert.Equal(Danger.Dangerous, all.Single(s => s is RollbackToLastGood).Info.Danger);
        Assert.Equal(Danger.Dangerous, all.Single(s => s is DiscardStaged).Info.Danger);
        var rollbackPreview = all.Single(s => s is PreviewRollbackToLastGoodWithApproval);
        Assert.Equal(Op.Read, rollbackPreview.Info.Op);
        Assert.NotNull(rollbackPreview.GetType().GetCustomAttribute<NoToolAttribute>());
        var preview = all.Single(s => s is PreviewApplyStagedWithApproval);
        Assert.Equal(Op.Read, preview.Info.Op);
        Assert.NotNull(preview.GetType().GetCustomAttribute<NoToolAttribute>());
    }

    [Fact]
    public void The_tool_list_shows_the_approved_apply_and_its_preview_is_wired()
    {
        var catalog = Host().Catalog;     // the list the app itself builds at its start
        var entries = ((System.Collections.IEnumerable)catalog.GetType().GetProperty("All")!.GetValue(catalog)!).Cast<object>().ToList();
        object Prop(object e, string name) => e.GetType().GetProperty(name)!.GetValue(e)!;
        var entry = entries.Single(e => (string)Prop(e, "Name") == "apply_staged_with_approval");
        Assert.True((bool)Prop(entry, "Main"));
        Assert.Equal(Danger.Dangerous, (Danger)Prop(entry, "Danger"));
        Assert.NotNull(entry.GetType().GetProperty("Preview")!.GetValue(entry));
        Assert.Contains("apply_staged_with_approval", (string)Prop(entry, "ListJson"));
        Assert.Contains(entries, e => (string)Prop(e, "Name") == "apply_staged");
        var back = entries.Single(e => (string)Prop(e, "Name") == "rollback_to_last_good_with_approval");
        Assert.Equal(Danger.Dangerous, (Danger)Prop(back, "Danger"));
        Assert.NotNull(back.GetType().GetProperty("Preview")!.GetValue(back));
        Assert.DoesNotContain(entries, e => (string)Prop(e, "Name") == "preview_rollback_to_last_good_with_approval");
        Assert.DoesNotContain(entries, e => (string)Prop(e, "Name") == "preview_apply_staged_with_approval");
    }
}
