using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>The rows of the table of records, worked out from the zone, the recent changes, the jobs and the changes that wait: the rules 0.x had in the browser, as a pure function.</summary>
public sealed class DnsRowsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static RecordView Rec(string id, string name, string type, string value, bool editable = true, bool job = false, bool route = false) =>
        new(id, name, DnsRules.FullName("example.com", name), type, null, value, editable, job, route);

    private static DnsChangeRow Change(string result, string kind, TimeSpan age, bool undone = false, bool dismissed = false, params RecordOp[] ops) =>
        new(Guid.NewGuid(), Now - age, "Test", Guid.NewGuid(), "example.com", kind, ops, DnsRules.Describe(ops), result, null, undone ? Guid.NewGuid() : null, dismissed);

    private static RecordOp Deleted(string name, string type, string value) => new(RecordOpKind.Delete, new DnsRecord("9", name, type, null, value), null);
    private static RecordOp Created(string name, string type, string value) => new(RecordOpKind.Create, null, new DnsRecord(null, name, type, null, value));

    private static DnsRows.Table Build(IReadOnlyList<RecordView> all, IReadOnlyList<DnsChangeRow>? changes = null, IReadOnlyList<DdnsJob>? jobs = null, IReadOnlyList<StagedItem>? staged = null, string? cursor = null, string? query = null) =>
        DnsRows.Build("example.com", all, cursor, query, changes ?? [], jobs ?? [], staged ?? [], Now);

    [Fact]
    public void A_record_deleted_in_the_last_day_is_a_struck_row_with_undo_unless_it_is_back_or_the_change_was_undone_or_it_is_older()
    {
        var all = new[] { Rec("1", "@", "A", "203.0.113.1") };
        var gone = Change("applied", "change", TimeSpan.FromHours(3), ops: Deleted("blog", "A", "203.0.113.30"));
        var table = Build(all, [gone]);
        var row = Assert.Single(table.Rows, r => r.Kind == DnsRow.Gone);
        Assert.Equal(("blog.example.com", "203.0.113.30", gone.Id), (row.Full, row.Value, row.GoneChange));
        Assert.DoesNotContain(Build(all, [Change("applied", "change", TimeSpan.FromHours(25), ops: Deleted("blog", "A", "x"))]).Rows, r => r.Kind == DnsRow.Gone);
        Assert.DoesNotContain(Build(all, [Change("applied", "change", TimeSpan.FromHours(3), undone: true, ops: Deleted("blog", "A", "x"))]).Rows, r => r.Kind == DnsRow.Gone);
        Assert.DoesNotContain(Build([.. all, Rec("2", "blog", "A", "203.0.113.30")], [gone]).Rows, r => r.Kind == DnsRow.Gone);                  // it is there again
        Assert.DoesNotContain(Build(all, [Change("applied", "ddns", TimeSpan.FromHours(3), ops: Deleted("blog", "A", "x"))]).Rows, r => r.Kind == DnsRow.Gone);   // a job's own writes
        Assert.DoesNotContain(Build(all, [Change("failed", "change", TimeSpan.FromHours(3), ops: Deleted("blog", "A", "x"))]).Rows, r => r.Kind == DnsRow.Gone);
        // only the newest change of a record counts: a record deleted and then made again is no gone row
        Assert.DoesNotContain(Build(all, [Change("applied", "change", TimeSpan.FromHours(1), ops: Created("blog", "A", "203.0.113.30")), gone]).Rows, r => r.Kind == DnsRow.Gone);
    }

    [Fact]
    public void Several_records_of_one_name_and_type_are_told_apart_by_their_value()
    {
        var all = new[] { Rec("1", "@", "TXT", "v=spf1 -all"), Rec("2", "@", "TXT", "other") };
        var table = Build(all, [Change("applied", "change", TimeSpan.FromHours(3), ops: Deleted("@", "TXT", "gone-value"))]);
        Assert.Equal("gone-value", Assert.Single(table.Rows, r => r.Kind == DnsRow.Gone).Value);          // the other TXT records at the same name do not hide it
        var flagged = Build(all, [Change("unknown", "change", TimeSpan.FromHours(3), ops: Created("@", "TXT", "other"))]).Rows;
        Assert.DoesNotContain(flagged, r => r.Flag is not null);                                          // one of them is the record, so it is there after all
    }

    [Fact]
    public void Paging_cuts_the_list_in_the_order_of_its_cursor_so_ids_nine_and_ten_are_neither_skipped_nor_repeated()
    {
        var all = DnsRows.Order([.. Enumerable.Range(0, 49).Select(i => Rec("r" + i, "a" + i.ToString("D2"), "A", "203.0.113.1")), Rec("9", "z", "A", "203.0.113.2"), Rec("10", "z", "A", "203.0.113.2")]);
        var first = Build(all); var second = Build(all, cursor: first.Next);
        Assert.Equal(51, first.Rows.Count + second.Rows.Count);
        Assert.Equal(51, first.Rows.Concat(second.Rows).Select(r => r.RecordId).Distinct().Count());
    }

    [Fact]
    public void A_change_whose_result_was_not_confirmed_flags_its_record_or_stands_in_for_it_until_it_is_forgotten_or_a_week_has_passed()
    {
        var unclear = Change("unknown", "change", TimeSpan.FromDays(2), ops: Created("blog", "A", "203.0.113.30"));
        var ghost = Assert.Single(Build([], [unclear]).Rows);
        Assert.Equal((DnsRow.Ghost, DnsRow.Unconfirmed, unclear.Id), (ghost.Kind, ghost.Flag, ghost.FlagChange));
        var flagged = Assert.Single(Build([Rec("5", "blog", "A", "203.0.113.99")], [unclear]).Rows);                              // there, with another value: the record carries the flag
        Assert.Equal((DnsRow.Rec, DnsRow.Unconfirmed), (flagged.Kind, flagged.Flag));
        Assert.DoesNotContain(Build([Rec("5", "blog", "A", "203.0.113.30")], [unclear]).Rows, r => r.Flag is not null);               // it is there after all
        Assert.Empty(Build([], [Change("unknown", "change", TimeSpan.FromDays(2), dismissed: true, ops: Created("blog", "A", "x"))]).Rows);
        Assert.Empty(Build([], [Change("unknown", "change", TimeSpan.FromDays(8), ops: Created("blog", "A", "x"))]).Rows);
        Assert.Empty(Build([], [Change("failed", "change", TimeSpan.FromDays(1), ops: Created("blog", "A", "x"))]).Rows);
    }

    [Fact]
    public void A_name_a_job_keeps_that_the_provider_holds_with_another_value_is_flagged()
    {
        var job = new DdnsJob(Guid.NewGuid(), Guid.NewGuid(), "example.com", Guid.NewGuid(), "home", "A", 300, true, false, "changed_elsewhere", "ddns.found 203.0.113.9", "198.51.100.7", Now, Now, "home.example.com");
        var there = Assert.Single(Build([Rec("5", "home", "A", "203.0.113.9", job: true)], jobs: [job]).Rows);
        Assert.Equal((DnsRow.Elsewhere, job.Id), (there.Flag, there.FlagJob));
        var missing = Assert.Single(Build([], jobs: [job]).Rows);
        Assert.Equal((DnsRow.Ghost, "198.51.100.7"), (missing.Kind, missing.Value));
        Assert.Empty(Build([], jobs: [job with { State = "ok" }]).Rows);
    }

    [Fact]
    public void The_changes_that_wait_are_laid_over_the_rows_a_new_record_is_a_row_of_its_own_and_a_change_of_a_record_on_another_page_is_not_shown_twice()
    {
        var all = new[] { Rec("1", "@", "A", "203.0.113.1"), Rec("2", "app", "A", "203.0.113.2") };
        StagedItem Item(string? recordId, string kind, params RecordOp[] ops) => new(Guid.NewGuid(), recordId, kind, ops, Now);
        var update = Item("2", "update", new RecordOp(RecordOpKind.Update, new DnsRecord("2", "app", "A", null, "203.0.113.2"), new DnsRecord("2", "app", "A", null, "203.0.113.20")));
        var delete = Item("1", "delete", Deleted("@", "A", "203.0.113.1"));
        var created = Item(null, "create", Created("blog", "TXT", "hello"));
        var table = Build(all, staged: [update, delete, created]);
        Assert.Equal("203.0.113.20", table.Rows.Single(r => r.RecordId == "2").Value);               // shows the new value
        Assert.Equal(update, table.Rows.Single(r => r.RecordId == "2").Staged);
        Assert.Equal(delete, table.Rows.Single(r => r.RecordId == "1").Staged);
        var made = table.Rows.Single(r => r.Kind == DnsRow.New);
        Assert.Equal(("blog.example.com", "TXT", "hello"), (made.Full, made.Type, made.Value));
        // a change of a record the zone does not hold any more is shown as a new record; one that is on another page waits for its page
        Assert.Contains(Build([], staged: [update]).Rows, r => r.Kind == DnsRow.New && r.Value == "203.0.113.20");
        var many = Enumerable.Range(1, 120).Select(i => Rec(i.ToString(), "h" + i.ToString("D3"), "A", "203.0.113." + (i % 250))).ToList();
        var first = Build(many, staged: [Item("120", "delete", Deleted("h120", "A", "x"))]);
        Assert.DoesNotContain(first.Rows, r => r.RecordId == "120" || r.Kind == DnsRow.New);
    }

    [Fact]
    public void The_table_pages_by_cursor_fifty_to_a_page_searches_and_shows_the_rows_that_are_no_records_on_the_first_page_only()
    {
        var all = Enumerable.Range(1, 120).Select(i => Rec(i.ToString(), "h" + i.ToString("D3"), "A", "203.0.113." + i)).ToList();
        var gone = Change("applied", "change", TimeSpan.FromHours(1), ops: Deleted("old", "A", "203.0.113.200"));
        var first = Build(all, [gone]);
        Assert.Equal((50 + 1, 120), (first.Rows.Count, first.Total));                               // fifty records and the row of the deleted one
        Assert.NotNull(first.Next);
        var second = Build(all, [gone], cursor: first.Next);
        Assert.Equal("h051", second.Rows[0].Name);
        Assert.DoesNotContain(second.Rows, r => r.Kind == DnsRow.Gone);
        var third = Build(all, cursor: second.Next);
        Assert.Equal((20, null), (third.Rows.Count, third.Next));
        Assert.Equal(120, first.Total + 0);
        var found = Build(all, query: "h07");
        Assert.Equal(10, found.Rows.Count);
        Assert.Equal(10, found.Total);
        Assert.Equal(2, Build(all, query: "203.0.113.119").Total + 1);                              // the value is searched too (203.0.113.119 and nothing else)
        Assert.Equal(["h001", "h002"], Build(all.Take(2).ToList()).Rows.Select(r => r.Name));
        // the domain itself sorts first
        List<RecordView> two = [Rec("1", "a", "A", "x"), Rec("2", "@", "A", "y")];
        Assert.Equal("@", Build([.. two.OrderBy(r => DnsRows.SortKey(r))]).Rows[0].Name);
    }
}
