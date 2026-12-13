using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Dns;

/// <summary>
/// The rules of record changes (ARCHITECTURE.md, section 9): which records 1.0 edits, what a valid record is, and what a change set may do to the zone as it is now.
/// Pure: no network, no database, so every rule is tested without a provider.
/// </summary>
public static partial class DnsRules
{
    public static readonly string[] Editable = ["A", "AAAA", "CNAME", "TXT"];
    public const string AcmePrefix = "_acme-challenge";
    public const int MaxTxt = 255;

    [GeneratedRegex(@"^(\*|[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?)\z")] private static partial Regex LabelRx();
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\.?\z")] private static partial Regex HostRx();

    public static bool IsEditable(string type) => Editable.Contains(type, StringComparer.Ordinal);

    /// <summary>The module's challenge records: never shown for editing, never touched by a person or a job.</summary>
    /// <summary>A domain row that lies inside another row's zone (os.example.com under example.com) is no zone of its own at the provider: its records are the parent's and are read and changed there.</summary>
    public static bool InParentZone(DomainData domain, IEnumerable<DomainData> all) => all.Any(d => d.Id != domain.Id && domain.Name.EndsWith("." + d.Name, StringComparison.OrdinalIgnoreCase));

    public static bool IsHidden(DnsRecord r) => r.Name.Equals(AcmePrefix, StringComparison.OrdinalIgnoreCase) || r.Name.StartsWith(AcmePrefix + ".", StringComparison.OrdinalIgnoreCase);

    public static string FullName(string domain, string name) => name == "@" ? domain : name + "." + domain;

