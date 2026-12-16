using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Dns;

/// <summary>What one call to a token API answered: the status, the parsed body (null when there is none), the Link header (deSEC pages by it) and, for any other status than 2xx, the error to give on.</summary>
internal sealed record Answer(int Status, JsonNode? Body, string? Link, Error? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// The base of the clients of the providers that have one API token (Cloudflare, deSEC, Hetzner, IONOS), as <see cref="NetcupClient"/> is for netcup: https only (plain http only when the account says the setup is development), no redirects,
/// a 10 s timeout for a whole call, answers up to 4 MiB, one operation at a time per account (there is no session to hold, so the lock is all), and the provider's text is never passed on: an error is a code with a fixed sentence,
/// and the token is in no text, log line or exception. The shape of every call is that of the provider's published API (the address of each is named in its client); what the real provider does beyond that is not confirmed.
/// </summary>
public abstract class TokenClient(Func<bool, HttpClient>? http = null) : IDnsClient
{
    private const int MaxAnswer = 4 << 20;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

    /// <summary>The whole of one call, the answer's body included. A stalled body would hold the account's lock for ever. Settable for the tests.</summary>
    internal static TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    protected abstract string Kind { get; }
    protected abstract string DefaultEndpoint { get; }
    internal abstract void Authorize(HttpRequestMessage request, DnsAccount account);
    internal abstract Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct);
    internal abstract Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct);
    internal abstract Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct);

    /// <summary>One lock per account: the kind, the address and the token (as a hash, so the token is not a key of anything), not the row of this app: two rows that name the same account share it.</summary>
    private string LockKey(DnsAccount a, string endpoint) => Kind + "|" + endpoint.ToLowerInvariant() + "|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(a.ApiKey)))[..16];

    /// <summary>The open operation: the client, the account and the base address, and the ids of the zones found so far (one lookup per domain).</summary>
    internal sealed class Session(TokenClient owner, HttpClient http, DnsAccount account, string baseUrl)
    {
        public DnsAccount Account => account;
        public Dictionary<string, string> Zones { get; } = new(StringComparer.OrdinalIgnoreCase);

        public async Task<Answer> Call(HttpMethod method, string path, JsonNode? body, CancellationToken outer)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(outer);
            limit.CancelAfter(CallTimeout);
            var ct = limit.Token;
            try
            {
                using var request = new HttpRequestMessage(method, baseUrl + path);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                owner.Authorize(request, account);
                if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var res = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                var status = (int)res.StatusCode;
                if (status == 429) return new(status, null, null, DnsErrors.Fail("dns.rate_limited"));
                if (status is >= 300 and < 400) return new(status, null, null, DnsErrors.Fail("dns.provider_error"));   // a redirect is never followed
                var link = res.Headers.TryGetValues("Link", out var links) ? string.Join(',', links) : null;
                await using var stream = await res.Content.ReadAsStreamAsync(ct);
                var buffer = new MemoryStream(); var chunk = new byte[8192]; int n;
                while ((n = await stream.ReadAsync(chunk, ct)) > 0) { buffer.Write(chunk, 0, n); if (buffer.Length > MaxAnswer) return new(status, null, null, DnsErrors.Fail("dns.provider_error")); }
                JsonNode? parsed = null;
                if (buffer.Length > 0) { try { parsed = JsonNode.Parse(buffer.ToArray()); } catch (JsonException) when (status is < 200 or >= 300) { } }
                if (status is >= 200 and < 300) return new(status, parsed, link, null);
                return new(status, parsed, link, DnsErrors.Fail(status is 401 or 403 ? "dns.login_failed" : "dns.provider_error"));
            }
            catch (FormatException) { return new(0, null, null, DnsErrors.Fail("dns.login_failed")); }   // a token that cannot be a header value
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { return new(0, null, null, DnsErrors.Fail("dns.unreachable")); }
        }
    }

    private async Task<Result<T>> With<T>(DnsAccount account, Func<Session, Task<Result<T>>> work, CancellationToken ct)
    {
        var endpoint = (account.Endpoint.Length > 0 ? account.Endpoint : DefaultEndpoint).TrimEnd('/');
        if (!endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !(account.AllowPlainHttp && endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return DnsErrors.Fail("dns.endpoint_insecure");
        var gate = Locks.GetOrAdd(LockKey(account, endpoint), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            using var client = http?.Invoke(account.AllowPlainHttp) ?? Outbound.Client(account.AllowPlainHttp, TimeSpan.FromSeconds(10), MaxAnswer);
            return await work(new Session(this, client, account, endpoint));
        }
        finally { gate.Release(); }
    }

    /// <summary>The calls of one open operation: no lock of their own, the caller holds it for the whole operation.</summary>
    private sealed class Bound(TokenClient owner, Session s) : IDnsClient
    {
        public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) => owner.Zone(s, domain, ct);
        public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) => owner.List(s, domain, ct);
        public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) => owner.Send(s, domain, ops, ct);
        public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) => work(this);
    }

    public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) => With(account, s => work(new Bound(this, s)), ct);
    public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) => With(account, s => Zone(s, domain, ct), ct);
    public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) => With(account, s => List(s, domain, ct), ct);
    public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) => With(account, s => Send(s, domain, ops, ct), ct);

    internal static string Seg(string s) => Uri.EscapeDataString(s);
    internal static AuthenticationHeaderValue Bearer(string scheme, string token) => new(scheme, token);
}
