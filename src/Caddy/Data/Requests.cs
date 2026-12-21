using Base.Core;

namespace Caddy;

// The inputs of the services of Caddy (Service/): plain records, as the pages and the JSON doors send them. Each service checks its own input (Validate); a field that is not sent is null.

/// <summary>An id alone: the thing to read, change or delete.</summary>
public sealed record ById(Guid Id);

/// <summary>A page of a list by cursor (LIST-01).</summary>
/// <summary>The list of all certificates: the cursor and, optionally, the name of one domain to show only its certificates (user test C2).</summary>
/// <summary>Which certificates: of one domain or several (a comma between), whose name holds <paramref name="Q"/>, in the order of <paramref name="Sort"/> (<c>expiry</c>, the default, <c>name</c> or <c>checked</c>).</summary>
public sealed record CertificatesIn(string? Cursor = null, string? Domain = null, string? Q = null, string? Sort = null, bool Descending = false);

public sealed record PageIn(int? Limit = null, string? Cursor = null)
{
    public PageRequest Request => PageRequest.From(Limit, Cursor);
}

/// <summary>The keys of a DNS provider account never print, even in a log line or a test message.</summary>
public sealed record NewProvider(string? Label, string? CustomerNumber, string? Endpoint, string? ApiKey, string? ApiPassword, string? Kind = null)
{
    public override string ToString() => $"NewProvider {{ Kind = {Kind}, Label = {Label}, CustomerNumber = {CustomerNumber}, Endpoint = {Endpoint}, ApiKey = ***, ApiPassword = *** }}";
}

/// <summary>A provider's visible fields; no keys (a changed address or customer number then needs new keys, see <see cref="ProviderKeysChange"/>).</summary>
public sealed record ProviderChange(Guid Id, string? Label, string? CustomerNumber, string? Endpoint, string? Kind = null);

/// <summary>A provider's fields together with new keys: the step that reaches the DNS of the domains (AUTH-15).</summary>
public sealed record ProviderKeysChange(Guid Id, string? Label, string? CustomerNumber, string? Endpoint, string? ApiKey, string? ApiPassword, string? Kind = null)
{
    public override string ToString() => $"ProviderKeysChange {{ Id = {Id}, Kind = {Kind}, Label = {Label}, CustomerNumber = {CustomerNumber}, Endpoint = {Endpoint}, ApiKey = ***, ApiPassword = *** }}";
}

public sealed record WriteTestBody(Guid ProviderId, Guid? DomainId, bool? Confirm);
public sealed record CallsQuery(Guid Id, int? Limit = null);

public sealed record DomainRequest(Guid? Id, string? Name, string? CertPlan, bool? CoverApex, string? Challenge, Guid? DnsProviderId, bool? Enabled, IReadOnlyList<string>? ExtraWildcards = null);

public sealed record RouteRequest(
    Guid? DomainId, string? Label, string? PathPrefix, string? Kind, int? Position, bool? Enabled, string? CertSource,
    string? UpstreamHost, int? UpstreamPort, bool? UpstreamTls, bool? UpstreamTlsSkipVerify, bool? PreserveHost,
    string? RedirectTarget, bool? RedirectPermanent, string? CustomText, int? AnswerStatus, string? AnswerBody, string? Note, bool? Protected = null, Guid? Id = null, string? AbroadPath = null, bool? World = null);

public sealed record RoutesQuery(Guid? Domain = null, int? Limit = null, string? Cursor = null);

public sealed record ApplyIn(string? Expect, bool? AcceptDrift, string? Reason);
public sealed record BackToIn(Guid Id, string? Expect, bool? AcceptDrift, string? Reason);

public sealed record DnsOpsIn(Guid Id, List<Caddy.Dns.RecordOp>? Ops, string? Expect, List<string>? Confirm);

public sealed record DdnsJobBody(Guid? Id, Guid? DomainId, string? Name, string? RecordType, int? IntervalSeconds, bool? KeepOnMyAddress, bool? Enabled, bool? Confirm);

public sealed record BlockIn(string? Address, string? Reason, int? Minutes, bool? Forever = null);
public sealed record TrustedIn(string? Address, string? Note);
public sealed record AddressIn(string? Address);
public sealed record SignInKeyIn(string? Host, string? Key);
public sealed record PeriodIn(string? Period);

public sealed record StatsIn(string? Period, string? Host, bool? HideOwn, bool? HideBlocked = null);

public sealed record GrantRequest(string? Name, string? Label, string? UpstreamHost, int? UpstreamPort, bool? UpstreamTls, string? Mode, Guid[]? DomainIds, string?[]? Patterns, bool? AnyName, int? MaxRoutes, int? NewNamesPerDay, int? ChangesPerDay = null, Guid? Id = null, string? Kind = null);
public sealed record EnabledIn(Guid Id, bool? Enabled);
public sealed record RotateIn(Guid Id, bool? Overlap);
public sealed record TicketIn(string? Host, string? Return, string? Nonce);

public sealed record DomainPageIn(Guid Id, int? Limit = null, string? Cursor = null);
