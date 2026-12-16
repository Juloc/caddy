using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Dns;

/// <summary>What the proxy's module asks: the full name of the challenge record, its type and its value.</summary>
public sealed record AcmeDnsCall(string? Name, string? Type, string? Value);

/// <summary>The checks of the door the proxy's module "caddyapp" calls to set and remove an ACME DNS-01 record (ARCHITECTURE.md, section 5): what a call may be, nothing else.</summary>
public static partial class AcmeDnsRules
{
    /// <summary>The internal door (<c>/api/acme</c>): the proxy answers 404 for it on every public host, the app serves it to the internal network only; the token is the second line.</summary>
    public const string Prefix = "/api/acme";
    /// <summary>The one address under it; the proxy's module takes it as its default (with the app's own host).</summary>
    public const string Path = Prefix + "/dns";
    /// <summary>The name the proxy's module puts every challenge record at, in front of the name it asks the certificate for.</summary>
    public const string ChallengeLabel = "_acme-challenge";
    /// <summary>The file in the secret folder that holds the token (the module's default).</summary>
    public const string TokenFile = "ACME_DNS_TOKEN";

    /// <summary>The value of a DNS-01 record is the base64url of a SHA-256 digest: 43 characters of the base64url alphabet, nothing else (RFC 8555, section 8.4).</summary>
    public static bool ValidValue(string? value) => value is { Length: 43 } && ValueRx().IsMatch(value);

    /// <summary>The name a certificate is asked for, from the full name of a challenge record ("_acme-challenge.app.example.com" gives "app.example.com"); null when the name is anything else.</summary>
    public static string? TargetOf(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 253) return null;
        var n = name.TrimEnd('.').ToLowerInvariant();
        const string start = ChallengeLabel + ".";
        if (!n.StartsWith(start, StringComparison.Ordinal) || n.Length == start.Length) return null;
        var target = n[start.Length..];
        return TargetRx().IsMatch(target) ? target : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ValueRx();
    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$")] private static partial Regex TargetRx();
}

/// <summary>
/// The token of the door: 32 bytes from the system's random source, made at every start of the app and written to the shared secret folder (the same way and mode as the other secrets the proxy reads).
/// The proxy's module reads the file at every call. It is never logged and never in the configuration; a request is compared by its hash in constant time.
/// </summary>
public sealed class AcmeDnsToken
{
    private readonly byte[] _hash;

    public AcmeDnsToken()
    {
        Value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        _hash = SHA256.HashData(Encoding.ASCII.GetBytes(Value));
    }

    /// <summary>The token. Only for the file and for a test; it is never put in an answer, a log or a document.</summary>
    internal string Value { get; }

    /// <summary>Whether an <c>Authorization</c> header carries this token (<c>Bearer &lt;token&gt;</c>). Constant time over the hashes, so neither the content nor the length of a guess shows in the time.</summary>
    public bool Matches(string? authorization)
    {
        const string scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || authorization.Length > 200) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(authorization[scheme.Length..].Trim())), _hash);
    }

    /// <summary>Writes the token file (temp file and rename, 0440) into the folder the proxy reads.</summary>
    public void Write(string directory)
    {
        Directory.CreateDirectory(directory);
        SecretFiles.Replace(directory, AcmeDnsRules.TokenFile, Value);
        SecretFiles.SyncDirectory(directory);
    }
}

/// <summary>
/// Sets and removes the TXT record of an ACME DNS-01 challenge for the proxy, through the account of the domain and the same client as every other call to the provider (so each call lands in the provider's call log).
/// It accepts a TXT record named exactly <c>_acme-challenge.&lt;name&gt;</c> of a name the proxy gets a certificate for by DNS through a provider of the app, with a value of the ACME shape; a removal takes only such a record (so it still works after a restart of the app).
/// The account is the one of the name's own provider and never another: a zone above the name that belongs to another provider, or is off or not proven by DNS, is refused.
/// At most <see cref="PerHour"/> calls an hour. It reads and changes nothing else.
/// </summary>
public sealed class AcmeDnsService(ISnapshotSource snapshots, AcmeDnsService.AccountOf accounts, IDnsClient client, TimeProvider clock, TimeSpan? pollEvery = null)
{
    /// <summary>How the account and domain of a zone are found (<see cref="DnsService.AccountAsync"/>; a fake in the tests).</summary>
    public delegate Task<Result<(DnsAccount Account, DomainData Domain)>> AccountOf(Guid domainId, CancellationToken ct);

    /// <summary>Two orders a day for a few names make a dozen calls; this leaves room for a renewal of everything and stops a stolen token from being a hammer.</summary>
    public const int PerHour = 120;
    /// <summary>A provider may show a new record a moment after it took it: the read-back looks up to this many times, this far apart (about 8 seconds).</summary>
    private const int Looks = 5;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private readonly TimeSpan _pollEvery = pollEvery ?? TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private readonly Queue<DateTimeOffset> _calls = new();

    public Task<Result> SetAsync(AcmeDnsCall call, CancellationToken ct) => RunAsync(call, set: true, ct);
    public Task<Result> RemoveAsync(AcmeDnsCall call, CancellationToken ct) => RunAsync(call, set: false, ct);

