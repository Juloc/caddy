using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Core;

namespace Caddy.Dns;

/// <summary>
/// deSEC, the REST API (https://desec.io/api/v1, Authorization: Token ...): the domain (<c>GET /domains/{name}/</c>) and its rrsets (<c>/domains/{name}/rrsets/</c>). deSEC keeps the records of one name and type as one rrset, so a change
/// of one record reads the live rrsets, changes the one value in its set and sends the sets that changed in ONE bulk PATCH (all or none, one signing); the other values of a set go back as they came. A set that loses its last value is
/// sent with no records, which deletes it. The apex is "" in a body and "@" in an address. A zone with many sets is read in pages by the cursor of the Link header (only the cursor is taken from it, never an address).
/// https://desec.readthedocs.io/en/latest/dns/rrsets.html
/// </summary>
public sealed partial class DesecClient(Func<bool, HttpClient>? http = null) : TokenClient(http)
{
    public const string Endpoint = "https://desec.io/api/v1";
    private const int NewTtl = 3600, MaxPages = 100;

    [GeneratedRegex("<[^>]*[?&]cursor=([^&>]*)[^>]*>\\s*;\\s*rel=\"next\"")] private static partial Regex NextRx();

    protected override string Kind => DnsKinds.Desec;
    protected override string DefaultEndpoint => Endpoint;
    internal override void Authorize(HttpRequestMessage request, DnsAccount account) => request.Headers.Authorization = Bearer("Token", account.ApiKey);

    internal override async Task<Result<ZoneInfo>> Zone(Session s, string domain, CancellationToken ct)
    {
        var a = await s.Call(HttpMethod.Get, $"/domains/{Seg(domain.ToLowerInvariant())}/", null, ct);
        if (a.Status == 404) return DnsErrors.Fail("dns.zone_not_found");
        if (a.Error is { } error) return error;
        return new ZoneInfo(domain, null, null);
    }

    private static async Task<Result<List<RrGroup>>> Groups(Session s, string domain, CancellationToken ct)
    {
        var groups = new List<RrGroup>(); var cursor = "";
        for (var page = 0; page < MaxPages; page++)
        {
            var a = await s.Call(HttpMethod.Get, $"/domains/{Seg(domain.ToLowerInvariant())}/rrsets/?cursor={cursor}", null, ct);
            if (a.Status == 404) return DnsErrors.Fail("dns.zone_not_found");
            if (a.Error is { } error) return error;
            foreach (var o in (a.Body as JsonArray ?? []).OfType<JsonObject>())
            {
                var type = (o["type"]?.ToString() ?? "").ToUpperInvariant();
                var values = (o["records"] as JsonArray ?? []).Select(r => r?.ToString() ?? "").Select(wire => { var (p, d) = DnsWire.Read(type, wire); return new RrValue(p, d, wire); }).ToList();
                groups.Add(new RrGroup(DnsWire.Relative(o["subname"]?.ToString() ?? "", domain), type, int.TryParse(o["ttl"]?.ToString(), out var ttl) ? ttl : null, values));
            }
            var next = a.Link is null ? null : NextRx().Match(a.Link);
            if (next is not { Success: true }) break;
            cursor = next.Groups[1].Value;                                  // already escaped as the provider wrote it
        }
        return groups;
    }

    internal override async Task<Result<DnsRecord[]>> List(Session s, string domain, CancellationToken ct)
    {
        var groups = await Groups(s, domain, ct);
        return groups.Ok ? Rrsets.Flatten(groups.Value) : groups.Error!;
    }

    internal override async Task<Result<DnsRecord[]>> Send(Session s, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var live = await Groups(s, domain, ct);
        if (!live.Ok) return live.Error!;
        var changes = Rrsets.Apply(live.Value, ops);
        if (!changes.Ok) return changes.Error!;
        if (changes.Value.Count > 0)
        {
            var sets = new JsonArray();
            foreach (var c in changes.Value)
            {
                var set = new JsonObject { ["subname"] = c.Name == "@" ? "" : c.Name, ["type"] = c.Type, ["records"] = new JsonArray([.. c.Values.Select(v => (JsonNode?)JsonValue.Create(v.Wire(c.Type)))]) };
                if (c.Live is null) set["ttl"] = NewTtl;                    // a set made by a PATCH needs every field
                sets.Add(set);
            }
            var a = await s.Call(HttpMethod.Patch, $"/domains/{Seg(domain.ToLowerInvariant())}/rrsets/", sets, ct);
            if (a.Error is { } error) return error;
        }
        return await List(s, domain, ct);
    }
}
