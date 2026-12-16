using Base.Core;

namespace Caddy.Dns;

/// <summary>One value of an rrset. <see cref="Raw"/> is the text as the provider holds it (kept, so a value nobody touched is written back byte for byte); a value made here has none.</summary>
internal sealed record RrValue(int? Priority, string Destination, string? Raw, string? Comment = null)
{
    public string Wire(string type) => Raw ?? DnsWire.Write(type, Priority, Destination);
}

/// <summary>All the records of one name and type, which deSEC and Hetzner can only read and write as a whole. <see cref="Ttl"/> is null when the provider answered none.</summary>
internal sealed record RrGroup(string Name, string Type, int? Ttl, IReadOnlyList<RrValue> Values);

/// <summary>What one rrset must become: <see cref="Live"/> is what it is now (null: it does not exist yet), <see cref="Values"/> what it will hold (empty: it goes).</summary>
internal sealed record RrChange(string Name, string Type, RrGroup? Live, IReadOnlyList<RrValue> Values);

/// <summary>
/// The record model of the app over the rrset model of the providers. An operation on one record is an operation on its rrset: the live rrset is read, the one value is added, changed or taken out, and the whole set
/// is what is written, so every other value of the rrset stays as it was (and a change of a name in another set never touches this one). Pure and tested.
/// </summary>
internal static class Rrsets
{
    /// <summary>The id of a record of a rrset API (there is none of its own): name, type and the provider's text of the value; the same until somebody changes the value.</summary>
    public static string IdOf(string name, string type, string wire) => $"{name}/{type}/{wire}";

    public static DnsRecord[] Flatten(IEnumerable<RrGroup> groups) =>
        [.. groups.SelectMany(g => g.Values.Select(v => new DnsRecord(IdOf(g.Name, g.Type, v.Wire(g.Type)), g.Name, g.Type, v.Priority, v.Destination)))];

    private static bool Same(string type, int? priority, string a, int? bPriority, string b) =>
        priority == bPriority && string.Equals(a, b, type == "TXT" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static int Find(List<RrValue> values, string type, DnsRecord r) => values.FindIndex(v => Same(type, v.Priority, v.Destination, r.Priority, r.Destination));

    /// <summary>The sets that change, in the order of the first operation that touches them. An update whose old value is no longer in the live set is a record that changed elsewhere.</summary>
    public static Result<List<RrChange>> Apply(IReadOnlyList<RrGroup> live, IReadOnlyList<RecordOp> ops)
    {
        var order = new List<(string Name, string Type)>(); var work = new Dictionary<(string, string), List<RrValue>>();
        foreach (var op in ops)
        {
            var r = op.Kind == RecordOpKind.Delete ? op.Before : op.After;
            if (r is null) return DnsErrors.Fail("dns.provider_error");
            var key = (r.Name.ToLowerInvariant(), r.Type.ToUpperInvariant());
            if (!work.TryGetValue(key, out var values))
            {
                values = [.. live.FirstOrDefault(g => g.Name == key.Item1 && g.Type == key.Item2)?.Values ?? []];
                work[key] = values; order.Add(key);
            }
            switch (op.Kind)
            {
                case RecordOpKind.Create:
                    if (Find(values, key.Item2, r) < 0) values.Add(new RrValue(r.Priority, r.Destination, null));
                    break;
                case RecordOpKind.Update:
                    var at = op.Before is { } b ? Find(values, key.Item2, b) : -1;
                    if (at < 0) return Error.Conflict("dns.changed_elsewhere", "This record changed at the provider.");
                    values[at] = new RrValue(r.Priority, r.Destination, null, values[at].Comment);
                    break;
                default:
                    var gone = Find(values, key.Item2, r);
                    if (gone >= 0) values.RemoveAt(gone);
                    break;
            }
        }
        var changes = new List<RrChange>();
        foreach (var key in order)
        {
            var was = live.FirstOrDefault(g => g.Name == key.Name && g.Type == key.Type);
            var now = work[key];
            var same = was is not null && was.Values.Count == now.Count && was.Values.Zip(now).All(p => p.First.Wire(key.Type) == p.Second.Wire(key.Type));
            if (!same && !(was is null && now.Count == 0)) changes.Add(new RrChange(key.Name, key.Type, was, now));
        }
        return changes;
    }
}