    private async Task<Result> RunAsync(AcmeDnsCall call, bool set, CancellationToken ct)
    {
        if (Cap() is { } limited) return limited;   // every call counts, a refused one too
        if (!string.Equals(call.Type, "TXT", StringComparison.OrdinalIgnoreCase) || !AcmeDnsRules.ValidValue(call.Value) || AcmeDnsRules.TargetOf(call.Name) is not { } target)
            return Error.Invalid("acme.invalid", "Only the TXT record of an ACME challenge may be set here.");
        var value = call.Value!;
        var snapshot = await snapshots.ReadAsync(ct);
        if (ConfigBuilder.AppDnsNames(snapshot).FirstOrDefault(x => x.Name == target).Domain is not { } owner) return Error.Forbidden("acme.not_managed", "The proxy gets no certificate for this name through the DNS challenge.");
        // a name below another domain of this app is a record of the zone above it (as the DNS pages see it); that zone has to be the same provider's, on and proven by DNS: this door never writes into another account
        var zoneRow = snapshot.Domains.Where(d => owner.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase) || owner.Name.EndsWith("." + d.Name, StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Name.Length).First();
        if (zoneRow.Id != owner.Id && (!zoneRow.Enabled || zoneRow.Challenge != "dns" || zoneRow.DnsProviderId != owner.DnsProviderId)) return Error.Forbidden("acme.not_managed", "The proxy gets no certificate for this name through the DNS challenge.");
        var got = await accounts(zoneRow.Id, ct);
        if (!got.Ok) return got.Error!;
        var (account, zone) = got.Value;
        if (account.ProviderId != owner.DnsProviderId) return Error.Forbidden("acme.not_managed", "The proxy gets no certificate for this name through the DNS challenge.");
        if (!target.Equals(zone.Name, StringComparison.OrdinalIgnoreCase) && !target.EndsWith("." + zone.Name, StringComparison.OrdinalIgnoreCase)) return Error.Forbidden("acme.not_managed", "The proxy gets no certificate for this name through the DNS challenge.");
        var full = AcmeDnsRules.ChallengeLabel + "." + target;
        var name = target.Equals(zone.Name, StringComparison.OrdinalIgnoreCase) ? AcmeDnsRules.ChallengeLabel : full[..^(zone.Name.Length + 1)];

        var before = ProviderCallLog.Purpose.Value;
        ProviderCallLog.Purpose.Value = "acme";
        try
        {
            var done = await client.ExclusiveAsync<bool>(account, async c =>
            {
                var live = await c.RecordsAsync(account, zone.Name, ct);
                if (!live.Ok) return live.Error!;
                var matching = live.Value.Where(r => Same(r, name, value)).ToList();
                if (set)
                {
                    if (matching.Count > 0) return true;   // a repeat of the call
                    var written = await c.UpdateAsync(account, zone.Name, [new RecordOp(RecordOpKind.Create, null, new DnsRecord(null, name, "TXT", null, value))], ct);
                    if (!written.Ok) return written.Error!;
                    return await Settled(c, account, zone.Name, written.Value, name, value, present: true, ct);
                }
                if (matching.Count == 0) return true;      // already gone
                var removed = await c.UpdateAsync(account, zone.Name, [.. matching.Select(r => new RecordOp(RecordOpKind.Delete, r, null))], ct);
                if (!removed.Ok) return removed.Error!;
                return await Settled(c, account, zone.Name, removed.Value, name, value, present: false, ct);
            }, ct);
            if (!done.Ok) return done.Error!;
            return Result.Success;
        }
        finally { ProviderCallLog.Purpose.Value = before; }
    }

    /// <summary>
    /// Whether the provider shows the change: the answer of the write is looked at first, then the zone is read again a few times (a provider may take a moment to show a new record or to drop a deleted one).
    /// </summary>
    private async Task<Result<bool>> Settled(IDnsClient c, DnsAccount account, string zone, DnsRecord[] seen, string name, string value, bool present, CancellationToken ct)
    {
        for (var look = 1; ; look++)
        {
            if (seen.Any(r => Same(r, name, value)) == present) return true;
            if (look >= Looks) return new Error(ErrorKind.Failed, "dns.provider_error", present ? "The provider did not keep the record." : "The provider kept the record.");
            await Task.Delay(_pollEvery, ct);
            var again = await c.RecordsAsync(account, zone, ct);
            if (!again.Ok) return again.Error!;
            seen = again.Value;
        }
    }

    /// <summary>A TXT record of this name and value (the provider may hand the value back in quotes).</summary>
    private static bool Same(DnsRecord r, string name, string value) =>
        r.Type.Equals("TXT", StringComparison.OrdinalIgnoreCase) && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && r.Destination.Trim().Trim('"') == value;

    private Error? Cap()
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            while (_calls.Count > 0 && now - _calls.Peek() >= Window) _calls.Dequeue();
            if (_calls.Count >= PerHour) return Error.TooMany((int)Math.Ceiling((_calls.Peek() + Window - now).TotalSeconds));
            _calls.Enqueue(now);
            return null;
        }
    }
}
