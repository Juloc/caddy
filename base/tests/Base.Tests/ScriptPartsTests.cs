using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// Step 5 of 1.0: script only where a view is live or the browser lacks a control. The part that arrives later (its endpoint, its guard, its counts), the deferred markup, the head that links exactly the
/// files a page used, and the bulk delete of the start app. What only a browser can show (the dropdown's keys, the row click, choosing rows, the failed part) is walked by tools/walkthrough.cs.
/// </summary>
public partial class ScriptPartsTests
{
    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Other, TestPerson Viewer)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member", "en"), await kit.AddPersonAsync("Test Other", "member", "en"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"));
    }

    private static HttpRequestMessage Loader(StartAppKit kit, string url, TestPerson? who)
    {
        var request = kit.Get(url, who?.Token);
        request.Headers.Add("X-Base-Part", "1");
        request.Headers.Add("Accept", "text/html");
        return request;
    }

    private static HttpRequestMessage Browser(StartAppKit kit, string url, TestPerson? who)
    {
        var request = kit.Get(url, who?.Token);
        request.Headers.Add("Accept", "text/html,application/xhtml+xml");
        return request;
    }

    private static Task<HttpResponseMessage> Send(StartAppKit kit, string url, TestPerson who, params (string Name, string Value)[] fields) =>
        kit.Client.SendAsync(kit.Post(url, who, who.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))));

    // ---- the part's endpoint ----

    [Fact]
    public async Task A_part_needs_a_session_and_its_permission_like_a_page_and_a_loader_never_gets_a_page_of_errors()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, viewer) = await StartAsync(db);
        await using var _ = kit;
        var guest = await kit.AddPersonAsync("Test Guest", "guest");              // a role the app's table does not know has no permission at all

        // the loader without a session: a status and one plain line, never a redirect to the sign-in page and never an HTML page
        var none = await kit.Client.SendAsync(Loader(kit, "/items/counts", null));
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal("text/plain", none.Content.Headers.ContentType!.MediaType);
        Assert.DoesNotContain("<", await none.Content.ReadAsStringAsync());
        var denied = await kit.Client.SendAsync(Loader(kit, "/items/counts", guest));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("<", await denied.Content.ReadAsStringAsync());
        // a person who opened the address gets the usual answers of a page
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(Browser(kit, "/items/counts", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Browser(kit, "/items/counts", guest))).StatusCode);

        // a viewer holds items.read, so the part is theirs too
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Loader(kit, "/items/counts", viewer))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Loader(kit, "/items/counts", member))).StatusCode);
        // only a get: the part takes no post
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send(kit, "/items/counts", member)).StatusCode);
    }

    [Fact]
    public async Task A_part_is_its_component_alone_counts_the_caller_trip_plus_its_own_and_reports_its_time_and_budget()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into sk_items (id, user_id, title, done) select gen_random_uuid(), $1, 'Row ' || g, g <= 2 from generate_series(1, 7) g", member.Id);
        await db.ExecAsync("insert into sk_items (id, user_id, title, done) select gen_random_uuid(), $1, 'Row ' || g, true from generate_series(1, 4) g", other.Id);

        var response = await kit.Client.SendAsync(Loader(kit, "/items/counts", member));
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        // the component alone: no head, no shell, no frame; only the person's own numbers (5 open, 2 done, 7 all)
        Assert.StartsWith("<div class=\"trio\"", html);
        foreach (var unwanted in new[] { "<html", "<head", "<body", "shell", "<script", "<link" }) Assert.DoesNotContain(unwanted, html);
        Assert.Matches(@"<b>5</b><span>Open", html);
        Assert.Matches(@"<b>2</b><span>Done", html);
        Assert.Matches(@"<b>7</b><span>All", html);
        // a part costs the caller trip plus its own: one call, two trips, two statements (the page's own request is not asked again)
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(response));
        var timing = response.Headers.GetValues("Server-Timing").Single();
        foreach (var step in new[] { "shell;dur=", "data;dur=", "render;dur=", "total;dur=" }) Assert.Contains(step, timing);
        // the budget the part declares: the counts of a page, and 100 ms instead of 30
        Assert.Equal("calls=3, trips=3, kb=100, ms=100", response.Headers.GetValues("X-Base-Budget").Single());
        // an account without entries sees zeros, not an error
        var nobody = await kit.AddPersonAsync("Test Nobody", "member", "en");
        Assert.Matches(@"<b>0</b>", await (await kit.Client.SendAsync(Loader(kit, "/items/counts", nobody))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_part_asked_for_directly_in_a_browser_is_a_small_whole_page_with_the_shell_and_the_same_counts()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 5);

        var response = await kit.Client.SendAsync(Browser(kit, "/items/counts", member));
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<html", html);
        Assert.Contains("<div class=\"shell\">", html);                                       // the shell around the part: it works as a link without script
        Assert.Contains("class=\"trio\"", html);
        Assert.Contains("<title>", html);
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(response));
        Assert.Equal("calls=3, trips=3, kb=100, ms=100", response.Headers.GetValues("X-Base-Budget").Single());
        Assert.Equal(4, Regex.Matches(html, "<script").Count);                                  // the notifications (Notify.js),  a part with no scripted element needs none but the registration of the worker (step 6a) and the report of the device's zone
        Assert.Contains("/pwa.js\"", html);
        Assert.Contains("/c/Zone.js\"", html);
    }

    // ---- Deferred ----

    private static string RenderDeferred(Deferred d, PageUses? uses = null)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("deferred.failed", "Could not load."), ("deferred.retry", "Try again"), ("deferred.open", "Show it"), ("deferred.needs_script", "Needs script")), null, null, uses);
        d.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_deferred_skeleton_has_a_fixed_height_from_the_allowed_steps_only_and_a_plain_link_without_script()
    {
        var uses = new PageUses();
        var html = RenderDeferred(new Deferred("/items/counts", 80, 120), uses);
        Assert.StartsWith("<b-deferred data-src=\"/items/counts\" data-icons=\"", html);          // the file of the icons, for the mark of a failure (decision 810)
        Assert.Contains("\" data-failed=\"Could not load.\" data-retry=\"Try again\">", html);
        Assert.Contains("class=\"deferred-box dh-80 dhp-120\"", html);
        Assert.Contains("<noscript><div class=\"deferred-hold dh-80 dhp-120\"><p class=\"deferred-note\">Needs script</p><a class=\"deferred-link\" href=\"/items/counts\">Show it</a></div></noscript>", html);   // without script: a quiet card of the same heights with one line and the plain link
        Assert.Equal(["c/Deferred.js"], uses.Files);
        Assert.DoesNotContain("style=", html);                                                 // the height is a class, an inline style is forbidden (SEC-02)
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+=", html);
        // the same height on a phone needs no second class
        Assert.DoesNotContain("dhp-", RenderDeferred(new Deferred("/x", 80, 80)));
        Assert.DoesNotContain("dhp-", RenderDeferred(new Deferred("/x", 80)));

        // only 40, 80, ... 3200 (a part taller than a screen has a skeleton as tall, with a class of the stylesheet for each step)
        foreach (var good in new[] { 40, 80, 400, 800, 840, 2400, 3200 }) Assert.True(Deferred.IsHeight(good), good.ToString());
        foreach (var bad in new[] { 0, 20, 41, 100, 799, 3240, 3200 + 1, -40 }) Assert.False(Deferred.IsHeight(bad), bad.ToString());
        foreach (var bad in new[] { 0, 100, 3240 }) Assert.Throws<ArgumentOutOfRangeException>(() => RenderDeferred(new Deferred("/x", bad)));
        Assert.Throws<ArgumentOutOfRangeException>(() => RenderDeferred(new Deferred("/x", 80, 90)));
        // every height the component allows has its class in the stylesheet, for the wide and for the phone
        var css = Repo.KitCss();
        for (var px = Deferred.Min; px <= Deferred.Max; px += Deferred.Step) { Assert.Contains($".dh-{px} {{ height: {px}px; }}", css); Assert.Contains($".dhp-{px} {{ height: {px}px; }}", css); }
        // an address with a scheme that is not allowed cannot be written
        Assert.Throws<ArgumentException>(() => RenderDeferred(new Deferred("javascript:alert(1)", 80)));
    }

    [Fact]
    public async Task Every_height_class_the_markup_can_use_exists_in_the_stylesheet_and_no_other()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var page = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", member.Token)));
        var css = await kit.Client.GetStringAsync(Regex.Match(page, "href=\"(/a/[0-9a-f]{16}/kit\\.css)\"").Groups[1].Value);
        var defined = Regex.Matches(css, @"\.(dh|dhp)-(\d+) \{ height: (\d+)px; \}").Select(m => (m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))).ToList();
        Assert.All(defined, d => Assert.Equal(d.Item2, d.Item3));
        for (var px = Deferred.Min; px <= Deferred.Max; px += Deferred.Step)
        {
            Assert.Contains(("dh", px, px), defined);
            Assert.Contains(("dhp", px, px), defined);
        }
        Assert.Equal(2 * (Deferred.Max / Deferred.Step), defined.Count);
        // and the page used one of them
        Assert.Matches(@"class=""deferred-box dh-80""", page);
    }

    // ---- the head ----

    [Fact]
    public async Task A_page_links_exactly_the_files_its_parts_used_and_a_page_without_a_scripted_part_has_no_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 3);
        var id = await db.ScalarAsync<Guid>("select id from sk_items limit 1");

        static string[] Scripts(string html) => [.. Regex.Matches(html, "<script type=\"module\" src=\"/a/[0-9a-f]{16}/([^\"]+)\"[^>]*></script>").Select(m => m.Groups[1].Value)];
        static string[] Styles(string html) => [.. Regex.Matches(html, "<link rel=\"stylesheet\" href=\"/a/[0-9a-f]{16}/([^\"]+)\">").Select(m => m.Groups[1].Value)];

        // the list: a deferred part, an explorer table whose rows are links, open a menu (Menu.js) and a dialog over the page (DialogHost.js) and can be chosen; its own file beside it (ItemsPage.css)
        var list = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", member.Token)));
        Assert.Equal(["c/ActionPill.js", "c/BottomSheet.js", "c/DatePicker.js", "c/Deferred.js", "c/DialogHost.js", "c/Dock.js", "c/Dropdown.js", "c/FilterBar.js", "c/LiveRegion.js", "c/Menu.js", "c/Notify.js", "c/Table.js", "c/Zone.js", "pwa.js"], Scripts(list).Order(StringComparer.Ordinal));         // pwa.js registers the worker of the installable app (step 6a): the one script a page has beyond its parts
        Assert.Equal(["tokens.css", "kit.css", "c/Button.css", "c/Profile.css", "c/TopBar.css", "c/Dock.css", "app.css", "p/ItemsPage.css"], Styles(list));       // base, the parts the page shows (the top bar, the dock: the layer parts wins whatever the order), the app, the page itself
        // the settings: the dropdown and the colour choice (swatches.css and Color.css are styles)
        var settings = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/settings/appearance", member.Token)));       // the look is the area "Appearance" (decision 422)
        Assert.Equal(["c/Color.js", "c/Dock.js", "c/Dropdown.js", "c/Notify.js", "c/Zone.js", "pwa.js"], Scripts(settings).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("p/ItemsPage", settings);                                              // another page's own file is not linked
        // pages whose parts need no script ship none but the registration of the worker (the app is installable, step 6a)
        foreach (var url in new[] { "/items/new", $"/items/{id}", $"/items/{id}/edit", "/about" })
        {
            var html = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, member.Token)));
            var dialog = url != "/about" && !url.EndsWith(id.ToString());          // a dialog page links the kit's file for Escape (DIALOG-01, decision 371)
            var drop = url == $"/items/{id}";          // the entry's page has the attachments, and so the drop zone's file
            var date = dialog;          // the form of an entry has the due date, and so the date picker's file
            Assert.Equal(dialog ? ["c/DatePicker.js", "c/DialogHost.js", "c/Dock.js", "c/Notify.js", "c/Zone.js", "kit.js", "pwa.js"] : drop ? ["c/ActionPill.js", "c/DialogHost.js", "c/Dock.js", "c/FileDrop.js", "c/Notify.js", "c/Zone.js", "pwa.js"] : ["c/Dock.js", "c/Notify.js", "c/Zone.js", "pwa.js"], Scripts(html).Order(StringComparer.Ordinal));                                      // the report of the device's zone: every page of a person on "as this device"
            Assert.Equal(date ? 7 : drop ? 7 : 4, Regex.Matches(html, "<script").Count);
            Assert.DoesNotContain("c/Deferred", html);
        }
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/kit\.js"")", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/sign-in", null))));      // the door has the kit's file for the eye (1.3.1) and no script of its own
        // a viewer's list has the deferred part and the row links, but no choosing of rows
        var viewerList = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", (await kit.AddPersonAsync("Test Viewer 2", "viewer", "en")).Token)));
        Assert.DoesNotContain("has-select", viewerList);

        // every file the head names is served, as written, and immutable
        foreach (var file in Scripts(list).Concat(Scripts(settings)).Concat(Styles(list)))
        {
            var url = Regex.Match(list + settings, "(?:src|href)=\"(/a/[0-9a-f]{16}/" + Regex.Escape(file) + ")\"").Groups[1].Value;
            var answer = await kit.Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Contains("immutable", answer.Headers.CacheControl!.ToString());
            Assert.Equal(file.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/css", answer.Content.Headers.ContentType!.MediaType);
        }
        // a module imports the shared helper by the address of that helper's own bytes (the server writes it at start), and that address answers
        var module = await kit.Client.GetStringAsync(Regex.Match(list, "src=\"(/a/[0-9a-f]{16}/c/Deferred\\.js)\"").Groups[1].Value);
        var helper = Regex.Match(module, "from '(/a/[0-9a-f]{16}/c/dom\\.js)'").Groups[1].Value;
        Assert.NotEmpty(helper);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync(helper)).StatusCode);
    }

    [Fact]
    public async Task A_part_that_names_a_file_the_build_does_not_have_stops_at_the_head_and_not_in_the_browser()
    {
        var uses = new PageUses();
        uses.Add("c/Nothing.js");
        var assets = new Assets(typeof(Page).Assembly);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var ex = Assert.Throws<InvalidOperationException>(() => PageDocument.WriteHead(new Html(buffer, HtmlWriterTests.Texts(("t", "T"))), "t", null, null, HtmlWriterTests.Texts(("t", "T")), null, assets, uses));
        Assert.Contains("c/Nothing.js", ex.Message);
        await Task.CompletedTask;
    }

    // ---- the table markup ----

    [Fact]
    public void A_table_with_choosing_has_a_check_box_per_row_in_one_form_beside_it_and_the_actions_as_submit_buttons()
    {
        var rows = new[] { Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222") };
        var table = new Table<Guid>(rows, [new("t.title", static (ref Html h, Guid id) => h.Text("Row")) { Link = static (ref Html h, Guid id) => h.SetUrl(Attr.Href, "/items/", id) }], "t.empty")
        {
            Selection = new TableSelection<Guid>("/items/bulk", "id", static (ref Html h, Guid id) => h.SetValue(Attr.Value, id), new BulkAction("t.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)),
        };
        var uses = new PageUses();
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("t.title", "Title"), ("t.empty", "None"), ("t.delete", "Delete"), ("table.select", "Select"), ("table.select_row", "Select this row"), ("table.selected", "{n} selected"),
            ("table.done", "Done"), ("table.clear", "Clear"), ("table.select_all", "All"), ("table.actions", "Actions")), "tok", null, uses);
        table.Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);

        Assert.StartsWith("<form method=\"post\" action=\"/items/bulk\" id=\"bulk-id\"", html.Replace("<form id=\"bulk-id\" method=\"post\" action=\"/items/bulk\"", "<form method=\"post\" action=\"/items/bulk\" id=\"bulk-id\""));
        Assert.Contains("name=\"_token\" value=\"tok\"", html);                                 // the token of the session is in the form beside the table
        Assert.Contains("<b-table class=\"panel table-panel rowlink has-select\"", html);        // the panel itself is the custom element: nothing is wrapped
        Assert.Equal(2, Regex.Matches(html, "<input class=\"t-check\" type=\"checkbox\" name=\"id\" value=\"[0-9a-f-]{36}\" form=\"bulk-id\"").Count);
        Assert.Contains("<button class=\"btn ghost dgo\" type=\"submit\" form=\"bulk-id\" name=\"do\" value=\"delete\">", html);   // the action, a plain submit button
        Assert.Contains("data-selected=\"{n} selected\"", html);                                // the words of the script come from the server
        Assert.Contains("<button class=\"btn cmp ghost\" type=\"button\" aria-pressed=\"false\" data-select>Select</button>", html);
        Assert.Equal(["c/Table.js"], uses.Files);
        // no inline style, handler or script
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_table_without_links_or_choosing_stays_a_plain_panel_and_asks_for_no_file()
    {
        var uses = new PageUses();
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("t.title", "Title"), ("t.empty", "None")), null, null, uses);
        new Table<int>([1], [new("t.title", static (ref Html h, int n) => h.Number(n))], "t.empty").Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.StartsWith("<div class=\"panel table-panel\">", html);
        Assert.Empty(uses.Files);
    }

    // ---- the bulk delete of the start app ----

    [Fact]
    public async Task Choosing_entries_asks_first_as_a_page_and_deleting_takes_only_the_persons_own_rows_in_one_transaction()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, other, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into sk_items (id, user_id, title) select gen_random_uuid(), $1, 'Mine ' || g from generate_series(1, 5) g", member.Id);
        await db.ExecAsync("insert into sk_items (id, user_id, title) select gen_random_uuid(), $1, 'Theirs ' || g from generate_series(1, 3) g", other.Id);
        var mine = await db.Data.QueryAsync("select id from sk_items where user_id = $1 order by title", r => r.GetGuid(0), TestContext.Current.CancellationToken, member.Id);
        var theirs = await db.Data.QueryAsync("select id from sk_items where user_id = $1 order by title", r => r.GetGuid(0), TestContext.Current.CancellationToken, other.Id);

        // the list offers it: a check box per row, in a form beside the table, and the delete action
        var list = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", member.Token)));
        Assert.Equal(5, Regex.Matches(list, "name=\"id\" value=\"[0-9a-f-]{36}\" form=\"bulk-id\"").Count);
        Assert.Contains("action=\"/items/bulk\"", list);
        Assert.Contains("name=\"do\" value=\"delete\"", list);

        // step 1: the question, as a page. Nothing is deleted yet. Two of mine, one of another person's, one repeated, one that is no id.
        var asked = await Send(kit, "/items/bulk", member, ("do", "delete"), ("id", mine[0].ToString()), ("id", mine[1].ToString()), ("id", theirs[0].ToString()), ("id", mine[1].ToString()), ("id", "not-an-id"));
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        var question = await asked.Content.ReadAsStringAsync();
        Assert.Contains("Delete 3 entries for good?", question);                          // what was sent, valid and once each; it says nothing of whose they are
        Assert.Contains("name=\"confirm\" value=\"1\"", question);
        Assert.Contains($"name=\"id\" value=\"{mine[0]}\"", question);
        Assert.DoesNotContain("not-an-id", question);
        Assert.Equal(8, await db.ScalarAsync<long>("select count(*) from sk_items"));
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(asked));       // the caller, then the titles it names

        // step 2: confirmed. ONE call, ONE write transaction (the check of the session, the statement, the commit); only the person's own two go
        var done = await Send(kit, "/items/bulk", member, ("confirm", "1"), ("id", mine[0].ToString()), ("id", mine[1].ToString()), ("id", theirs[0].ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("/", done.Headers.Location!.OriginalString);
        Assert.Equal("calls=1, trips=1, statements=1, wtrips=3, wstatements=2", StartAppKit.Numbers(done));
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", other.Id));       // another person's id changed nothing

        // only another person's ids: the same answer, and nothing changes. It is no error that tells what exists.
        var foreign = await Send(kit, "/items/bulk", member, ("confirm", "1"), ("id", theirs[1].ToString()), ("id", theirs[2].ToString()), ("id", Guid.NewGuid().ToString()));
        Assert.Equal(done.StatusCode, foreign.StatusCode);
        Assert.Equal(done.Headers.Location, foreign.Headers.Location);
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", other.Id));

        // nothing chosen, or an action that is none: back to the list, nothing happens
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, "/items/bulk", member, ("do", "delete"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, "/items/bulk", member, ("do", "explode"), ("id", mine[2].ToString()))).StatusCode);
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));
        // too many at once is refused before anything is asked of the database
        var tooMany = await Send(kit, "/items/bulk", member, [.. new[] { ("confirm", "1") }, .. Enumerable.Range(0, DeleteItemsLimit + 1).Select(_ => ("id", Guid.NewGuid().ToString()))]);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);                  // an input that is none (no field of a form to show again): a failure of the request
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));
    }

    private const int DeleteItemsLimit = StartApp.Items.DeleteItems.Most;

    [Fact]
    public async Task A_viewer_is_refused_the_bulk_delete_and_a_post_needs_the_origin_and_the_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, viewer) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into sk_items (id, user_id, title) values (gen_random_uuid(), $1, 'Viewer entry')", viewer.Id);
        var mine = await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", viewer.Id);

        // a viewer holds items.read only: refused before anything is read, both steps
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(kit, "/items/bulk", viewer, ("do", "delete"), ("id", mine.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(kit, "/items/bulk", viewer, ("confirm", "1"), ("id", mine.ToString()))).StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items"));
        // no session, a foreign origin and a missing token are refused too (SEC-04); the page takes no get
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(kit.Post("/items/bulk", null, null, [new("confirm", "1")]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/bulk", member, member.FormToken, [new("confirm", "1")], origin: "https://elsewhere.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/bulk", member, null, [new("confirm", "1")]))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(kit.Get("/items/bulk", member.Token))).StatusCode);
    }
}
