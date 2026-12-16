using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Dns;

/// <summary>
/// IONOS, the hosting DNS API (api.hosting.ionos.com/dns/v1) with the API key in the X-API-Key header (the key is "prefix.secret"): the zones (<c>GET /zones</c>), a zone with its records (<c>GET /zones/{id}</c>), and the record calls
/// (<c>POST /zones/{id}/records</c> with an array, <c>PUT</c> and <c>DELETE /zones/{id}/records/{recordId}</c>). Record names are full names there. A PUT replaces the record, so it carries the ttl and priority the record has now.
/// https://developer.hosting.ionos.com/docs/dns (the page is a script; the calls are as the published clients of this API make them)
/// </summary>
public sealed class IonosClient(Func<bool, HttpClient>? http = null) : TokenClient(http)
{
    public const string Endpoint = "https://api.hosting.ionos.com/dns/v1";
    private const int NewTtl = 300;

    protected override string Kind => DnsKinds.Ionos;
    protected override string DefaultEndpoint => Endpoint;
    internal override void Authorize(HttpRequestMessage request, DnsAccount account) => request.Headers.Add("X-API-Key", account.ApiKey);

    private static async Task<Result<string>> ZoneId(Session s, string domain, CancellationToken ct)
    {
        if (s.Zones.TryGetValue(domain, out var held)) return held;
        var a = await s.Call(HttpMethod.Get, "/zones", null, ct);
        if (a.Error is { } error) return error;
        var zone = (a.Body as JsonArray)?.OfType<JsonObject>().FirstOrDefault(z => string.Equals(z["name"]?.ToString()?.TrimEnd('.'), domain, StringComparison.OrdinalIgnoreCase));
        if (zone?["id"]?.ToString() is not { Length: > 0 } id) return DnsErrors.Fail("dns.zone_not_found");
        s.Zones[domain] = id;
        return id;
    }

    internal override async Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct)
    {
        var id = await ZoneId(s, domain, ct);
        if (!id.Ok) return id.Error!;
        return new ZoneInfo(domain, null, null);
    }

    private static async Task<Result<JsonObject[]>> Raw(Session s, string zone, CancellationToken ct)
    {
        var a = await s.Call(HttpMethod.Get, "/zones/" + Seg(zone), null, ct);
        if (a.Error is { } error) return error;
        return (a.Body?["records"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
    }

    private static DnsRecord Read(JsonObject o, string domain)
    {
        var type = (o["type"]?.ToString() ?? "").ToUpperInvariant();
        var content = o["content"]?.ToString() ?? "";
        return new DnsRecord(o["id"]?.ToString(), DnsWire.Relative(o["name"]?.ToString() ?? "", domain), type, int.TryParse(o["prio"]?.ToString(), out var p) && p > 0 ? p : null, type == "TXT" ? DnsWire.TxtRead(content) : content);
    }

    internal override async Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct)
    {
        var zone = await ZoneId(s, domain, ct);
        if (!zone.Ok) return zone.Error!;
        var raw = await Raw(s, zone.Value, ct);
        if (!raw.Ok) return raw.Error!;
        return raw.Value.Select(o => Read(o, domain)).ToArray();
    }

    internal override async Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var zone = await ZoneId(s, domain, ct);
        if (!zone.Ok) return zone.Error!;
        var live = await Raw(s, zone.Value, ct);
        if (!live.Ok) return live.Error!;
        var root = "/zones/" + Seg(zone.Value) + "/records";
        foreach (var op in ops)
        {
            var r = op.Kind == RecordOpKind.Delete ? op.Before! : op.After!;
            var body = new JsonObject { ["name"] = DnsWire.Full(r.Name, domain), ["type"] = r.Type, ["content"] = r.Destination, ["ttl"] = NewTtl };
            if (r.Priority is { } p) body["prio"] = p;
            Answer a;
            if (op.Kind == RecordOpKind.Create) a = await s.Call(HttpMethod.Post, root, new JsonArray(body), ct);
            else
            {
                if (op.Before?.Id is not { Length: > 0 } id) return DnsErrors.Fail("dns.provider_error");
                if (op.Kind == RecordOpKind.Delete) a = await s.Call(HttpMethod.Delete, root + "/" + Seg(id), null, ct);
                else
                {
                    // the record as it is now gives the ttl: the PUT would otherwise reset it
                    if (live.Value.FirstOrDefault(o => o["id"]?.ToString() == id)?["ttl"] is { } ttl && int.TryParse(ttl.ToString(), out var t) && t > 0) body["ttl"] = t;
                    a = await s.Call(HttpMethod.Put, root + "/" + Seg(id), body, ct);
                }
            }
            if (a.Error is { } error) return error;
        }
        return await List(s, domain, ct);
    }
}
