using Base.Ui;

namespace Base.Tests;

/// <summary>The proof that rows are streamed: a table of 200 rows allocates what a table of 2 rows does.</summary>
public class RenderAllocationTests
{
    private sealed record Row(int Id, string Name, DateTimeOffset At);

    private static readonly Column<Row>[] Columns =
    [
        new("c.id", static (ref Html h, Row r) => h.Number(r.Id)),
        new("c.name", static (ref Html h, Row r) => h.Text(r.Name)),
        new("c.at", static (ref Html h, Row r) => h.Moment(r.At)),
    ];

    private static long Allocated(Table<Row> table, TextSet texts, out int bytes)
    {
        using var buffer = new PooledBuffer(512 * 1024); // rented before the measurement: the buffer is the pool's, not the render's
        var before = GC.GetAllocatedBytesForCurrentThread();
        var h = new Html(buffer, texts);
        table.Write(ref h);
        var after = GC.GetAllocatedBytesForCurrentThread();
        bytes = buffer.WrittenCount;
        return after - before;
    }

    [Fact]
    public void A_table_of_200_rows_allocates_no_more_than_a_table_of_2_rows()
    {
        var texts = HtmlWriterTests.Texts(("c.id", "Id"), ("c.name", "Name"), ("c.at", "At"), ("empty", "Nothing"));
        var now = DateTimeOffset.UnixEpoch.AddYears(50);
        var rows = Enumerable.Range(1, 200).Select(i => new Row(i, "Item <" + i + "> & more", now.AddMinutes(i))).ToList();
        var small = new Table<Row>(rows.Take(2).ToList(), Columns, "empty");
        var large = new Table<Row>(rows, Columns, "empty");

        for (var i = 0; i < 5; i++) { Allocated(small, texts, out _); Allocated(large, texts, out _); } // warm up: JIT, caches
        // the least of five runs: the runtime may recompile a method (tiered JIT) during one run and allocate for itself,
        // while an object made per row shows in every run (red once in a full suite on 12 December, green alone)
        var a2 = Enumerable.Range(0, 5).Min(_ => Allocated(small, texts, out _));
        var a200 = Enumerable.Range(0, 5).Min(_ => Allocated(large, texts, out _));
        Allocated(small, texts, out var bytes2); Allocated(large, texts, out var bytes200);

        TestContext.Current.SendDiagnosticMessage($"allocated: 2 rows {a2} bytes, 200 rows {a200} bytes (HTML {bytes2} and {bytes200} bytes)");
        Assert.True(bytes200 > 50 * bytes2 / 2, "the 200 rows were really written");
        Assert.True(a200 <= a2 + 128, $"2 rows allocated {a2} bytes, 200 rows {a200} bytes: rows are not streamed");
    }

    private sealed record Item(Guid Id, string Title, bool Done, DateTimeOffset At);

    private static readonly Column<Item>[] ItemColumns =
    [
        new("c.name", static (ref Html h, Item r) => h.Text(r.Title)) { Link = static (ref Html h, Item r) => h.SetUrl(Attr.Href, "/items/", r.Id) },
        new("c.state", static (ref Html h, Item r) => Badge.Write(ref h, "c.state", r.Done ? "ok" : "accent")),
        new("c.at", static (ref Html h, Item r) => h.Moment(r.At)) { From = ColumnFrom.M, End = true },
        new("c.id", static (ref Html h, Item r) => h.Number(r.Title.Length)) { From = ColumnFrom.Xl, PhoneHide = true },
    ];

    private static long Allocated(Table<Item> table, TextSet texts, out int bytes)
    {
        using var buffer = new PooledBuffer(1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var h = new Html(buffer, texts, "form-token");
        table.Write(ref h);
        var after = GC.GetAllocatedBytesForCurrentThread();
        bytes = buffer.WrittenCount;
        return after - before;
    }

    /// <summary>The same proof for what a real list needs on top: a link to the row's page, a second line, columns from a width on, and an action cell with a small form and a link in every row.</summary>
    [Fact]
    public void A_table_with_links_second_lines_and_row_buttons_of_200_rows_still_allocates_no_more_than_one_of_2_rows()
    {
        var texts = HtmlWriterTests.Texts(("c.name", "Name"), ("c.state", "State"), ("c.at", "At"), ("c.id", "Id"), ("empty", "Nothing"), ("table.actions", "Actions"), ("items.tick", "Tick"), ("items.edit", "Edit"));
        var now = DateTimeOffset.UnixEpoch.AddYears(50);
        var rows = Enumerable.Range(1, 200).Select(i => new Item(Guid.NewGuid(), "Item <" + i + "> & more", i % 3 == 0, now.AddMinutes(i))).ToList();
        Cell<Item> actions = static (ref Html h, Item r) =>
        {
            RowAction.Post(ref h, "/items/", r.Id, "/done", "items.tick", Ic.Check, RowKind.Main, "done", "1", "/?q=x");
            RowAction.Link(ref h, "/items/", r.Id, "/edit", "items.edit", Ic.Edit);
        };
        var small = new Table<Item>(rows.Take(2).ToList(), ItemColumns, "empty") { LabelKey = "c.name", Actions = actions };
        var large = new Table<Item>(rows, ItemColumns, "empty") { LabelKey = "c.name", Actions = actions };

        for (var i = 0; i < 5; i++) { Allocated(small, texts, out _); Allocated(large, texts, out _); }
        // the least of five runs: the runtime may recompile a method (tiered JIT) during one run and allocate for itself,
        // while an object made per row shows in every run (red once in a full suite on 12 December, green alone)
        var a2 = Enumerable.Range(0, 5).Min(_ => Allocated(small, texts, out _));
        var a200 = Enumerable.Range(0, 5).Min(_ => Allocated(large, texts, out _));
        Allocated(small, texts, out var bytes2); Allocated(large, texts, out var bytes200);

        TestContext.Current.SendDiagnosticMessage($"allocated with links, second lines and row buttons: 2 rows {a2} bytes, 200 rows {a200} bytes (HTML {bytes2} and {bytes200} bytes)");
        Assert.True(bytes200 > 50 * bytes2 / 2, "the 200 rows were really written");
        Assert.True(a200 <= a2 + 128, $"2 rows allocated {a2} bytes, 200 rows {a200} bytes: a link, a second line or a row button is made of objects or strings");
    }

    [Fact]
    public void No_rows_is_an_empty_state_and_no_table()
    {
        var texts = HtmlWriterTests.Texts(("empty", "Nothing here"));
        var html = HtmlWriterTests.Render((ref Html h) => new Table<Row>([], Columns, "empty").Write(ref h), texts);
        Assert.Contains("Nothing here", html);
        Assert.DoesNotContain("<table", html);
    }
}
