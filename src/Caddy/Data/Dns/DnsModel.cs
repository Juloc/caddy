using System.Text.Json.Serialization;
using Base.Core;

namespace Caddy.Dns;

/// <summary>One record as the provider keeps it. <see cref="Name"/> is "@" for the domain itself, else the part before the domain ("app", "*", "_dmarc").</summary>
public sealed record DnsRecord(string? Id, string Name, string Type, int? Priority, string Destination);

/// <summary>The kinds of DNS provider account. netcup has a customer number, an API key and an API password; every other kind has one API token, which is kept in the key's place (the password stays empty).</summary>
public static class DnsKinds
{
    public const string Netcup = "netcup", Cloudflare = "cloudflare", Desec = "desec", Hetzner = "hetzner", Ionos = "ionos";
    public static readonly string[] All = [Netcup, Cloudflare, Desec, Hetzner, Ionos];
    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);
    /// <summary>True for the kinds that have one API token and no customer number or password.</summary>
    public static bool IsToken(string kind) => kind != Netcup;
    /// <summary>What a form or a request that names no kind means: netcup, as it was before the other kinds.</summary>
    public static string Normalize(string? kind) => string.IsNullOrEmpty(kind) ? Netcup : kind.ToLowerInvariant();
}

/// <summary>What the client needs to speak to one provider account (the secret is decrypted for one operation and not kept). For a token kind the token is <see cref="ApiKey"/>.</summary>
public sealed record DnsAccount(Guid ProviderId, string CustomerNumber, string Endpoint, string ApiKey, string ApiPassword, bool AllowPlainHttp, string Kind = DnsKinds.Netcup)
{
    /// <summary>A record prints all its fields; this one holds a key and a password (or a token), so it prints none of them (a log line or an exception text must never carry them).</summary>
    public override string ToString() => $"DnsAccount {{ ProviderId = {ProviderId}, Kind = {Kind}, CustomerNumber = {CustomerNumber}, Endpoint = {Endpoint}, ApiKey = ***, ApiPassword = *** }}";
}

public sealed record ZoneInfo(string Name, int? Ttl, string? Serial);

[JsonConverter(typeof(Caddy.Proxy.CamelEnumConverter<RecordOpKind>))]
public enum RecordOpKind { Create, Update, Delete }

/// <summary>One step of a change set: a record is created (After), changed (Before to After, same Id) or deleted (Before).</summary>
public sealed record RecordOp(RecordOpKind Kind, DnsRecord? Before, DnsRecord? After);

/// <summary>A change in plain words for the preview: a stable code, the full name, the type and the values before and after.</summary>
public sealed record DnsChange(string Code, string Name, string Type, string? Before, string? After);

/// <summary>The one door to a DNS provider's API (section 9). Every method is one operation: login, the call, logout; one at a time per provider.</summary>
public interface IDnsClient
{
    Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct);
    Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct);
    /// <summary>Sends the operations (one call) and returns the records as the provider holds them afterwards.</summary>
    Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct);
    /// <summary>
    /// Runs a whole operation (read, compare, write, read back) under the account's lock with one login. The client given to <paramref name="work"/> uses that one session;
    /// a second operation on the same account waits until this one is over, so two applies with the same digest cannot both send.
    /// </summary>
    Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct);
}
