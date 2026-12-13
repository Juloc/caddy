using Base.Core;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy;

/// <summary>
/// One row of the table of DNS records: a record of the zone, a record deleted in the last 24 hours (struck through, with "undo"), a record that is not there but should be (a change that was not confirmed, a name a DDNS job keeps), or a new record that waits
/// in the staged changes. <see cref="Staged"/> is the waiting change that is laid over the row (it shows its new values); <see cref="Flag"/> says why a row needs a look.
/// </summary>
public sealed record DnsRow(string Key, string Kind, string? RecordId, string Name, string Full, string Type, string Value, bool Editable, bool OwnedByJob, bool CarriesRoute,
    StagedItem? Staged = null, string? Flag = null, Guid? FlagChange = null, Guid? FlagJob = null, Guid? GoneChange = null, DateTimeOffset? At = null)
{
    public const string Rec = "rec", Gone = "gone", Ghost = "ghost", New = "new";
    public const string Unconfirmed = "unconfirmed", Elsewhere = "elsewhere";
}

/// <summary>
/// What the table of records shows, worked out from the zone, the recent changes, the DDNS jobs and the changes that wait (a pure function of them, so every rule has a test). 0.x did this in the browser; the rules are the same: only the newest change of a record
/// counts, a deletion is shown for 24 hours, an unclear result for 7 days unless it was forgotten, and a name a job keeps that the provider holds with another value is flagged.
/// </summary>
public static class DnsRows
{
    public static readonly TimeSpan GoneFor = TimeSpan.FromHours(24), UnclearFor = TimeSpan.FromDays(7);
    public const int PageSize = 50;

    /// <summary>The sort key of a record, the order of the zone's list: the domain itself first, then by name, type and id.</summary>
    public static (string Name, string Type, string Id) SortKey(RecordView r) => (r.Name == "@" ? "" : r.Name, r.Type, r.Id ?? "");

    /// <summary>The zone's list in the order the pages cut it: the same comparison as the cursor's, so paging can neither skip nor repeat a record.</summary>
    public static List<RecordView> Order(IEnumerable<RecordView> records) { var l = records.ToList(); l.Sort((a, b) => Compare(SortKey(a), SortKey(b))); return l; }

    private static int Compare((string Name, string Type, string Id) a, (string Name, string Type, string Id) b)
    {
        var c = string.CompareOrdinal(a.Name, b.Name);
        if (c != 0) return c;
        c = string.CompareOrdinal(a.Type, b.Type);
        return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
    }

    public static string CursorOf(RecordView r) { var k = SortKey(r); return Cursor.Encode(k.Name, k.Type, k.Id); }

    private static string ValueOf(RecordView r) => (r.Priority is { } p && p != 0 ? p + " " : "") + r.Destination;

    public sealed record Table(IReadOnlyList<DnsRow> Rows, string? Next, int Total);

