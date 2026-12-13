using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Dns;

/// <summary>
/// The provider's API as the app uses it itself (section 9; the Caddy module can only add and delete challenge records). One operation is login, one call,
/// logout (also after an error), under a lock of its own per provider, so two operations never run at once. https only (plain http only when the account says
/// the setup is development), no redirects (they would carry the credentials on), a 10 s timeout, answers up to 1 MiB, the provider's text is never passed on.
/// The shape of the calls is that of the old app's adapter and of the module (read in their code); what the real provider does beyond that is not confirmed.
/// </summary>
public sealed class NetcupClient : IDnsClient
{
    public const string DefaultEndpoint = "https://ccp.netcup.net/run/webservice/servers/endpoint.php?JSON";
    private const int MaxAnswer = 1 << 20;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

    /// <summary>One lock per account (the provider's address and the customer number), not per row of this app: two rows that name the same account share it.</summary>
    private static string LockKey(DnsAccount a) => (a.Endpoint.Length > 0 ? a.Endpoint : DefaultEndpoint).ToLowerInvariant() + "|" + a.CustomerNumber;

    private static Error Fail(string code) => new(ErrorKind.Failed, code, code switch
    {
        "dns.login_failed" => "The provider did not accept the login.", "dns.zone_not_found" => "The domain is not in this account.", "dns.rate_limited" => "The provider asks to slow down.",
        "dns.endpoint_insecure" => "The provider's address must be https.", "dns.unreachable" => "The provider cannot be reached.", _ => "The provider answered with an error.",
    });

    private sealed class Session(HttpClient http, DnsAccount account, string endpoint, string id) { public HttpClient Http = http; public DnsAccount Account = account; public string Endpoint = endpoint; public string Id = id; }

    private static JsonObject Param(DnsAccount a, string? session = null, string? domain = null)
    {
        var p = new JsonObject { ["customernumber"] = a.CustomerNumber, ["apikey"] = a.ApiKey };
        if (session is not null) p["apisessionid"] = session;
        if (domain is not null) p["domainname"] = domain;
        return p;
    }

