using Base.Core;
using Base.Service;
using Base.Web;
using Caddy.Apps;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// SEC-03 on 1.0: every thing the app lets somebody do is a service, and each service says who may call it. The 0.x tests read the endpoints and the role each demanded; these read the services of the real host (the table of
/// docs/migration-1.0.md) and the addresses the base maps for them. The framework checks the area and the permission before any service runs (its own tests cover that); what is tested here is what Caddy declared.
/// </summary>
public sealed class ServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-svc-" + Guid.NewGuid().ToString("N"));

    /// <summary>The services of the host as it is built for a real start (nothing is started, no database is asked).</summary>
    private IReadOnlyList<IService> Services()
    {
        Directory.CreateDirectory(_dir);
        var app = CaddyHost.Build([], b => { b.Configuration["BASE_SECRET_KEY"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()); b.Configuration["BASE_DATA"] = _dir; });
        return [.. app.Services.GetServices<IService>()];
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>The reads that 0.x left open to every signed-in person (no role on the endpoint): the data of the installation that the pages and forms of every role may show. Everything else of Caddy is for the administrator.</summary>
    private static readonly string[] OpenReads =
        ["ReadDomains", "ReadRoutes", "ReadRouteTable", "ReadRoute", "ReadProxyStatus", "ReadCertificates", "ReadRevisions", "ReadRevision", "ReadDdnsJobs", "ReadStatsHosts", "ReadProviders"];

    /// <summary>The reads of the pages of the domains (group A of the pilot): the data of the installation that 0.x left open to every signed-in person (the list of domains, the certificates, the jobs and the routes of a domain).</summary>
    private static readonly string[] OpenReadsOfDomains = ["ReadDomainList", "ReadDomain", "ReadDomainCerts", "ReadDomainRoutes", "ReadDomainDdns"];

    /// <summary>The reads that return addresses or cost a login at the provider: the administrator too.</summary>
    private static readonly string[] AdminReads =
        ["ReadRouteFacts", "ReadProtection", "ReadProtectionSpan", "ReadBlocks", "ReadTrusted", "ReadStats", "ReadReaderStatus", "ReadDnsRecords", "ReadShield", "LookupCountry", "ReadProviderList", "ReadProvider", "ReadProviderCalls"];

    [Fact]
    public void Every_service_that_changes_something_demands_the_administrator()   // 0.x: Every_endpoint_that_changes_something_demands_the_administrator
    {
        var all = Services().Where(s => s.GetType().Namespace == "Caddy.Services").ToList();
        Assert.True(all.Count >= 60, $"{all.Count} services");
        foreach (var s in all)
        {
            var name = s.GetType().Name;
            Assert.True(s.Info.Area is Area.User or Area.Admin, $"{name}: Caddy has no public, door or system service (its doors are the raw endpoints of the gate and the apps)");
            if (OpenReads.Contains(name) || OpenReadsOfDomains.Contains(name)) { Assert.True(s.Info.Op is Op.Read or Op.Execute, $"{name} is open to every signed-in person and so must only read"); continue; }
            Assert.True(s.Info.Area == Area.Admin, $"{name} must demand the administrator");
        }
        Assert.All(OpenReads.Concat(OpenReadsOfDomains), n => Assert.Contains(all, s => s.GetType().Name == n));            // the list names services that exist
    }

    [Fact]
    public void Reads_that_return_addresses_or_cost_a_provider_login_demand_the_administrator_too()
    {
        var all = Services();
        foreach (var name in AdminReads) Assert.Equal(Area.Admin, all.Single(s => s.GetType().Name == name).Info.Area);
    }

    [Fact]
    public void Every_service_of_the_owners_side_of_the_apps_demands_the_administrator_and_stays_off_the_door_path()
    {
        var all = Services();
        var grants = all.Where(s => s.Info.Permission == "apps.manage").ToList();
        Assert.True(grants.Count >= 7);
        Assert.All(grants, s => Assert.Equal(Area.Admin, s.Info.Area));   // reads too: the list names the key ids
        // the proxy answers 404 for /api/apps on every public host; the owner's page reaches the app through the proxy, so nothing of the owner's lives there
        Assert.DoesNotContain(ServiceEndpoints.Declared(all, CaddyHost.Options.Doors), e => e.Path.StartsWith("/api/apps", StringComparison.OrdinalIgnoreCase) || e.Path.StartsWith("/api/gate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_addresses_the_services_keep_for_scripts_are_exactly_these_and_all_under_api()
    {
        var declared = ServiceEndpoints.Declared(Services(), CaddyHost.Options.Doors).Select(e => $"{e.Method} {e.Path}").Order().ToArray();
        Assert.Equal(
        [
            "DELETE /api/routes/{id}",
            "GET /api/base/chat-demo/resume", /* the made-up chat of base's catalogue: signed in only, in memory, nothing real */
            "GET /api/blocks", "GET /api/ddns-jobs", "GET /api/dns/{id}/records", "GET /api/proxy/log", "GET /api/proxy/status", "GET /api/revisions", "GET /api/revisions/{id}", "GET /api/shield", "GET /api/shield/country", "GET /api/stats/reader",
            "POST /api/base/chat-demo/stop", "POST /api/base/chat-demo/turn",
            "POST /api/blocks", "POST /api/desk", "POST /api/dns/{id}/apply", "POST /api/dns/{id}/preview", "POST /api/proxy/apply", "POST /api/proxy/preview", "POST /api/revisions/{id}/back-to", "POST /api/revisions/{id}/preview", "POST /api/shield/refresh", "POST /api/stats/maintain",
        ], declared);
        Assert.All(declared, a => Assert.StartsWith("/api/", a[(a.IndexOf(' ') + 1)..]));
    }

    [Fact]
    public void Every_permission_a_service_or_a_page_names_is_one_of_the_known_keys()
    {
        string[] known = ["proxy.read", "proxy.write", "proxy.apply", "dns.read", "dns.write", "protection.read", "protection.write", "stats.read", "stats.write", "apps.manage", "shield.read", "shield.write", Permissions.Session,
            Base.Ui.PageAttribute.Public /* the gate's refusal page */, Base.Accounts.BasePermissions.Settings /* the proxy's settings page saves through the base's service for the installation */];
        Assert.All(Services().Where(s => s.GetType().Namespace == "Caddy.Services"), s => Assert.Contains(s.Info.Permission, known));
        var pages = typeof(CaddyHost).Assembly.GetTypes().Select(t => (t, a: (Base.Ui.PageAttribute?)Attribute.GetCustomAttribute(t, typeof(Base.Ui.PageAttribute)))).Where(x => x.a is not null);
        Assert.All(pages, x => Assert.Contains(x.a!.Permission, known));
    }

    [Fact]
    public void The_door_of_the_apps_is_one_prefix_with_an_eight_kilobyte_body_and_a_check_of_its_own()
    {
        var door = Caddy.Apps.AppEndpoints.Door;
        Assert.Equal("/api/apps/v1", door.Prefix); Assert.Equal(8192, door.MaxBodyBytes);
        Assert.True(door.Covers("/api/apps/v1/routes/x.example.com")); Assert.True(door.Covers("/API/APPS/V1/grant")); Assert.False(door.Covers("/api/apps/v10/grant")); Assert.False(door.Covers("/api/app-grants"));
        var found = new List<RouteEndpoint>();
        var builder = WebApplication.CreateSlimBuilder(); builder.Services.AddSingleton<AppService>(_ => null!); builder.Services.AddSingleton<SetupService>(_ => null!); var app = builder.Build(); app.MapAppDoor();
        found.AddRange(((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>());
        Assert.All(found, e => Assert.StartsWith("/api/apps/v1", e.RoutePattern.RawText));                                                // the whole door lives under its prefix
        Assert.Equal(["DELETE /api/apps/v1/routes/{host}", "GET /api/apps/v1/grant", "GET /api/apps/v1/proposal/{app}", "GET /api/apps/v1/routes", "GET /api/apps/v1/routes/{host}", "GET /api/apps/v1/setup/domain", "POST /api/apps/v1/setup/domain", "PUT /api/apps/v1/routes/{host}", "PUT /api/apps/v1/routes/{host}/maintenance"],
            found.Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>() is { } m && m.HttpMethods.Count == 1).Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0]} {e.RoutePattern.RawText}").Order().ToArray());
    }
}