    /// <summary>
    /// One page of the table. <paramref name="all"/> is the whole list of the zone as the service keeps it, in order; the page is the records after <paramref name="cursor"/> (a cursor of <see cref="CursorOf"/>), at most <see cref="PageSize"/> of them
    /// that match <paramref name="query"/>. Rows that are no record of the zone (deleted, unclear, new) stand on the first page only.
    /// </summary>
    public static Table Build(string domainName, IReadOnlyList<RecordView> all, string? cursor, string? query, IReadOnlyList<DnsChangeRow> changes, IReadOnlyList<DdnsJob> jobs, IReadOnlyList<StagedItem> staged, DateTimeOffset now)
    {
        var q = (query ?? "").Trim().ToLowerInvariant();
        bool Matches(string full, string type, string value) => q.Length == 0 || full.Contains(q, StringComparison.OrdinalIgnoreCase) || value.Contains(q, StringComparison.OrdinalIgnoreCase) || type.Equals(q, StringComparison.OrdinalIgnoreCase);

        var first = !Cursor.TryDecode(cursor, 3, out var parts);
        var key = first ? default : (Name: parts[0], Type: parts[1], Id: parts[2]);
        var visible = all.Where(r => Matches(r.FullName, r.Type, r.Destination)).ToList();
        var window = visible.Where(r => first || Compare(SortKey(r), key) > 0).Take(PageSize + 1).ToList();
        var next = window.Count > PageSize ? CursorOf(window[PageSize - 1]) : null;
        if (window.Count > PageSize) window.RemoveAt(PageSize);

        var rows = window.Select(r => new DnsRow(r.Id ?? $"{r.Name}|{r.Type}|{r.Destination}", DnsRow.Rec, r.Id, r.Name, r.FullName, r.Type, ValueOf(r), r.Editable, r.OwnedByJob, r.CarriesRoute)).ToList();
        // a record is its name, type and value (several records may share a name and a type); a null value asks for any record of the name and type
        RecordView? Find(string name, string type, string? value) => all.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && r.Type == type && (value is null || r.Destination == value));
        string DestinationOf(DnsRow x) => all.FirstOrDefault(r => x.RecordId is not null && r.Id == x.RecordId)?.Destination ?? x.Value;
        DnsRow? Shown(string name, string type, string? value)
        {
            var same = rows.Where(x => x.Kind == DnsRow.Rec && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && x.Type == type).ToList();
            // the exact record; a lone record of the name and type with another value carries the flag too (it is what the change aimed at)
            return value is null ? same.FirstOrDefault() : same.FirstOrDefault(x => DestinationOf(x) == value) ?? (same.Count == 1 ? same[0] : null);
        }
        void Flag(string name, string type, string flag, Guid? change, Guid? job, string key2, string value, string? exact)
        {
            if (Shown(name, type, exact) is { } row) rows[rows.IndexOf(row)] = row with { Flag = flag, FlagChange = change, FlagJob = job };
            else if (first && Find(name, type, exact) is null) rows.Add(new DnsRow(key2, DnsRow.Ghost, null, name, DnsRules.FullName(domainName, name), type, value, false, false, false, Flag: flag, FlagChange: change, FlagJob: job));
        }

        if (first && query is null or "")
        {
            var seen = new HashSet<string>();
            foreach (var change in changes)
            {
                if (change.Kind is "test" or "ddns") continue;
                var age = now - change.At;
                foreach (var op in change.Changes)
                {
                    var k = op.Name.ToLowerInvariant() + "|" + op.Type + "|" + (op.After ?? op.Before);
                    if (!seen.Add(k) || change.UndoneBy is not null) continue;              // only the newest change of a record counts
                    var live = Find(op.Name, op.Type, op.Code == "dns.deleted" ? op.Before : op.After);
                    if (op.Code == "dns.deleted" && live is null && age < GoneFor && change.Result is "applied" or "partial" or "unknown")
                        rows.Add(new DnsRow("gone:" + change.Id + k, DnsRow.Gone, null, op.Name, DnsRules.FullName(domainName, op.Name), op.Type, op.Before ?? "", false, false, false, GoneChange: change.Id, At: change.At));
                    else if (change.Result == "unknown" && !change.Dismissed && age < UnclearFor && op.Code != "dns.deleted")
                    {
                        if (live is not null) continue;      // it is there after all
                        Flag(op.Name, op.Type, DnsRow.Unconfirmed, change.Id, null, "ghost:" + change.Id + k, op.After ?? "", op.After);
                    }
                }
            }
        }
        foreach (var job in jobs.Where(j => j.State == "changed_elsewhere")) Flag(job.Name, job.RecordType, DnsRow.Elsewhere, null, job.Id, "ghost:job:" + job.Id, job.LastValue ?? "", null);

        // the changes that wait, laid over the rows: a change of a record shows its new values, a deletion strikes the row through, a new record is a row of its own (a change whose record is nowhere is shown as a new one)
        foreach (var item in staged)
        {
            var after = item.After;
            var at = item.RecordId is null ? -1 : rows.FindIndex(r => r.Kind == DnsRow.Rec && r.RecordId == item.RecordId);
            if (at >= 0)
            {
                var row = rows[at];
                rows[at] = after is null ? row with { Staged = item } : row with { Staged = item, Full = DnsRules.FullName(domainName, after.Name), Name = after.Name, Type = after.Type, Value = after.Destination };
            }
            else if (item.RecordId is not null && all.Any(r => r.Id == item.RecordId)) { /* on another page */ }
            else if (first && after is not null)
                rows.Add(new DnsRow("staged:" + item.Id, DnsRow.New, null, after.Name, DnsRules.FullName(domainName, after.Name), after.Type, after.Destination, false, false, false, Staged: item));
        }
        return new Table(rows, next, visible.Count);
    }
}