    /// <summary>"@", "app", "*", "a.b", "_dmarc": a wildcard is a whole first label only.</summary>
    public static bool IsName(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 200) return false;
        if (s == "@") return true;
        var labels = s.Split('.');
        return labels.Select((l, i) => LabelRx().IsMatch(l) && (l != "*" || i == 0)).All(x => x);
    }

    // an address is accepted only when it is its own canonical text (no leading zeros, no odd spelling, no zone id): what is checked is what is written
    public static bool IsIPv4(string? s) => s is not null && s.Count(c => c == '.') == 3 && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == s;
    public static bool IsIPv6(string? s) => s is not null && s.Contains(':') && !s.Contains('%') && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv4MappedToIPv6 && ip.ScopeId == 0 && ip.ToString() == s;

    /// <summary>The checks of one record on its own. Codes are stable and have texts in the browser; <paramref name="prefix"/> names the field in an error.</summary>
    public static void CheckRecord(DnsRecord r, Validator v, string prefix = "")
    {
        if (!IsName(r.Name)) v.Fail(prefix + "name", Validator.NotValid);
        if (!IsEditable(r.Type)) { v.Fail(prefix + "type", "dns.type_readonly"); return; }
        if (r.Name.StartsWith(AcmePrefix, StringComparison.OrdinalIgnoreCase)) v.Fail(prefix + "name", "dns.reserved");
        switch (r.Type)
        {
            case "A": if (!IsIPv4(r.Destination)) v.Fail(prefix + "destination", "dns.not_ipv4"); break;
            case "AAAA": if (!IsIPv6(r.Destination)) v.Fail(prefix + "destination", "dns.not_ipv6"); break;
            case "CNAME":
                if (r.Name == "@") v.Fail(prefix + "name", "dns.cname_at_apex");
                if (!HostRx().IsMatch(r.Destination.ToLowerInvariant()) || r.Destination.Length > 253) v.Fail(prefix + "destination", Validator.NotValid);
                break;
            case "TXT":
                if (r.Destination.Length is 0 or > MaxTxt) v.Fail(prefix + "destination", r.Destination.Length == 0 ? Validator.Required : "dns.txt_too_long");
                else if (r.Destination.Any(char.IsControl)) v.Fail(prefix + "destination", Validator.NotValid);
                break;
        }
    }

    private static string Key(DnsRecord r) => $"{r.Name.ToLowerInvariant()}|{r.Type}|{r.Destination.ToLowerInvariant()}";

    /// <summary>The zone as it would be, and the operations that are really sent: built from the live records and the checked values only (finding 1 of the review of milestone 3).</summary>
    public sealed record ZoneChange(DnsRecord[] Zone, IReadOnlyList<RecordOp> Ops);

    /// <summary>
    /// A change set against the zone as it is now. Every op must fit what the zone holds (an update or delete names an existing record whose current content is
    /// the op's <c>Before</c>), touch only editable, visible records, and leave a valid zone: no CNAME next to another record of its name, no duplicate. A name
    /// that a DDNS job keeps (<paramref name="owned"/>, as "name|type") cannot be changed by hand. Returns the zone as it would be and the <b>normalised</b>
    /// operations (only these are sent and stored), or every wrong field at once. A create carries no id and no before; an update is the live record with its
    /// destination changed and nothing else (a changed name or type is refused: that is a delete and a create, which asks for the name); a delete is the live record.
    /// The request's own ids and priorities are never passed on.
    /// </summary>
    public static Result<ZoneChange> Plan(IReadOnlyList<DnsRecord> current, IReadOnlyList<RecordOp> ops, ISet<string>? owned = null)
    {
        var v = new Validator();
        var zone = current.ToList();
        var clean = new List<RecordOp>(); var touched = new HashSet<string>(StringComparer.Ordinal);
        if (ops.Count is 0 or > 50) v.Fail("ops", ops.Count == 0 ? Validator.Required : Validator.OutOfRange);
        for (var i = 0; i < ops.Count && ops.Count <= 50; i++)
        {
            var op = ops[i]; var p = $"ops.{i}.";
            var target = op.Kind == RecordOpKind.Create ? null : op.Before?.Id is { } id ? zone.FirstOrDefault(z => z.Id == id) : null;
            if (op.Kind != RecordOpKind.Create && target is null) { v.Fail(p + "id", "dns.changed_elsewhere"); continue; }
            if (target is not null && !touched.Add(target.Id!)) { v.Fail(p + "id", "dns.duplicate_op"); continue; }   // one record, one operation in a change set
            if (target is not null)
            {
                if (op.Before is { } b && (b.Name != target.Name || b.Type != target.Type || b.Destination != target.Destination || b.Priority != target.Priority)) { v.Fail(p + "id", "dns.changed_elsewhere"); continue; }
                if (!IsEditable(target.Type)) { v.Fail(p + "type", "dns.type_readonly"); continue; }
                if (IsHidden(target)) { v.Fail(p + "name", "dns.reserved"); continue; }
                if (owned?.Contains($"{target.Name.ToLowerInvariant()}|{target.Type}") == true) { v.Fail(p + "name", "dns.owned_by_job"); continue; }
            }
            if (op.Kind == RecordOpKind.Delete) { zone.Remove(target!); clean.Add(new(RecordOpKind.Delete, target, null)); continue; }
            if (op.After is not { } after) { v.Fail(p + "destination", Validator.Required); continue; }
            DnsRecord next;
            if (target is null) next = new DnsRecord(null, after.Name.ToLowerInvariant(), after.Type, null, after.Destination);   // a create: no id, whatever the request said
            else
            {
                // an update changes the destination only: a record that changes its name or type is another record
                if (!after.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase) || after.Type != target.Type) { v.Fail(p + "name", "dns.update_changes_name"); continue; }
                next = target with { Destination = after.Destination };
            }
            CheckRecord(next, v, p);
            if (owned?.Contains($"{next.Name}|{next.Type}") == true) v.Fail(p + "name", "dns.owned_by_job");
            if (target is not null) zone[zone.IndexOf(target)] = next; else zone.Add(next);
            clean.Add(new(target is null ? RecordOpKind.Create : RecordOpKind.Update, target, next));
        }
        if (!v.Ok) return v.Error!;
        // the zone as a whole
        foreach (var g in zone.GroupBy(r => r.Name.ToLowerInvariant()))
        {
            var cname = g.Count(r => r.Type == "CNAME");
            if (cname > 1 || (cname == 1 && g.Count() > 1)) { v.Fail("ops", "dns.cname_exclusive"); break; }
        }
        if (zone.GroupBy(Key).Any(g => g.Count() > 1)) v.Fail("ops", "dns.duplicate");
        if (!v.Ok) return v.Error!;
        Result<ZoneChange> done = new ZoneChange(zone.ToArray(), clean);
        return done;
    }

    /// <summary>The zone as it would be (see <see cref="Plan"/>).</summary>
    public static Result<DnsRecord[]> Apply(IReadOnlyList<DnsRecord> current, IReadOnlyList<RecordOp> ops, ISet<string>? owned = null)
    {
        var p = Plan(current, ops, owned);
        if (!p.Ok) return p.Error!;
        Result<DnsRecord[]> zone = p.Value.Zone;
        return zone;
    }

    /// <summary>A digest of a record set (order and ids do not matter in a way that hides a change: the id is part of each line). The module's challenge records are left out: one that appears between the preview and the apply is no change.</summary>
    public static string Digest(IEnumerable<DnsRecord> records)
    {
        var lines = records.Where(r => !IsHidden(r)).Select(r => $"{r.Id}|{r.Name.ToLowerInvariant()}|{r.Type}|{r.Priority}|{r.Destination}").Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    /// <summary>The same zone content without regard to the ids the provider gave to new records (after a create the provider chooses the id).</summary>
    public static bool SameContent(IEnumerable<DnsRecord> a, IEnumerable<DnsRecord> b) =>
        a.Where(r => !IsHidden(r)).Select(Content).Order(StringComparer.Ordinal).SequenceEqual(b.Where(r => !IsHidden(r)).Select(Content).Order(StringComparer.Ordinal));   // visible records only: a certificate challenge made in that moment is not a difference
    private static string Content(DnsRecord r) => $"{r.Name.ToLowerInvariant()}|{r.Type}|{r.Priority}|{r.Destination}";

    public static IReadOnlyList<DnsChange> Describe(IReadOnlyList<RecordOp> ops) => [.. ops.Select(o => o.Kind switch
    {
        RecordOpKind.Create => new DnsChange("dns.created", o.After!.Name, o.After.Type, null, o.After.Destination),
        RecordOpKind.Delete => new DnsChange("dns.deleted", o.Before!.Name, o.Before.Type, o.Before.Destination, null),
        _ => new DnsChange("dns.changed", o.After!.Name, o.After.Type, o.Before!.Destination, o.After.Destination),
    })];

    /// <summary>The change set that undoes another (created becomes deleted, deleted becomes created, a change goes back). The ids of created records are those the provider gave.</summary>
    public static IReadOnlyList<RecordOp> Reverse(IReadOnlyList<RecordOp> ops, IReadOnlyList<DnsRecord> zoneNow)
    {
        var reversed = new List<RecordOp>();
        foreach (var o in ops.Reverse())
        {
            switch (o.Kind)
            {
                case RecordOpKind.Create:
                    // the record the provider gave an id to (stored after the read-back) when it is still the same record, else the same name, type and value
                    var made = (o.After!.Id is { } madeId ? zoneNow.FirstOrDefault(z => z.Id == madeId && z.Name.Equals(o.After.Name, StringComparison.OrdinalIgnoreCase) && z.Type == o.After.Type) : null)
                        ?? zoneNow.FirstOrDefault(z => z.Name.Equals(o.After.Name, StringComparison.OrdinalIgnoreCase) && z.Type == o.After.Type && z.Destination == o.After.Destination);
                    if (made is not null) reversed.Add(new(RecordOpKind.Delete, made, null));
                    break;
                case RecordOpKind.Delete: reversed.Add(new(RecordOpKind.Create, null, o.Before! with { Id = null })); break;
                default:
                    var now = zoneNow.FirstOrDefault(z => z.Id == o.Before!.Id && z.Name.Equals(o.Before.Name, StringComparison.OrdinalIgnoreCase) && z.Type == o.Before.Type && z.Destination == o.After!.Destination);   // the same record, still as this change left it: a later change of it is not overwritten
                    if (now is not null) reversed.Add(new(RecordOpKind.Update, now, o.Before));
                    break;
            }
        }
        return reversed;
    }
}
