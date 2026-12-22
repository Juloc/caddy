using Base.Data;

namespace Base.Tests;

/// <summary>
/// <see cref="SqlColumns"/> (decision 811): a select list read by name, so a column added in the middle moves no reader.
/// </summary>
public class SqlColumnsTests
{
    private static readonly SqlColumns Items = new("""
        id, b.name, note,
        array(select x from unnest(array[1, 2]) x order by x) as numbers,
        exists (select 1 where 1 = 1) as has_lines,
        cast(amount as numeric) as amount, coalesce(label, 'a, b') as label
        """);

    [Fact]
    public void Each_entry_is_named_by_its_alias_or_its_plain_column()
    {
        Assert.Equal(["id", "name", "note", "numbers", "has_lines", "amount", "label"], Items.Names);
        Assert.Equal(7, Items.Count);
        Assert.Equal(1, Items["name"]);
        Assert.Equal(4, Items["has_lines"]);
        Assert.Equal(Items.Sql, $"{Items}");
    }

    [Theory]
    [InlineData("id, count(*)")]
    [InlineData("id, amount::text")]
    [InlineData("id, cast(amount as int)")]
    [InlineData("id, , name")]
    [InlineData("id, b.id")]
    public void A_list_with_an_entry_that_cannot_be_asked_for_is_refused(string list) =>
        Assert.Throws<InvalidOperationException>(() => new SqlColumns(list));

    [Fact]
    public void An_unknown_name_throws_and_names_what_there_is()
    {
        var e = Assert.Throws<KeyNotFoundException>(() => Items["notes"]);
        Assert.Contains("note,", e.Message);
    }

    /// <summary>The guard for readers that still count positions: the list's length is pinned, a column added without them fails at once.</summary>
    [Fact]
    public void A_pinned_count_fails_when_the_list_grows_without_its_readers()
    {
        Assert.Equal(3, new SqlColumns("id, name, note", count: 3).Count);
        var e = Assert.Throws<InvalidOperationException>(() => new SqlColumns("id, name, added, note", count: 3));
        Assert.Contains("written for 3", e.Message);
    }

    /// <summary>The scenario the part is for: a column added before the ones a reader wants leaves every read by name right, and the extra column after the list is at Count.</summary>
    [Fact]
    public async Task Reads_by_name_stay_right_when_a_column_is_added_in_the_middle()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        await db.ExecAsync("create table items (id int, added text, name text, note text, amount int, label text)");
        await db.ExecAsync("insert into items values (1, 'new', 'one', 'the note', 5, null)");

        foreach (var list in new[] { "id, b.name, note, amount", "id, b.added, b.name, note, amount" })
        {
            var c = new SqlColumns(list);
            var row = await db.Data.FirstAsync($"select {c}, count(*) over () as total from items b", r =>
            {
                c.Check(r);
                return new { Name = r.GetString(c["name"]), Note = r.GetString(c["note"]), Amount = r.GetInt32(c["amount"]), Total = r.GetInt64(c.Count) };
            }, ct);
            Assert.Equal(new { Name = "one", Note = "the note", Amount = 5, Total = 1L }, row);
        }
    }

    [Fact]
    public async Task Check_finds_a_list_whose_names_and_row_disagree()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        await db.ExecAsync("create table items (id int, name text)");
        await db.ExecAsync("insert into items values (1, 'one')");
        var c = new SqlColumns("id, name");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Data.FirstAsync("select name, id from items", r => { c.Check(r); return ""; }, ct));
        Assert.Contains("\"name\", the list says \"id\"", e.Message);
    }
}
