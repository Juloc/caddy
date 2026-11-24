using System.Text.Json.Nodes;

namespace Caddy.Proxy;

/// <summary>A DNS provider as the builder sees it: never the secret, only whether there is one (the module reads it from a file).</summary>
public sealed record ProviderData(Guid Id, string Kind, string Label, string CustomerNumber, string Endpoint, bool HasSecret);

public sealed record DomainData(Guid Id, string Name, string CertPlan, bool CoverApex, string Challenge, Guid? DnsProviderId, bool Enabled);

public sealed record RouteData(
    Guid Id, Guid DomainId, string Label, string PathPrefix, string Kind, int Position, bool Enabled, string CertSource,
    string? UpstreamHost, int? UpstreamPort, bool UpstreamTls, bool UpstreamTlsSkipVerify, bool PreserveHost,
    string? RedirectTarget, bool RedirectPermanent,
    string? CustomText, JsonNode? CustomAdapted,
    int? AnswerStatus, string? AnswerBody, string Note = "");

/// <summary>The wanted state at one moment: what a revision stores as its data, and the whole input of the pure builder.</summary>
public sealed record Snapshot(IReadOnlyList<ProviderData> Providers, IReadOnlyList<DomainData> Domains, IReadOnlyList<RouteData> Routes);

/// <summary>What the builder needs besides the data (settings; ARCHITECTURE.md, section 1).</summary>
public sealed record ProxySettings(string AcmeIssuer = "acme", string? AcmeEmail = null, bool AcmeStaging = false, int CanaryPort = 18999,
    string AdminListen = "unix//run/caddy-admin/admin.sock|0660", string LogFile = "/var/log/caddy/access.json");

/// <summary>The document sent to Caddy, in canonical form (keys sorted, no spaces), and its SHA-256.</summary>
public sealed record ProxyConfig(string Json, string Digest);

public static class RouteKinds
{
    public const string Proxy = "proxy", Redirect = "redirect", Answer = "answer", Custom = "custom";
    public static readonly string[] All = [Proxy, Redirect, Answer, Custom];
}
