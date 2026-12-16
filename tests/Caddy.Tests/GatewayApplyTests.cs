using System.Text.Json.Nodes;
using Caddy.Proxy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>
/// The gateway addresses are facts of the machine (ARCHITECTURE.md, section 13): an apply built from a stored revision takes the current ones, and the start brings them into the running configuration with one apply of the live revision (TEST-01).
/// Made-up data only (192.0.2.x, 172.16.5.x, example.com).
/// </summary>
public class GatewayApplyTests
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static readonly string[] Gw = ["172.16.5.1"];
    private readonly FakeGateway _gw = new();
    private readonly MemoryRevisions _rev = new();
    private readonly FakeData _data = new();
    private readonly ApplyEngine _engine;

    public GatewayApplyTests()
    {
        _engine = new ApplyEngine(_gw, new FakeLock(), _data, _data, _data, _rev) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        _data.Data = Snap(Route("todo", home: true));
    }

    private static RouteData Route(string label, bool home = false) =>
        new(Guid.CreateVersion7(), DomainId, label, "/", "proxy", 0, true, "inherit", "up", 9000, false, false, true, null, false, null, null, null, null, HomeOnly: home);
    private static Snapshot Snap(params RouteData[] r) => new([], [new DomainData(DomainId, "example.com", "single", true, "http", null, true)], r);

    private ProxyBackground Start(IRevisionStore? revisions = null) => new(_engine, NullLogger<ProxyBackground>.Instance, revisions ?? _rev, null, _data);

    /// <summary>The matcher sets of the home refusal of the route in the running configuration (two when the gateways are in it).</summary>
    private int RefusalSets()
    {
        var routes = JsonNode.Parse(_gw.Running!)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
        return routes.Single(r => r!["handle"]?[0]?["status_code"]?.GetValue<int>() == 403)!["match"]!.AsArray().Count;
    }

    private async Task OwnerAppliesWithoutGateways()
    {
        _data.Settings = new ProxySettings();
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default);
        Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Equal(1, RefusalSets());
    }

    [Fact]
    public async Task An_apply_built_from_stored_settings_takes_the_current_gateways_and_not_the_stored_ones()
    {
        await OwnerAppliesWithoutGateways();
        var stored = _rev.Settings[_rev.LiveId!.Value];
        Assert.Null(stored.Gateways);
        _data.Settings = new ProxySettings(Gateways: Gw);
        var data = (await _rev.DataAsync(_rev.LiveId!.Value, default))!;
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "app", "", Snapshot: data, Kind: "app", Settings: stored, ExpectLiveRevision: _rev.LiveId, KeepSecretFiles: true), default);
        Assert.Equal(ApplyState.Applied, r.Value.State);
        Assert.Equal(2, RefusalSets());                                                      // the gateway refusal is in the running configuration
        Assert.Equal(Gw, _rev.Settings[r.Value.RevisionId!.Value].Gateways);                 // and the revision says what it was built with
        // the other way: a gateway that is gone from the machine goes from the configuration at the next apply
        _data.Settings = new ProxySettings();
        var again = await _engine.ApplyAsync(new ApplyRequest(null, "app", "", Snapshot: data, Kind: "app", Settings: _rev.Settings[r.Value.RevisionId!.Value], ExpectLiveRevision: r.Value.RevisionId, KeepSecretFiles: true), default);
        Assert.Equal(ApplyState.Applied, again.Value.State);
        Assert.Equal(1, RefusalSets());
    }

    [Fact]
    public async Task The_start_applies_the_live_revision_with_the_current_gateways_with_the_same_routes_and_one_neutral_history_line()
    {
        await OwnerAppliesWithoutGateways();
        var liveBefore = _rev.LiveId;
        _data.Data = Snap(Route("todo", home: true), Route("draft"));                        // the owner's unapplied work never goes along
        _data.Settings = new ProxySettings(Gateways: Gw);
        Assert.Equal(GatewayCatchUp.Applied, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(2, RefusalSets());
        Assert.DoesNotContain("draft.example.com", _gw.Running!);
        var made = _rev.Items.Last();
        Assert.Equal("gateways", made.Rev.Kind); Assert.Equal(RevisionReason.Code("gateways"), made.Rev.Reason); Assert.Equal(RevisionReason.Code("gateways"), made.Rev.ActorName);
        Assert.Equal(_rev.Items.Single(i => i.Rev.Id == liveBefore).Data.Routes.Select(r => r.Id), made.Data.Routes.Select(r => r.Id));   // the same routes
        Assert.Equal(made.Rev.Id, _rev.LiveId); Assert.Equal("applied", _rev.Get(made.Rev.Id).State);
        Assert.Equal(Gw, _rev.Settings[made.Rev.Id].Gateways);
        // once is enough: the live revision carries them now
        var loads = _gw.Loads.Count;
        Assert.Equal(GatewayCatchUp.NotNeeded, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(loads, _gw.Loads.Count);
    }

    [Fact]
    public async Task The_start_does_nothing_when_the_gateways_are_the_same_or_none_are_known_or_the_live_revision_is_a_first_read()
    {
        await OwnerAppliesWithoutGateways();
        var loads = _gw.Loads.Count;
        Assert.Equal(GatewayCatchUp.NotNeeded, await Start().CatchUpGatewaysAsync(default));      // none then, none now
        Assert.Equal(GatewayCatchUp.NotNeeded, await new ProxyBackground(_engine, NullLogger<ProxyBackground>.Instance).CatchUpGatewaysAsync(default));
        _data.Settings = new ProxySettings(Gateways: Gw);
        _rev.LiveIsAdopt = true;                                                                 // the first read of a proxy this app did not make
        Assert.Equal(GatewayCatchUp.NotNeeded, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(loads, _gw.Loads.Count);
        var empty = new MemoryRevisions();                                                       // nothing was ever applied
        Assert.Equal(GatewayCatchUp.NotNeeded, await Start(empty).CatchUpGatewaysAsync(default));
    }

    [Fact]
    public async Task A_start_apply_that_fails_leaves_the_old_configuration_and_the_live_revision()
    {
        await OwnerAppliesWithoutGateways();
        var running = _gw.Running; var live = _rev.LiveId; var items = _rev.Items.Count;
        _data.Settings = new ProxySettings(Gateways: Gw);
        _gw.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "no"));
        Assert.Equal(GatewayCatchUp.Failed, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(running, _gw.Running); Assert.Equal(live, _rev.LiveId);
        Assert.Equal("rejected", _rev.Items.Last().Rev.State);
        // a proxy that was changed by hand is not touched at all
        _gw.Running = """{"admin":{"listen":"x"},"apps":{"http":{"servers":{}}}}""";
        var loads = _gw.Loads.Count;
        Assert.Equal(GatewayCatchUp.Failed, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(loads, _gw.Loads.Count);
        Assert.True(_rev.Items.Count > items);
    }

    [Fact]
    public async Task When_the_gateways_change_nothing_in_the_document_the_start_loads_nothing_and_makes_no_history_line()
    {
        _data.Data = Snap(Route("plain"));                                                      // no home-only route and no country rule: the gateways are not in the document
        _data.Settings = new ProxySettings();
        Assert.Equal(ApplyState.Applied, (await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default)).Value.State);
        var loads = _gw.Loads.Count; var items = _rev.Items.Count;
        _data.Settings = new ProxySettings(Gateways: Gw);
        Assert.Equal(GatewayCatchUp.Applied, await Start().CatchUpGatewaysAsync(default));
        Assert.Equal(loads, _gw.Loads.Count); Assert.Equal(items, _rev.Items.Count);
    }
}
