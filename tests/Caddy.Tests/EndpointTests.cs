using Base.Accounts;
using Base.Web.Auth;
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
        var app = builder.Build();
        app.MapProxyData();
        app.MapProxyApply();
        app.MapImport();
        app.MapDns();
        app.MapDdns();
        app.MapProtection();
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
    [InlineData("/api/protection")] [InlineData("/api/blocks")] [InlineData("/api/protection/trusted")] [InlineData("/api/stats")] [InlineData("/api/stats/live")] [InlineData("/api/stats/reader")] [InlineData("/api/live/protection")] [InlineData("/api/live/stats")]
    [InlineData("/api/dns/{domainId:guid}/records")] [InlineData("/api/dns/changes")]
    public void Reads_that_return_addresses_or_cost_a_provider_login_demand_the_administrator_too(string pattern)
    {
        var e = Endpoints().Single(x => x.RoutePattern.RawText == pattern && x.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("GET"));
        Assert.Equal(Roles.Admin, e.Metadata.GetMetadata<RoleRequirement>()?.Role);
    }
}
