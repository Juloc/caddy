using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Dns;

/// <summary>
/// Hetzner, the DNS part of the Cloud API (https://api.hetzner.cloud/v1, Authorization: Bearer; the old dns.hetzner.com API is shut down): the zone by name (<c>GET /zones/{name}</c>) and its rrsets
/// (<c>/zones/{name}/rrsets</c>, names relative and "@" for the apex, a TXT value in quotes). Hetzner keeps the records of one name and type as one rrset: a change of one record reads the live rrsets, changes the one value in its
/// set and writes that whole set (<c>actions/set_records</c>, or a create, or a delete when the last value goes); the other values, with their comments, go back as they came. Hetzner has no call for several sets at once, so a change
/// set is one call per set, in order; one that fails stops the rest. https://docs.hetzner.cloud/reference/cloud
/// </summary>
public sealed class HetznerClient(Func<bool, HttpClient>? http = null) : TokenClient(http)
{
    public const string Endpoint = "https://api.hetzner.cloud/v1";
    private const int PerPage = 50, MaxPages = 200;

    protected override string Kind => DnsKinds.Hetzner;
    protected override string DefaultEndpoint => Endpoint;
    internal override void Authorize(HttpRequestMessage request, DnsAccount account) => request.Headers.Authorization = Bearer("Bearer", account.ApiKey);

    private static string ZonePath(string domain) => "/zones/" + Seg(domain.ToLowerInvariant());

    internal override async Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct)
    {
        var a = await s.Call(HttpMethod.Get, ZonePath(domain), null, ct);
        if (a.Status == 404) return DnsErrors.Fail("dns.zone_not_found");
        if (a.Error is { } error) return error;
        return new ZoneInfo(domain, int.TryParse(a.Body?["zone"]?["ttl"]?.ToString(), out var ttl) ? ttl : null, null);
    }

    private static async Task<Result<List<RrGroup>>> Groups(Session s, string domain, CancellationToken ct)
    {
        var groups = new List<RrGroup>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var a = await s.Call(HttpMethod.Get, $"{ZonePath(domain)}/rrsets?per_page={PerPage}&page={page}", null, ct);
            if (a.Status == 404) return DnsErrors.Fail("dns.zone_not_found");
            if (a.Error is { } error) return error;
            foreach (var o in (a.Body?["rrsets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var type = (o["type"]?.ToString() ?? "").ToUpperInvariant();
                var values = (o["records"] as JsonArray ?? []).OfType<JsonObject>().Select(r =>
                {
                    var wire = r["value"]?.ToString() ?? ""; var (p, d) = DnsWire.Read(type, wire);
                    return new RrValue(p, d, wire, r["comment"]?.ToString() is { Length: > 0 } c ? c : null);
                }).ToList();
                groups.Add(new RrGroup(DnsWire.Relative(o["name"]?.ToString() ?? "", domain), type, int.TryParse(o["ttl"]?.ToString(), out var ttl) ? ttl : null, values));
            }
            if (a.Body?["meta"]?["pagination"]?["next_page"] is null) break;
        }
        return groups;
    }

    internal override async Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct)
    {
        var groups = await Groups(s, domain, ct);
        return groups.Ok ? Rrsets.Flatten(groups.Value) : groups.Error!;
    }

    private static JsonArray Wire(RrChange c) => new([.. c.Values.Select(v =>
    {
        var o = new JsonObject { ["value"] = v.Wire(c.Type) };
        if (v.Comment is not null) o["comment"] = v.Comment;
        return (JsonNode?)o;
    })]);

    internal override async Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var live = await Groups(s, domain, ct);
        if (!live.Ok) return live.Error!;
        var changes = Rrsets.Apply(live.Value, ops);
        if (!changes.Ok) return changes.Error!;
        foreach (var c in changes.Value)
        {
            var set = $"{ZonePath(domain)}/rrsets/{Seg(c.Name)}/{Seg(c.Type)}";
            Answer a;
            if (c.Live is null) a = await s.Call(HttpMethod.Post, ZonePath(domain) + "/rrsets", new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["records"] = Wire(c) }, ct);
            else if (c.Values.Count == 0) a = await s.Call(HttpMethod.Delete, set, null, ct);
            else a = await s.Call(HttpMethod.Post, set + "/actions/set_records", new JsonObject { ["records"] = Wire(c) }, ct);
            if (a.Error is { } error) return error;
        }
        return await List(s, domain, ct);
    }
}
