using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Caddy.Proxy;

/// <summary>A DNS provider as the builder sees it: never the secret, only whether there is one (the module reads it from a file).</summary>
public sealed record ProviderData(Guid Id, string Kind, string Label, string CustomerNumber, string Endpoint, bool HasSecret);

/// <summary>
/// A domain. <c>ExtraWildcards</c>: labels X for which the wildcard plan also gets the certificate <c>*.X.name</c> (ARCHITECTURE.md, section 1); null in an older revision's data means none.
/// </summary>
public sealed record DomainData(Guid Id, string Name, string CertPlan, bool CoverApex, string Challenge, Guid? DnsProviderId, bool Enabled, IReadOnlyList<string>? ExtraWildcards = null)
{
    /// <summary>The extra labels, never null.</summary>
    [JsonIgnore] public IReadOnlyList<string> Extra => ExtraWildcards ?? [];
}

public sealed record RouteData(
    Guid Id, Guid DomainId, string Label, string PathPrefix, string Kind, int Position, bool Enabled, string CertSource,
    string? UpstreamHost, int? UpstreamPort, bool UpstreamTls, bool UpstreamTlsSkipVerify, bool PreserveHost,
    string? RedirectTarget, bool RedirectPermanent,
    string? CustomText, JsonNode? CustomAdapted,
    int? AnswerStatus, string? AnswerBody, string Note = "", bool Protected = false, Guid? AccessGroupId = null,
    Guid? MadeBy = null,   // milestone 7: the grant of the app that made this route (null = by hand)
    bool HomeOnly = false,   // section 13: a client outside the home network is answered 403 before anything else
    string? AbroadPath = null,   // section 12: one exact path where only a POST skips the country rule (a signed webhook); null = none
    bool Maintenance = false,   // section 15: the wait page stands in for an upstream that fails (set by the door of the apps, from routes.maintenance_until)
    string? MaintenanceDetails = null,   // section 15: the https address the wait page links as "Details"; null = no link
    bool World = false);   // section 12: the whole host skips the country rule

/// <summary>The wanted state at one moment: what a revision stores as its data, and the whole input of the pure builder.</summary>
public sealed record Snapshot(IReadOnlyList<ProviderData> Providers, IReadOnlyList<DomainData> Domains, IReadOnlyList<RouteData> Routes);

/// <summary>What the builder needs besides the data (settings; ARCHITECTURE.md, section 1).</summary>
public sealed record ProxySettings(string AcmeIssuer = "acme", string? AcmeEmail = null, bool AcmeStaging = false, int CanaryPort = 18999,
    string AdminListen = "unix//run/caddy/admin/admin.sock|0660", string LogFile = "/run/caddy/logs/access.json",
    // the app's side: where it reaches the proxy and where it writes the secret files (the builder does not look at these)
    string AdminSocket = "/run/caddy/admin/admin.sock", string ProbeAddress = "caddy:443", string? CanaryHost = null, string SecretDirectory = "/run/caddy/secrets", string? AcmeDirectory = null, bool DevSetup = false, int WarnDays = 21, int CriticalDays = 7,
    // the gate (milestone 2): the app's public address (where people sign in), the app as the proxy reaches it, the port visitors use on the proxy
    string? AppUrl = null, string AppUpstream = "caddy-app:8080", int PublicPort = 443, string ProxySecretDirectory = "/run/caddy/secrets", IReadOnlyList<string>? CustomHandlers = null, IReadOnlyList<string>? DdnsServicesV4 = null, IReadOnlyList<string>? DdnsServicesV6 = null,
    // the guard module (milestone 4): the limiter's values, the owner's allow-list, and the two files in the shared folder
    bool GuardEnabled = true, int GuardRequests = 300, string GuardWindow = "1m", int GuardBurst = 60, string GuardBlock = "15m", IReadOnlyList<string>? GuardTrustedProxy = null, IReadOnlyList<string>? GuardAllowlist = null,
    string GuardBlocklistFile = "/run/caddy/guard/blocklist.txt", string GuardEventLog = "/run/caddy/guard/events.json",
    // block lists and country rules (milestone 8, ARCHITECTURE.md section 12): null = none
    Caddy.Shield.Shield? Shield = null,
    // the hosts the owner reaches the server through (JulOS, Caddy's own page, the Docker app): no tool changes their routes (ROUTE-TOOLS.md)
    IReadOnlyList<string>? LockedHosts = null,
    // section 13: the owner's own addresses (the fixed list of the Protection pages and the allow-list), canonical, for the routes that answer the home network only. They are part of a revision's settings,
    // so an apply of an app and "back to this revision" build the same configuration.
    IReadOnlyList<string>? HomeAddresses = null,
    // section 13: the gateway addresses of the Docker networks (found by the app plus the setting proxy.gateways), canonical and sorted; a client with one of these addresses is never the home network and never exempt from the country rule. null = none known.
    IReadOnlyList<string>? Gateways = null,
    // section 16: where a request by IP address goes while the instance has no domain (host:port); null = nowhere (the 404 of a host nobody owns)
    string? BootUpstream = null,
    IReadOnlyList<string>? BootRoutes = null,   // the entries "host=host:port" of CADDY_BOOT_ROUTES (section 16): the endpoint the proxy asks before it makes a certificate on demand knows their hosts
    // other names under which route targets reach this app (found by resolving them when the settings are read): their hosts get the same closed door as the app's own
    IReadOnlyList<string>? AppAliases = null);

/// <summary>The document sent to Caddy, in canonical form (keys sorted, no spaces), and its SHA-256.</summary>
public sealed record ProxyConfig(string Json, string Digest);

public static class RouteKinds
{
    public const string Proxy = "proxy", Redirect = "redirect", Answer = "answer", Custom = "custom";
    public static readonly string[] All = [Proxy, Redirect, Answer, Custom];
}

/// <summary>Enums travel as words in camelCase ("rolledBack"), never as numbers.</summary>
public sealed class CamelEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase) where T : struct, Enum;
