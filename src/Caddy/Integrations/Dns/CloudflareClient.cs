using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Dns;

/// <summary>
/// Cloudflare, API v4 with a scoped API token (Authorization: Bearer): the zone by name (<c>GET /zones?name=</c>, permission Zone Read), the records of the zone (<c>/zones/{id}/dns_records</c>, permission DNS Edit). Record names are
/// full names there; the app's are relative. A change of a record is a PATCH of the fields the app owns, so what the app does not show (proxied, comment, tags) stays. https://developers.cloudflare.com/api/resources/dns/subresources/records/
/// </summary>
public sealed class CloudflareClient(Func<bool, HttpClient>? http = null) : TokenClient(http)
{
    public const string Endpoint = "https://api.cloudflare.com/client/v4";
    private const int PerPage = 1000, MaxPages = 50;

    protected override string Kind => DnsKinds.Cloudflare;
    protected override string DefaultEndpoint => Endpoint;
    internal override void Authorize(HttpRequestMessage request, DnsAccount account) => request.Headers.Authorization = Bearer("Bearer", account.ApiKey);

    /// <summary>Cloudflare answers success: false in the body as well; the code is by the status, never by its words.</summary>
    private static Error? Failed(Answer a) => a.Error ?? (a.Body?["success"]?.GetValue<bool>() == false ? DnsErrors.Fail("dns.provider_error") : null);

    private static async Task<Result<string>> ZoneId(Session s, string domain, CancellationToken ct)
    {
        if (s.Zones.TryGetValue(domain, out var held)) return held;
        var a = await s.Call(HttpMethod.Get, "/zones?per_page=5&name=" + Seg(domain.ToLowerInvariant()), null, ct);
        if (Failed(a) is { } error) return error;
        var zone = (a.Body?["result"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(z => string.Equals(z["name"]?.GetValue<string>(), domain, StringComparison.OrdinalIgnoreCase));
        if (zone?["id"]?.GetValue<string>() is not { Length: > 0 } id) return DnsErrors.Fail("dns.zone_not_found");
        s.Zones[domain] = id;
        return id;
    }

    internal override async Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct)
    {
        var id = await ZoneId(s, domain, ct);
        if (!id.Ok) return id.Error!;
        return new ZoneInfo(domain, null, null);
    }

    internal override async Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct)
    {
        var zone = await ZoneId(s, domain, ct);
        if (!zone.Ok) return zone.Error!;
        var records = new List<DnsRecord>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var a = await s.Call(HttpMethod.Get, $"/zones/{Seg(zone.Value)}/dns_records?per_page={PerPage}&page={page}", null, ct);
            if (Failed(a) is { } error) return error;
            foreach (var o in (a.Body?["result"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var type = (o["type"]?.ToString() ?? "").ToUpperInvariant();
                var priority = int.TryParse(o["priority"]?.ToString(), out var p) && p > 0 ? p : (int?)null;
                var content = o["content"]?.ToString() ?? "";
                records.Add(new DnsRecord(o["id"]?.ToString(), DnsWire.Relative(o["name"]?.ToString() ?? "", domain), type, priority, type == "TXT" ? DnsWire.TxtRead(content) : content));
            }
            if (page >= (a.Body?["result_info"]?["total_pages"]?.GetValue<int>() ?? 1)) break;
        }
        return records.ToArray();
    }

    internal override async Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var zone = await ZoneId(s, domain, ct);
        if (!zone.Ok) return zone.Error!;
        var root = $"/zones/{Seg(zone.Value)}/dns_records";
        foreach (var op in ops)
        {
            var r = op.Kind == RecordOpKind.Delete ? op.Before! : op.After!;
            var body = new JsonObject { ["type"] = r.Type, ["name"] = DnsWire.Full(r.Name, domain), ["content"] = r.Destination };
            if (r.Priority is { } p) body["priority"] = p;
            Answer a;
            if (op.Kind == RecordOpKind.Create) { body["ttl"] = 1; a = await s.Call(HttpMethod.Post, root, body, ct); }      // ttl 1 is "automatic"
            else if (op.Before?.Id is not { Length: > 0 } id) return DnsErrors.Fail("dns.provider_error");
            else a = await s.Call(op.Kind == RecordOpKind.Update ? HttpMethod.Patch : HttpMethod.Delete, root + "/" + Seg(id), op.Kind == RecordOpKind.Update ? body : null, ct);
            if (Failed(a) is { } error) return error;
        }
        return await List(s, domain, ct);
    }
}
