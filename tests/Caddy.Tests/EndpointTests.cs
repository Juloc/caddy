using Base.Accounts;
using Base.Web.Auth;
using Caddy.Apps;
using Caddy.Dns;
using Caddy.Import;
using Caddy.Protection;
using Caddy.Proxy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>SEC-03: every endpoint that changes something declares the role it needs; the guard checks it before any handler runs.</summary>
public class EndpointTests
{
    private static List<RouteEndpoint> Endpoints()
    {
        var builder = WebApplication.CreateSlimBuilder();
        // only so that the parameters of the handlers are known as services: nothing is resolved, no request is made
        builder.Services.AddSingleton<ProxyStore>(_ => null!);
        builder.Services.AddSingleton<Caddy.Dns.ProviderChecks>(_ => null!);
        builder.Services.AddSingleton<Caddy.Dns.DnsService>(_ => null!);
        builder.Services.AddSingleton<Caddy.Dns.ProviderCallLog>(_ => null!);
        builder.Services.AddSingleton<Caddy.Protection.BlockService>(_ => null!);
        builder.Services.AddSingleton<Caddy.Protection.ProtectionService>(_ => null!);
        builder.Services.AddSingleton<Caddy.Dns.DdnsRunner>(_ => null!);
        builder.Services.AddSingleton<Caddy.Import.ImportService>(_ => null!);
        builder.Services.AddSingleton<CustomRouteChecker>(_ => null!);
        builder.Services.AddSingleton<CertificateService>(_ => null!);
        builder.Services.AddSingleton<RevisionStore>(_ => null!);
        builder.Services.AddSingleton<ApplyEngine>(_ => null!);
        builder.Services.AddSingleton<ProxyStatusService>(_ => null!);
        builder.Services.AddSingleton<ProxyLive>(_ => null!);
        builder.Services.AddSingleton<IProxyGateway>(_ => null!);
        builder.Services.AddSingleton<IProxySettingsSource>(_ => null!);
        builder.Services.AddSingleton<Caddy.Statistics.StatsQuery>(_ => null!);
        builder.Services.AddSingleton<Caddy.Statistics.StatsStore>(_ => null!);
        builder.Services.AddSingleton<Caddy.Statistics.AccessLogReader>(_ => null!);
        builder.Services.AddSingleton<Caddy.Statistics.StatsMaintenance>(_ => null!);
        builder.Services.AddSingleton<Base.Web.Settings.SettingsStore>(_ => null!);
        builder.Services.AddSingleton<AppStore>(_ => null!);
        builder.Services.AddSingleton<AppService>(_ => null!);
        builder.Services.AddSingleton<AppApplier>(_ => null!);
        var app = builder.Build();
        app.MapProxyData();
        app.MapProxyApply();
        app.MapImport();
        app.MapDns();
        app.MapDdns();
        app.MapProtection();
        app.MapAppGrants();
        Caddy.Statistics.StatsEndpoints.MapStats(app);
        Caddy.Live.LiveEndpoints.MapLive(app);
        return [.. ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()];
    }

    [Fact]
    public void Every_endpoint_that_changes_something_demands_the_administrator()
    {
        var all = Endpoints();
        Assert.True(all.Count >= 46);
        foreach (var e in all)
        {
            var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods;
            var role = e.Metadata.GetMetadata<RoleRequirement>()?.Role;
            var name = $"{string.Join(",", methods)} {e.RoutePattern.RawText}";
            if (methods.Contains("GET")) continue;                         // reading needs a session, which the guard checks for every path under /api
            Assert.True(role == Roles.Admin, $"{name} must demand the role admin");
        }
    }

    [Fact]
    public void Everything_lives_under_api_so_the_guard_covers_it()
    {
        Assert.All(Endpoints(), e => Assert.StartsWith("/api/", e.RoutePattern.RawText));
    }

    [Theory]
    [InlineData("/api/protection")] [InlineData("/api/protection/span")] [InlineData("/api/blocks")] [InlineData("/api/protection/trusted")] [InlineData("/api/stats")] [InlineData("/api/stats/live")] [InlineData("/api/stats/reader")] [InlineData("/api/live/protection")] [InlineData("/api/live/stats")]
    [InlineData("/api/dns/{domainId:guid}/records")] [InlineData("/api/dns/changes")]
    public void Reads_that_return_addresses_or_cost_a_provider_login_demand_the_administrator_too(string pattern)
    {
        var e = Endpoints().Single(x => x.RoutePattern.RawText == pattern && x.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("GET"));
        Assert.Equal(Roles.Admin, e.Metadata.GetMetadata<RoleRequirement>()?.Role);
    }

    [Fact]
    public void Every_endpoint_of_the_owners_side_of_the_apps_demands_the_administrator_and_stays_off_the_door_path()
    {
        var grants = Endpoints().Where(e => e.RoutePattern.RawText!.StartsWith("/api/app-grants")).ToList();
        Assert.True(grants.Count >= 7);
        Assert.All(grants, e => Assert.Equal(Roles.Admin, e.Metadata.GetMetadata<RoleRequirement>()?.Role));   // reads too: the list names the key ids
        // the proxy answers 404 for /api/apps on every public host; the owner's page reaches the app through the proxy, so nothing of the owner's lives there
        Assert.DoesNotContain(Endpoints(), e => e.RoutePattern.RawText!.StartsWith("/api/apps"));
    }

    [Fact]
    public void The_door_of_the_apps_is_one_prefix_with_a_one_kilobyte_body_and_a_check_of_its_own()
    {
        var door = Caddy.Apps.AppEndpoints.Door;
        Assert.Equal("/api/apps/v1", door.Prefix); Assert.Equal(1024, door.MaxBodyBytes);
        Assert.True(door.Covers("/api/apps/v1/routes/x.example.com")); Assert.True(door.Covers("/API/APPS/V1/grant")); Assert.False(door.Covers("/api/apps/v10/grant")); Assert.False(door.Covers("/api/app-grants"));
        var found = new List<RouteEndpoint>();
        var builder = WebApplication.CreateSlimBuilder(); builder.Services.AddSingleton<AppService>(_ => null!); var app = builder.Build(); app.MapAppDoor();
        found.AddRange(((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>());
        Assert.All(found, e => Assert.StartsWith("/api/apps/v1", e.RoutePattern.RawText));                                                // the whole door lives under its prefix
        Assert.Equal(["DELETE /api/apps/v1/routes/{host}", "GET /api/apps/v1/grant", "GET /api/apps/v1/routes", "GET /api/apps/v1/routes/{host}", "PUT /api/apps/v1/routes/{host}"],
            found.Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>() is { } m && m.HttpMethods.Count == 1).Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0]} {e.RoutePattern.RawText}").Order().ToArray());
    }
}
