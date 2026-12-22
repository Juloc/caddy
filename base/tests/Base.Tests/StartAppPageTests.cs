using System.Net;
using Base.Data;
using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// The pages of the start app on 1.0 (samples/StartApp): create, edit, tick and delete through the browser's own forms without script, the entries of another person (404 for read and for every write), the viewer who
/// sees no write action, search, "open only", the pager, and every wrong field at once (FORM-02).
/// </summary>
public partial class StartAppPageTests
{
    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Other, TestPerson Viewer)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member", "en"), await kit.AddPersonAsync("Test Other", "member", "en"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"));
    }

    private static async Task<string> Page(StartAppKit kit, string url, TestPerson who) => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, who.Token)));

    private static Task<HttpResponseMessage> Send(StartAppKit kit, string url, TestPerson who, params (string, string)[] fields) =>
        kit.Client.SendAsync(kit.Post(url, who, who.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

    private static async Task<Guid> OneId(TestDb db, string title) => await db.ScalarAsync<Guid>("select id from sk_items where title = $1", title);


    [Fact]
    public async Task An_entry_is_made_changed_ticked_and_deleted_through_the_forms_alone()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        // the list is empty and says what belongs here, with the first step as a link
        var empty = await Page(kit, "/", member);
        Assert.Contains("Nothing on the list yet.", empty);
        Assert.Contains("<a class=\"btn go\" href=\"/items/new\" data-dialog>", empty);
        Assert.DoesNotContain("<table", empty);

        // create: the page of the form is a dialog page; the post saves and leads to the list with a hint
        var form = await Page(kit, "/items/new", member);
        Assert.Contains("<dialog class=\"sheet as-page\" aria-labelledby=\"sheet-title\" open>", form);
        Assert.Contains("action=\"/items/new\"", form);
        var created = await Send(kit, "/items/new", member, ("title", "  Buy <milk> & eggs "), ("note", "two\nlitres"));
        Assert.Equal(HttpStatusCode.SeeOther, created.StatusCode);
        Assert.Equal("/", created.Headers.Location!.OriginalString);
        var id = await OneId(db, "Buy <milk> & eggs");                                           // trimmed, kept as typed
        Assert.Equal("two\nlitres", await db.ScalarAsync<string>("select note from sk_items where id = $1", id));
        var list = await Page(kit, "/", member);
        Assert.Contains("Buy &lt;milk&gt; &amp; eggs", list);
        Assert.Contains($"href=\"/items/{id}\"", list);                                           // the row links to its page

        // the detail has a way back; the edit page shows what is stored
        var detail = await Page(kit, $"/items/{id}", member);
        Assert.Contains("class=\"btn ghost icon-only\" href=\"/\"", detail);
        Assert.Contains("two\nlitres", detail);
        var edit = await Page(kit, $"/items/{id}/edit", member);
        Assert.Contains("value=\"Buy &lt;milk&gt; &amp; eggs\"", edit);
        Assert.Contains($"formaction=\"/items/{id}/trash\"", edit);                                // delete stands at the left of the foot: it posts at once (decision 484)

        // edit: title, note and done
        var changed = await Send(kit, $"/items/{id}/edit", member, ("title", "Buy bread"), ("note", ""), ("done", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, changed.StatusCode);
        Assert.Equal($"/items/{id}", changed.Headers.Location!.OriginalString);
        Assert.Equal((true, "Buy bread"), (await db.ScalarAsync<bool>("select done from sk_items where id = $1", id), await db.ScalarAsync<string>("select title from sk_items where id = $1", id)));

        // tick: a small form per row (open again), and one that ticks an open row off
        await Send(kit, $"/items/{id}/done", member, ("done", "0"), ("next", "/?q=bread"));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", id));
        var rows = await Page(kit, "/", member);
        Assert.Contains("/done", rows);                                          // the tick is a line of the row's menu now, no inline button
        var tick = await Send(kit, $"/items/{id}/done", member, ("done", "1"), ("next", "/?q=bread"));
        Assert.Equal("/?q=bread", tick.Headers.Location!.OriginalString);                          // back to the page it came from
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", id));
        Assert.Equal("/", (await Send(kit, $"/items/{id}/done", member, ("done", "0"), ("next", "https://evil.example/"))).Headers.Location!.OriginalString);

        // delete: no question, the entry goes to the bin and can be taken back (decision 484)
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where deleted_at is null"));
        var deleted = await Send(kit, $"/items/{id}/trash", member);
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where deleted_at is null"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items"));                // still there, in the bin
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, $"/items/{id}/undo", member)).StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where deleted_at is null"));
    }

    [Fact]
    public async Task An_entry_of_another_person_is_404_for_a_read_and_for_every_write_and_stays_as_it_was()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, _) = await StartAsync(db);
        await using var _ = kit;
        await Send(kit, "/items/new", other, ("title", "Private"), ("note", "secret note"));
        var id = await OneId(db, "Private");

        foreach (var url in new[] { $"/items/{id}", $"/items/{id}/edit" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get(url, member.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, $"/items/{id}/edit", member, ("title", "Mine now"), ("note", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, $"/items/{id}/done", member, ("done", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, $"/items/{id}/trash", member)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, $"/items/{id}/undo", member)).StatusCode);
        // the answer says nothing about the entry
        Assert.DoesNotContain("Private", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get($"/items/{id}", member.Token))));
        Assert.DoesNotContain("Private", await Page(kit, "/", member));
        // an id that does not exist is the same answer, and a text that is no id is no page at all
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{Guid.NewGuid()}", member.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get("/items/not-an-id", member.Token))).StatusCode);

        Assert.Equal(("Private", "secret note", false), (await db.ScalarAsync<string>("select title from sk_items where id = $1", id), await db.ScalarAsync<string>("select note from sk_items where id = $1", id), await db.ScalarAsync<bool>("select done from sk_items where id = $1", id)));
        Assert.Equal(other.Id, await db.ScalarAsync<Guid>("select user_id from sk_items where id = $1", id));
    }

    [Fact]
    public async Task A_viewer_sees_no_write_action_and_a_forged_post_is_403_for_every_write()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, viewer) = await StartAsync(db);
        await using var _ = kit;
        await Send(kit, "/items/new", member, ("title", "Shared in spirit"), ("note", ""));
        await db.ExecAsync("insert into sk_items (id, user_id, title) values (gen_random_uuid(), $1, 'Viewer entry')", viewer.Id);
        var mine = await OneId(db, "Viewer entry");

        var html = await Page(kit, "/", viewer);
        foreach (var write in new[] { "/items/new", "/done", "class=\"btn sm", "action-bar" }) Assert.DoesNotContain(write, html);
        Assert.Contains("Viewer entry", html);                                            // may read what is theirs
        Assert.DoesNotContain("Shared in spirit", html);
        var detail = await Page(kit, $"/items/{mine}", viewer);
        foreach (var write in new[] { "/edit", "/trash", "/done" }) Assert.DoesNotContain(write, detail);

        foreach (var (url, fields) in new (string, (string, string)[])[] { ("/items/new", [("title", "x")]), ($"/items/{mine}/edit", [("title", "x")]), ($"/items/{mine}/done", [("done", "1")]), ($"/items/{mine}/trash", []) })
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(kit, url, viewer, fields)).StatusCode);
        foreach (var url in new[] { "/items/new", $"/items/{mine}/edit" })
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Get(url, viewer.Token))).StatusCode);
        Assert.Equal(("Viewer entry", false), (await db.ScalarAsync<string>("select title from sk_items where id = $1", mine), await db.ScalarAsync<bool>("select done from sk_items where id = $1", mine)));
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items"));
    }

    [Fact]
    public async Task Invalid_input_shows_every_wrong_field_at_once_keeps_what_was_typed_and_marks_the_first_for_focus()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var response = await Send(kit, "/items/new", member, ("title", "   "), ("note", new string('n', 4001)), ("done", "1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var html = await StartAppKit.Html(response);
        Assert.Equal(2, Regex.Matches(html, "class=\"field invalid\"").Count);                 // both wrong fields at once, each with its error in words
        Assert.Equal(2, Regex.Matches(html, "class=\"field-error\"").Count);
        Assert.Matches("(?s)id=\"f-title\"[^>]*autofocus[^>]*>", html);                          // the first wrong field takes the focus
        Assert.Single(Regex.Matches(html, "autofocus"));                                         // and only the first
        Assert.Contains("<input type=\"checkbox\" name=\"done\" value=\"1\" checked>", html);    // what was typed is kept, the box too
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items"));
        // the edit page does the same and keeps the entry's own place
        await Send(kit, "/items/new", member, ("title", "Keep me"), ("note", ""));
        var id = await OneId(db, "Keep me");
        var edit = await Send(kit, $"/items/{id}/edit", member, ("title", ""), ("note", "x"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, edit.StatusCode);
        Assert.Contains("class=\"field invalid\"", await StartAppKit.Html(edit));
        Assert.Equal("Keep me", await db.ScalarAsync<string>("select title from sk_items where id = $1", id));
    }

    [Fact]
    public async Task The_search_looks_in_the_titles_only_and_takes_percent_signs_literally_and_open_only_hides_what_is_done()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, _) = await StartAsync(db);
        await using var _ = kit;
        foreach (var (title, note) in new[] { ("Call the dentist", "x"), ("Buy 100% cotton", "x"), ("Plan the bench", "dentist"), ("Water plants", "x") })
            await Send(kit, "/items/new", member, ("title", title), ("note", note));
        await Send(kit, "/items/new", other, ("title", "Dentist of another person"), ("note", ""));
        await Send(kit, $"/items/{await OneId(db, "Water plants")}/done", member, ("done", "1"));

        var found = await Page(kit, "/?q=DENTIST", member);                                       // not case sensitive, only in titles, only mine
        Assert.Contains("Call the dentist", found);
        Assert.DoesNotContain("Plan the bench", found);
        Assert.DoesNotContain("another person", found);
        Assert.Contains("value=\"DENTIST\"", found);
        var percent = await Page(kit, "/?q=100%25", member);                                      // a percent sign is a percent sign, not "anything"
        Assert.Contains("Buy 100% cotton", percent);
        Assert.DoesNotContain("Call the dentist", percent);
        var wildcard = await Page(kit, "/?q=%25", member);
        Assert.Contains("Buy 100% cotton", wildcard);
        Assert.DoesNotContain("Water plants", wildcard);
        var none = await Page(kit, "/?q=zzz", member);
        Assert.Contains("No matches", none);                                                       // an empty answer to a search is not the empty list; the bar stays and the way back is offered
        Assert.Contains("class=\"fbar\"", none);
        Assert.Contains("Reset filters", none);
        Assert.DoesNotContain("Create the first entry", none);

        // open only: by link, and by the person's own setting when the address says nothing
        var open = await Page(kit, "/?open=1", member);
        Assert.DoesNotContain("Water plants", open);
        Assert.Contains("Call the dentist", open);
        Assert.Contains("State: Open", open);                                                      // the filter bar shows the choice as an active pill
        Assert.Contains("Water plants", await Page(kit, "/?open=0", member));
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'items.hideDone', 'true')", member.Id);
        var byDefault = await Page(kit, "/", member);
        Assert.DoesNotContain("Water plants", byDefault);
        Assert.Contains("State: Open", byDefault);
        Assert.Contains("Water plants", await Page(kit, "/?open=0", member));                     // the page's own choice wins over the setting
        // a search keeps the choice of the page
        Assert.Contains("<option value=\"done\" selected>", await Page(kit, "/?open=0&q=a", member));
        // a long search is cut, and a text with odd characters is only a text
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/?q=" + new string('a', 500) + "%27%22%3Cb%3E%5C", member.Token))).StatusCode);
    }

    [Fact]
    public async Task The_list_comes_in_pages_by_cursor_with_the_search_and_the_filter_kept_in_the_link_to_the_next()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into sk_items (id, user_id, title) select gen_random_uuid(), $1, 'Row ' || g from generate_series(1, 120) g", member.Id);

        var first = await Page(kit, "/?q=Row&open=1", member);
        Assert.Equal(50, Regex.Matches(first, "<tr class=\"t-row\"[ >]").Count);
        string Next(string html) => WebUtility.HtmlDecode(Regex.Match(html, "<a class=\"btn ghost wide\" href=\"(\\?[^\"]+)\" rel=\"next\">").Groups[1].Value);
        var next = Next(first);
        Assert.Matches("^\\?q=Row&state=open&after=[A-Za-z0-9_-]+$", next);
        var second = await Page(kit, "/" + next, member);
        var third = await Page(kit, "/" + Next(second), member);
        Assert.Equal(50, Regex.Matches(second, "<tr class=\"t-row\"[ >]").Count);
        Assert.Equal(20, Regex.Matches(third, "<tr class=\"t-row\"[ >]").Count);
        Assert.DoesNotContain("rel=\"next\"", third);                                               // the last page has no way on
        var all = Regex.Matches(first + second + third, "Row [0-9]+").Select(m => m.Value).ToList();
        Assert.Equal(120, all.Distinct().Count());                                                  // no row twice, none missed
        // a cursor that is none starts the list again
        Assert.Equal(50, Regex.Matches(await Page(kit, "/?after=garbage", member), "<tr class=\"t-row\"[ >]").Count);
    }

    [Fact]
    public async Task The_settings_page_saves_light_language_colour_and_the_list_setting_through_its_forms()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, viewer) = await StartAsync(db);
        await using var _ = kit;

        // the look is the area "Appearance" of the settings (decision 422); the page of the app holds the list setting
        var page = await Page(kit, "/settings/appearance", member);
        foreach (var part in new[] { "name=\"scheme\" value=\"dark\"", "name=\"accent\" value=\"#1e6fd9\"", "name=\"accent_custom\"", "<select class=\"select\"", "href=\"/a/" })
            Assert.Contains(part, page);
        Assert.Contains("name=\"hideDone\"", await Page(kit, "/settings/list", member));
        Assert.Contains("swatches.css", page);                                                      // the dots of the presets are a file of their own, linked where the colour choice is

        // appearance (the base's card, which posts to the base's own address and leads back to the page it was on): a preset colour, dark, English
        var saved = await Send(kit, "/settings/appearance", member, ("scheme", "dark"), ("lang", "en"), ("accent", "#2e7d32"), ("accent_custom", "#888888"), ("accent_custom_was", "#888888"), ("next", "/settings"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("/settings", saved.Headers.Location!.OriginalString);
        Assert.Equal(["\"#2e7d32\"", "\"dark\"", "\"en\""], (await Settings(db, member)).OrderBy(x => x).ToArray());
        // the free colour wins when it was changed; the app's own colour takes the setting away
        await Send(kit, "/settings/appearance", member, ("scheme", "dark"), ("lang", "en"), ("accent", "#2e7d32"), ("accent_custom", "#Aa11bb"), ("accent_custom_was", "#888888"));
        Assert.Contains("\"#aa11bb\"", await Settings(db, member));
        var page2 = await Page(kit, "/settings/appearance", member);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/accent/aa11bb.css\">", page2);
        Assert.Contains("class=\"swatch-dot free chosen\"", page2);
        await Send(kit, "/settings/appearance", member, ("scheme", "light"), ("lang", "system"), ("accent", ""), ("accent_custom", "#aa11bb"), ("accent_custom_was", "#aa11bb"));
        Assert.DoesNotContain("accent", string.Join(' ', await db.Data.QueryAsync("select key from user_settings where user_id = $1", r => r.GetString(0), TestContext.Current.CancellationToken, member.Id)));
        // the list setting
        await Send(kit, "/settings/list", member, ("list", "1"), ("hideDone", "1"));
        Assert.Contains("true", await Settings(db, member));
        Assert.Contains("name=\"hideDone\" value=\"1\" checked", await Page(kit, "/settings/list", member));
        await Send(kit, "/settings/list", member, ("list", "1"));                                        // an unticked box posts nothing: off
        Assert.DoesNotContain("name=\"hideDone\" value=\"1\" checked", await Page(kit, "/settings/list", member));
        // a colour that is none is refused and nothing changes
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(kit, "/settings/appearance", member, ("scheme", "dark"), ("lang", "en"), ("accent", "#2e7d32"), ("accent_custom", "red"), ("accent_custom_was", "#888888"))).StatusCode);
        // every signed-in person has settings, whatever the role, and only their own
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/settings", viewer.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, "/settings/appearance", viewer, ("scheme", "dark"), ("lang", "de"), ("accent", ""), ("accent_custom", "#888888"), ("accent_custom_was", "#888888"))).StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(distinct user_id) from user_settings where key = 'scheme' and value = '\"dark\"'::jsonb and user_id = $1", viewer.Id));
    }

    private static async Task<List<string>> Settings(TestDb db, TestPerson who) =>
        await db.Data.QueryAsync("select value::text from user_settings where user_id = $1", r => r.GetString(0), TestContext.Current.CancellationToken, who.Id);
}
