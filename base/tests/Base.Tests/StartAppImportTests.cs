using System.Net;

namespace Base.Tests;

/// <summary>
/// The import assistant of the start app (a page template): the steps work through the browser's own forms, the final write is one service with a cap, the state in the hidden fields is never trusted,
/// and every entry belongs to the person who made it.
/// </summary>
public partial class StartAppPageTests
{
    [Fact]
    public async Task The_import_shows_its_review_writes_only_the_ticked_lines_for_the_person_and_ends_on_a_summary()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, viewer) = await StartAsync(db);
        await using var _ = kit;

        // step 1 -> 2: the lines become rows with a box each (a list mark and empty lines are dropped); nothing is written yet
        var review = await StartAppKit.Html(await Send(kit, "/items/import", member, ("step", "1"), ("lines", "- Milk\n\n  * Bread <b>\nEggs\r\n")));
        Assert.Contains("3 lines found", review);
        Assert.Contains("Bread &lt;b&gt;", review);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(review, "name=\"keep\"").Count);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items"));

        // step 2 -> 3: only line 0 and 2 are kept; an index that is no line is dropped, a title is the text the server parsed itself
        var made = await Send(kit, "/items/import", member, ("step", "2"), ("lines", "- Milk\n* Bread\nEggs"), ("keep", "0"), ("keep", "2"), ("keep", "99"), ("keep", "x"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        Assert.Equal("/items/import?done=2", made.Headers.Location!.OriginalString);
        Assert.Equal("Eggs,Milk", await db.ScalarAsync<string>("select string_agg(title, ',' order by title) from sk_items where user_id = $1", member.Id));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", other.Id));
        Assert.Contains("2 entries made", await Page(kit, "/items/import?done=2", member));
        Assert.Contains("50 entries made", await Page(kit, "/items/import?done=5000", member));      // only a number to show, clamped

        // a viewer has no items.write: the page is 403 for a get and a post
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(kit, "/items/import", viewer, ("step", "2"), ("lines", "Nope"), ("keep", "0"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Get("/items/import", viewer.Token))).StatusCode);
    }

    [Fact]
    public async Task The_import_refuses_too_many_lines_a_line_too_long_and_nothing_chosen_and_writes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var fifty = string.Join('\n', Enumerable.Range(1, 50).Select(i => "Line " + i));
        var fiftyOne = fifty + "\nLine 51";

        // step 1 shows every wrong field again, with what was typed
        Assert.Contains("Too many lines", await StartAppKit.Html(await Send(kit, "/items/import", member, ("step", "1"), ("lines", fiftyOne))));
        Assert.Contains("Too long", await StartAppKit.Html(await Send(kit, "/items/import", member, ("step", "1"), ("lines", new string('x', 201)))));
        Assert.Contains("Please fill this in", await StartAppKit.Html(await Send(kit, "/items/import", member, ("step", "1"), ("lines", " \n\n  "))));
        // step 2 is a form of the browser, so it is checked again by the service whatever step 1 said: a forged text, nothing ticked
        var forged = await Send(kit, "/items/import", member, [("step", "2"), ("lines", fiftyOne), .. Enumerable.Range(0, 51).Select(i => ("keep", i.ToString()))]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.StatusCode);
        Assert.Contains("Too many lines", await StartAppKit.Html(forged));
        Assert.Contains("Please fill this in", await StartAppKit.Html(await Send(kit, "/items/import", member, ("step", "2"), ("lines", "One"))));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items"));

        // exactly the cap is fine, in one transaction
        var all = await Send(kit, "/items/import", member, [("step", "2"), ("lines", fifty), .. Enumerable.Range(0, 50).Select(i => ("keep", i.ToString()))]);
        Assert.Equal(HttpStatusCode.SeeOther, all.StatusCode);
        Assert.Equal(50, await db.ScalarAsync<long>("select count(*) from sk_items"));
    }
}
