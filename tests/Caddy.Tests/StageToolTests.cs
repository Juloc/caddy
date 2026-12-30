using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Proxy;
using Caddy.Services;
using Microsoft.Extensions.DependencyInjection;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Tests;

/// <summary>
/// The four stage tools against the real database (docs/ROUTE-TOOLS.md): what a tool may never change (a locked host, a route an app made, a route with its own configuration) stays as it is and nothing is staged,
/// and the same tool does stage an ordinary route (TEST-01).
/// </summary>
public class StageToolTests
{
    private sealed record World(AppKit Kit, string Admin, Guid Plain, Guid Locked, Guid OfApp, Guid Own) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    /// <summary>example.com with an ordinary route, one on the locked host, one an app made and one with its own configuration.</summary>
    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        var domain = await kit.DomainAsync("example.com");
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('proxy.lockedHosts', '[\"safe.example.com\"]'::jsonb)", default);
        var grant = await kit.App.Services.GetRequiredService<Caddy.Apps.AppStore>().CreateAsync(new Caddy.Apps.GrantInput("pages", "Pages", "pages-host", 8081, false, "public", [domain], [], true, 5, 5));
        Assert.True(grant.Ok);
        var plain = await kit.RouteAsync(domain, "plain");
        var locked = await kit.RouteAsync(domain, "safe");
        var ofApp = await kit.RouteAsync(domain, "site", madeBy: grant.Value.Grant.Id);
        var own = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, custom_text, custom_adapted, enabled) values ($1, $2, 'own', '/', 'custom', 'respond ok', '[]'::jsonb, true)", default, own, domain);
        return new World(kit, (await kit.AdminAsync()).Token, plain, locked, ofApp, own);
    }

    private static async Task<Result<TOut>> Run<TTool, TIn, TOut>(World w, TIn input) where TTool : Service<TIn, TOut>
    {
        await using var scope = w.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(w.Admin, default));
        return await request.Run(ActivatorUtilities.CreateInstance<TTool>(scope.ServiceProvider), input, default);
    }

    private static Task<string?> State(World w) =>
        w.Kit.Data.ScalarAsync<string?>("select string_agg(concat_ws(' ', id, label, upstream_host, upstream_port, enabled), ';' order by id) from routes", default);
    private static Task<long> StagedCount(World w) => w.Kit.Data.ScalarAsync<long>("select count(*) from tool_staged", default);

    private static async Task Refused<TOut>(World w, string code, Func<Task<Result<TOut>>> call)
    {
        var before = await State(w);
        var result = await call();
        Assert.False(result.Ok);
        Assert.Equal(code, result.Error!.Code);
        Assert.Equal(before, await State(w));
        Assert.Equal(0, await StagedCount(w));
    }

    [Fact]
    public async Task Stage_create_refuses_a_locked_host_the_name_of_an_app_route_and_its_own_configuration()
    {
        await using var w = await StartAsync();
        Task<Result<RouteData>> Create(string label, string? kind = null) => Run<StageRouteCreate, StageRouteIn, RouteData>(w, new(Domain: "example.com", Label: label, Kind: kind, UpstreamHost: "up", UpstreamPort: 9100));
        await Refused(w, "route.locked", () => Run<StageRouteCreate, StageRouteIn, RouteData>(w, new(Domain: "example.com", Label: "safe", PathPrefix: "/api", UpstreamHost: "up", UpstreamPort: 9100)));
        await Refused(w, "route.duplicate", () => Create("site"));
        await Refused(w, "route.kind_not_for_tools", () => Create("fresh", RouteKinds.Custom));
        Assert.True((await Create("fresh")).Ok);
        Assert.Equal(1, await StagedCount(w));
    }

    [Fact]
    public async Task Stage_update_refuses_a_locked_host_a_route_of_an_app_and_its_own_configuration()
    {
        await using var w = await StartAsync();
        Task<Result<RouteData>> Update(Guid id, string? label = null) => Run<StageRouteUpdate, StageRouteIn, RouteData>(w, new(Id: id, Label: label, UpstreamPort: 9100));
        await Refused(w, "route.locked", () => Update(w.Locked));
        await Refused(w, "route.locked", () => Update(w.Plain, "safe"));   // moving an ordinary route onto the locked host
        await Refused(w, "route.made_by_app", () => Update(w.OfApp));
        await Refused(w, "route.kind_not_for_tools", () => Update(w.Own));
        Assert.True((await Update(w.Plain)).Ok);
        Assert.Equal(1, await StagedCount(w));
    }

    [Fact]
    public async Task Stage_switch_refuses_a_locked_host_a_route_of_an_app_and_its_own_configuration()
    {
        await using var w = await StartAsync();
        Task<Result<RouteData>> Off(Guid id) => Run<StageRouteEnabled, ActiveChange, RouteData>(w, new(id, false));
        await Refused(w, "route.locked", () => Off(w.Locked));
        await Refused(w, "route.made_by_app", () => Off(w.OfApp));
        await Refused(w, "route.kind_not_for_tools", () => Off(w.Own));
        Assert.True((await Off(w.Plain)).Ok);
        Assert.Equal(1, await StagedCount(w));
    }

    [Fact]
    public async Task Stage_delete_refuses_a_locked_host_a_route_of_an_app_and_its_own_configuration()
    {
        await using var w = await StartAsync();
        Task<Result<None>> Delete(Guid id) => Run<StageRouteDelete, ById, None>(w, new(id));
        await Refused(w, "route.locked", () => Delete(w.Locked));
        await Refused(w, "route.made_by_app", () => Delete(w.OfApp));
        await Refused(w, "route.kind_not_for_tools", () => Delete(w.Own));
        Assert.True((await Delete(w.Plain)).Ok);
        Assert.Equal(1, await StagedCount(w));
    }
}