    /// <summary>The whole of one call, the answer's body included (the client's own timeout ends with the headers). A stalled body would hold the account's lock for ever. Settable for the tests.</summary>
    internal static TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private static async Task<(JsonObject? Data, Error? Error)> Call(HttpClient http, string endpoint, string action, JsonObject param, CancellationToken outer)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(outer);
        limit.CancelAfter(CallTimeout);
        var ct = limit.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(new JsonObject { ["action"] = action, ["param"] = param }.ToJsonString(), Encoding.UTF8, "application/json") };
            using var res = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);   // the answer is read below with its own limit, not buffered whole first
            if ((int)res.StatusCode == 429) return (null, Fail("dns.rate_limited"));
            if ((int)res.StatusCode is >= 300 and < 400) return (null, Fail("dns.provider_error"));   // a redirect is never followed
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            var buffer = new MemoryStream();
            var chunk = new byte[8192]; int n;
            while ((n = await stream.ReadAsync(chunk, ct)) > 0) { buffer.Write(chunk, 0, n); if (buffer.Length > MaxAnswer) return (null, Fail("dns.provider_error")); }
            var body = JsonNode.Parse(buffer.ToArray());
            if (body?["status"]?.GetValue<string>() == "success") return body["responsedata"] is JsonObject data ? (data, null) : (null, Fail("dns.provider_error"));   // a malformed success answer is an error here, not a throw later
            var message = (body?["shortmessage"]?.GetValue<string>() ?? "").ToLowerInvariant();
            return (null, Fail(message.Contains("login") || message.Contains("credential") ? "dns.login_failed" : message.Contains("not found") ? "dns.zone_not_found" : message.Contains("many") ? "dns.rate_limited" : "dns.provider_error"));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { return (null, Fail("dns.unreachable")); }
    }

    /// <summary>Login, the work, logout, under the provider's lock. The work gets the session and gives a result; the logout happens whatever it gave.</summary>
    private static async Task<Result<T>> With<T>(DnsAccount account, Func<Session, Task<Result<T>>> work, CancellationToken ct)
    {
        var endpoint = account.Endpoint.Length > 0 ? account.Endpoint : DefaultEndpoint;
        if (!endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !(account.AllowPlainHttp && endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return Fail("dns.endpoint_insecure");
        var gate = Locks.GetOrAdd(LockKey(account), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            using var http = Outbound.Client(account.AllowPlainHttp, TimeSpan.FromSeconds(10), MaxAnswer);
            var login = Param(account); login["apipassword"] = account.ApiPassword;
            var (data, error) = await Call(http, endpoint, "login", login, ct);
            if (error is not null) return error;
            var id = data?["apisessionid"]?.ToString();
            if (string.IsNullOrEmpty(id)) return Fail("dns.login_failed");
            try { return await work(new Session(http, account, endpoint, id)); }
            finally { await Call(http, endpoint, "logout", Param(account, id), CancellationToken.None); }
        }
        finally { gate.Release(); }
    }

    public async Task<Result> LoginAsync(DnsAccount account, CancellationToken ct)
    {
        var r = await With<bool>(account, _ => { Result<bool> ok = true; return Task.FromResult(ok); }, ct);
        return r.Ok ? Result.Success : r.Error!;
    }

    private static async Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct)
    {
        var (d, error) = await Call(s.Http, s.Endpoint, "infoDnsZone", Param(s.Account, s.Id, domain), ct);
        if (error is not null) return error;
        return new ZoneInfo(domain, int.TryParse(d?["ttl"]?.ToString(), out var ttl) ? ttl : null, d?["serial"]?.ToString());
    }

    private static DnsRecord[] Read(JsonObject? data) => [.. (data?["dnsrecords"] as JsonArray ?? []).OfType<JsonObject>().Select(o =>
        new DnsRecord(o["id"]?.ToString(), (o["hostname"]?.ToString() ?? "").ToLowerInvariant(), (o["type"]?.ToString() ?? "").ToUpperInvariant(),
            int.TryParse(o["priority"]?.ToString(), out var p) && p > 0 ? p : null, o["destination"]?.ToString() ?? ""))];

    private static async Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct)
    {
        var (data, error) = await Call(s.Http, s.Endpoint, "infoDnsRecords", Param(s.Account, s.Id, domain), ct);
        if (error is not null) return error;
        Result<DnsRecord[]> ok = Read(data);
        return ok;
    }

    private static async Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var set = new JsonArray();
        foreach (var o in ops)
        {
            var r = o.Kind == RecordOpKind.Delete ? o.Before! : o.After!;
            var node = new JsonObject { ["hostname"] = r.Name, ["type"] = r.Type, ["destination"] = r.Destination };
            if (r.Priority is { } p) node["priority"] = p.ToString();
            if (r.Id is not null) node["id"] = r.Id;
            if (o.Kind == RecordOpKind.Delete) node["deleterecord"] = true;
            set.Add(node);
        }
        var param = Param(s.Account, s.Id, domain); param["dnsrecordset"] = new JsonObject { ["dnsrecords"] = set };
        var (data, error) = await Call(s.Http, s.Endpoint, "updateDnsRecords", param, ct);
        if (error is not null) return error;
        Result<DnsRecord[]> ok = Read(data);
        return ok;
    }

    /// <summary>The calls of one open session: no lock and no login of their own, the caller holds both for the whole operation.</summary>
    private sealed class Bound(Session s) : IDnsClient
    {
        public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) => Zone(s, domain, ct);
        public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) => List(s, domain, ct);
        public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) => Send(s, domain, ops, ct);
        public Task<Result> LoginAsync(DnsAccount account, CancellationToken ct) => Task.FromResult(Result.Success);
        public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) => work(this);
    }

    public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) => With(account, s => work(new Bound(s)), ct);
    public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) => With(account, s => Zone(s, domain, ct), ct);
    public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) => With(account, s => List(s, domain, ct), ct);
    public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) => With(account, s => Send(s, domain, ops, ct), ct);
}
