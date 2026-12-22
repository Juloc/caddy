using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The explorer table and the side panel of the start app's list (decision 421): the sort comes from a whitelist and pages on by cursor without a miss or a repeat, the bulk form keeps its token (SEC-04), and the panel of an entry
/// is the same for the page (<c>?panel=</c>) and for its part, with the permission of the list and the owner in the statement (DATA-03).
/// </summary>
public class StartAppExplorerTests
{
    [Fact]
    public void The_sort_keys_come_from_the_list_the_page_declared_and_anything_else_is_the_default()
    {
        string[] allowed = ["created", "title", "state"];
        Assert.Equal(("title", false), TableSort.Parse("title", "asc", allowed, "created", true));
        Assert.Equal(("title", true), TableSort.Parse("title", "desc", allowed, "created", true));
        Assert.Equal(("created", true), TableSort.Parse(null, null, allowed, "created", true));
        // a key that is not declared (a column of the table, a piece of SQL, another case) is the default, and so is a way that is no way
        foreach (var bad in new[] { "id", "Title", "title; drop table sk_items", "title ", "", "created_at", "' or 1=1 --", "../title" })
            Assert.Equal(("created", true), TableSort.Parse(bad, "asc", allowed, "created", true).Key is "created" ? ("created", true) : ("WRONG", false));
        Assert.Equal(("title", true), TableSort.Parse("title", "sideways", allowed, "created", true));
        Assert.Equal(("title", false), TableSort.Parse("title", "up", allowed, "created", false));
    }

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Other, TestPerson Viewer)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member", "en"), await kit.AddPersonAsync("Test Other", "member", "en"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"));
    }

    private static async Task<string> Page(StartAppKit kit, string url, TestPerson who) => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, who.Token)));

    private static string Next(string html) => WebUtility.HtmlDecode(Regex.Match(html, "<a class=\"btn ghost wide\" href=\"(\\?[^\"]+)\" rel=\"next\">").Groups[1].Value);

    private static List<string> Titles(string html) => [.. Regex.Matches(html, "<td class=\"c-title\"><div class=\"t-name\"><span class=\"t-text\"><a href=\"/items/[0-9a-f-]{36}\">([^<]+)</a>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))];

    [Fact]
    public async Task A_sorted_list_pages_on_by_cursor_with_none_missed_and_none_twice_and_a_bad_key_is_the_default()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, _) = await StartAsync(db);
        await using var _ = kit;
        // 120 titles that sort differently from the order they were made in, some done, and one entry of another person that must never show
        await db.ExecAsync("insert into sk_items (id, user_id, title, done) select gen_random_uuid(), $1, 'Row ' || lpad(((g * 37) % 120)::text, 3, '0'), g % 4 = 0 from generate_series(1, 120) g", member.Id);
        await db.ExecAsync("insert into sk_items (id, user_id, title) values (gen_random_uuid(), $1, 'Row 000 of the other')", other.Id);

        foreach (var (query, ascending) in new[] { ("sort=title&dir=asc", true), ("sort=title&dir=desc", false) })
        {
            var all = new List<string>();
            var html = await Page(kit, "/?" + query, member);
            for (var pages = 0; pages < 5; pages++)
            {
                all.AddRange(Titles(html));
                var next = Next(html);
                if (next.Length == 0) break;
                Assert.Contains(query, next);                                                          // the pager keeps the order
                html = await Page(kit, "/" + next, member);
            }
            Assert.Equal(120, all.Count);
            Assert.Equal(120, all.Distinct().Count());                                                 // no row twice, none missed
            Assert.Equal(ascending ? all.Order(StringComparer.Ordinal) : all.OrderDescending(StringComparer.Ordinal), all);
            Assert.DoesNotContain("of the other", string.Concat(all));
        }

        // by state: the open ones first (false before true), still without a repeat or a miss over the pages
        var byState = new List<string>();
        var stateHtml = await Page(kit, "/?sort=state&dir=asc", member);
        var doneSeen = false;
        for (var pages = 0; pages < 5; pages++)
        {
            foreach (var done in Regex.Matches(stateHtml, "<span class=\"badge (ok|accent)\">").Select(m => m.Groups[1].Value == "ok"))
            {
                if (done) doneSeen = true; else Assert.False(doneSeen, "an open entry after a done one");
            }
            byState.AddRange(Titles(stateHtml));
            var next = Next(stateHtml);
            if (next.Length == 0) break;
            stateHtml = await Page(kit, "/" + next, member);
        }
        Assert.Equal(120, byState.Count);
        Assert.Equal(120, byState.Distinct().Count());

        // a key that is no column is the plain list, in the same order as with no query; so is a cursor of another sort
        var plain = Titles(await Page(kit, "/", member));
        foreach (var bad in new[] { "sort=id", "sort=created_at", "sort=title%3Bdrop%20table%20sk_items", "sort=%27%20or%201%3D1%20--", "sort=Title" })
            Assert.Equal(plain, Titles(await Page(kit, "/?" + bad, member)));
        Assert.Equal(50, Titles(await Page(kit, "/?sort=title&after=garbage", member)).Count);        // a cursor that is none starts again
        var titleCursor = Next(await Page(kit, "/?sort=title&dir=asc", member));
        var cursorOfTitle = Regex.Match(titleCursor, "after=([A-Za-z0-9_-]+)").Groups[1].Value;
        Assert.Equal(50, Titles(await Page(kit, "/?sort=state&after=" + cursorOfTitle, member)).Count);   // the cursor of another sort is no cursor
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/?sort=state&dir=asc&after=" + cursorOfTitle, member.Token))).StatusCode);

        // the header cells are plain links in the address of the list (with the search kept), the column in order says so, and the way flips on the second press
        var sorted = await Page(kit, "/?q=Row&sort=title&dir=asc", member);
        Assert.Contains("<th class=\"c-title\" scope=\"col\" aria-sort=\"ascending\"><span class=\"t-hl\"><a class=\"t-sort\" href=\"?q=Row&amp;sort=title&amp;dir=desc\">", sorted);
        Assert.Matches("<th class=\"c-state\" scope=\"col\"><span class=\"t-hl\"><a class=\"t-sort\" href=\"\\?q=Row&amp;sort=state&amp;dir=asc\">", sorted);
    }

    [Fact]
    public async Task The_bulk_form_of_the_explorer_keeps_its_token_and_the_row_menu_is_written_once_with_no_form_of_its_own()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, viewer) = await StartAsync(db);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 6);
        await kit.SeedItemsAsync(viewer.Id, 2);

        var html = await Page(kit, "/", member);
        // the form that holds the chosen rows carries the session's token (SEC-04), and every row's box and every button name it
        Assert.Matches("<form id=\"bulk-id\" method=\"post\" action=\"/items/bulk\" data-dialog><input type=\"hidden\" name=\"_token\" value=\"[^\"]+\"></form>", html);
        Assert.Equal(6, Regex.Matches(html, "name=\"id\" value=\"[0-9a-f-]{36}\" form=\"bulk-id\"").Count);
        // ONE menu for all rows as an inert template, with the id as a mark: no id of a row in it, so a page of 50 rows holds it once (PERF-04)
        Assert.Single(Regex.Matches(html, "<template class=\"t-menu\">"));
        var template = Regex.Match(html, "<template class=\"t-menu\">.*?</template>", RegexOptions.Singleline).Value;
        Assert.Contains("href=\"/items/{id}/edit\"", template);
        Assert.Contains("action=\"/items/{id}/trash\"", template);       // the delete posts (decision 484): the bin and the Undo, no question
        Assert.DoesNotMatch("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", template);
        Assert.Equal(6, Regex.Matches(html, "<span class=\"t-more\"></span>").Count);
        // a person who may not write gets no check box, no bulk form and a menu that only opens the page
        var read = await Page(kit, "/", viewer);
        Assert.DoesNotContain("bulk-id", read);
        Assert.DoesNotContain("/edit", Regex.Match(read, "<template class=\"t-menu\">.*?</template>", RegexOptions.Singleline).Value);
    }

    [Fact]
    public async Task A_row_opens_the_entrys_own_page_with_all_its_facts_and_never_shows_another_persons_entry()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, viewer) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into sk_items (id, user_id, title, note, due) values ('00000000-0000-7000-8000-000000000001', $1, 'Mine <b>', 'A note', '2026-12-24'), ('00000000-0000-7000-8000-000000000002', $2, 'Theirs', 'Secret', null), ('00000000-0000-7000-8000-000000000003', $3, 'Viewer entry', '', null)", member.Id, other.Id, viewer.Id);
        const string mine = "00000000-0000-7000-8000-000000000001", theirs = "00000000-0000-7000-8000-000000000002";

        // the list has no panel: a row is a link to the entry's page (UI-22, decision 486)
        var list = await Page(kit, "/", member);
        Assert.DoesNotContain("data-panel", list);
        Assert.DoesNotContain("side-panel", list);
        Assert.Contains($"href=\"/items/{mine}\"", list);

        // the page: the title encoded, the note, the facts of the old panel with the day it is due, the actions in the top bar (Edit, done, delete)
        var page = await Page(kit, "/items/" + mine, member);
        Assert.Contains("Mine &lt;b&gt;", page);
        Assert.Contains("A note", page);
        Assert.Contains("Due", page);
        Assert.Contains("24 Dec", page);
        Assert.Contains("top-acts", page);
        Assert.Contains($"/items/{mine}/edit", page);
        Assert.Matches($"action=\"/items/{mine}/trash\"[^>]*><input type=\"hidden\" name=\"_token\"", page);       // the delete is a post with the session's token (SEC-04)

        // another person's entry is 404 and says nothing of it (DATA-03)
        var foreign = await kit.Client.SendAsync(kit.Get($"/items/{theirs}", member.Token));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.DoesNotContain("Secret", await foreign.Content.ReadAsStringAsync());

        // a person who may read and not write sees the entry without the buttons that change it
        var readOnly = await Page(kit, "/items/00000000-0000-7000-8000-000000000003", viewer);
        Assert.DoesNotContain("/done", readOnly);
        Assert.DoesNotContain("/trash", readOnly);
        Assert.DoesNotContain("/edit", readOnly);
    }
}
