using System.Net;

namespace Base.Tests;

/// <summary>
/// The timeline of the start app (decision 413): the month shows the entries of the person who asks and nobody else's (the statement names the owner, DATA-03), a garbage or far-off month in the address is
/// this month and not an error, and the due day of the form is checked and kept (a wrong one shows the form again; the way back is only ever a path of the app).
/// </summary>
public partial class StartAppPageTests
{
    private static Task AddDue(TestDb db, Guid user, string title, string due, bool done = false) =>
        db.ExecAsync("insert into sk_items (id, user_id, title, note, done, due) values (gen_random_uuid(), $1, $2, '', $3, $4::date)", user, title, done, due);

    [Fact]
    public async Task The_timeline_shows_the_entries_of_the_month_of_the_person_who_asks_and_nobody_elses()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, viewer) = await StartAsync(db);
        await using var _ = kit;
        await AddDue(db, member.Id, "Mine on the fourth", "2026-12-04");
        await AddDue(db, member.Id, "Mine in January", "2027-01-05");
        await AddDue(db, other.Id, "Theirs on the fourth", "2026-12-04");

        var december = await Page(kit, "/timeline?kind=month&day=2026-12-01", member);
        Assert.Contains("Mine on the fourth", december);
        Assert.DoesNotContain("Theirs on the fourth", december);
        Assert.DoesNotContain("Mine in January", december);                                       // another month
        Assert.Contains("href=\"#day-20261204\"", december);                                       // the day with an entry leads to its place in the list
        Assert.Contains("href=\"/items/new?due=2026-12-05&amp;return=", december);                 // an empty day starts a new entry for it
        Assert.Contains("Mine in January", await Page(kit, "/timeline?kind=month&day=2027-01-01", member));

        // a person who may only read sees the month and no way to add
        var read = await Page(kit, "/timeline?kind=month&day=2026-12-01", viewer);
        Assert.DoesNotContain("/items/new", read);
    }

    [Theory]
    [InlineData("?kind=zzz&day=garbage")]
    [InlineData("?kind=year&day=2026-12-01")]
    [InlineData("?day=0001-01-01")]
    [InlineData("?day=9999-12-31")]
    [InlineData("?day=2026-02-30")]
    public async Task A_month_that_is_garbage_or_out_of_range_is_this_month_and_never_an_error(string query)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/timeline" + query, member.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_due_day_is_checked_kept_and_cleared_and_the_way_back_is_a_local_path()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        // a day that is no date shows the form again with the field named; nothing is saved
        var wrong = await Send(kit, "/items/new", member, ("title", "Has a day"), ("note", ""), ("due", "24.12.2026"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items"));

        // the timeline's own address: the day is suggested, the page to come back to is followed (a local path only)
        var form = await Page(kit, "/items/new?due=2026-12-24&return=%2Ftimeline%3Fday%3D2026-12-01", member);
        Assert.Contains("value=\"2026-12-24\"", form);
        var saved = await Send(kit, "/items/new?due=2026-12-24&return=%2Ftimeline%3Fday%3D2026-12-01", member, ("title", "Has a day"), ("note", ""), ("due", "2026-12-24"));
        Assert.Equal("/timeline?day=2026-12-01", saved.Headers.Location!.OriginalString);
        Assert.Equal("2026-12-24", await db.ScalarAsync<string>("select due::text from sk_items"));
        var away = await Send(kit, "/items/new?return=https%3A%2F%2Fexample.com%2F", member, ("title", "Elsewhere"), ("note", ""), ("due", ""));
        Assert.Equal("/", away.Headers.Location!.OriginalString);

        // an edit with an empty field clears the day; an edit by a caller that gives none (an AI) would leave it, which the service's null is for
        var id = await OneId(db, "Has a day");
        var cleared = await Send(kit, $"/items/{id}/edit", member, ("title", "Has a day"), ("note", ""), ("due", ""));
        Assert.Equal(HttpStatusCode.SeeOther, cleared.StatusCode);
        Assert.Null(await db.ScalarAsync<string?>("select due::text from sk_items where id = $1", id));
    }
}
