using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The budgets of a page, by count (the gate of CI): service calls, trips to the database, statements and size, with 10 000 made-up rows behind
/// the list. Milliseconds are measured by scripts/measure.sh, never asserted here: a count is the same on every machine and every run.
/// </summary>
public partial class PageBudgetTests
{
    [GeneratedRegex(@"calls=(\d+), trips=(\d+), statements=(\d+), bytes=(\d+)")]
    private static partial Regex Counts();

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Viewer)> StartAsync(TestDb db, int items = 10_000)
    {
        var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");
        await kit.SeedItemsAsync(member.Id, items);
        return (kit, member, viewer);
    }

    [Fact]
    public async Task The_list_page_keeps_its_budgets_with_10000_rows()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db);
        await using var _ = kit;
        var client = kit.Client;

        var response = await client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        var m = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
        Assert.True(m.Success, "X-Base-Counts is missing or malformed");
        Assert.Equal("calls=1, trips=2, statements=2", $"calls={m.Groups[1]}, trips={m.Groups[2]}, statements={m.Groups[3]}");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(html), int.Parse(m.Groups[4].Value));
        Assert.InRange(int.Parse(m.Groups[4].Value), 1, 100_000);
        Assert.Contains("dur=", response.Headers.GetValues("Server-Timing").Single());
        foreach (var part in new[] { "shell;dur=", "data;dur=", "render;dur=", "total;dur=" }) Assert.Contains(part, response.Headers.GetValues("Server-Timing").Single());

        // 50 rows and a way to the next ones; the person's language is German
        Assert.Equal(50, Regex.Matches(html, "<tr class=\"t-row\"[ >]").Count); // 50 rows (and the head row, which has no class)
        Assert.Matches("href=\"\\?after=[A-Za-z0-9_-]+\"", html);
        Assert.Contains("lang=\"de\"", html);
        Assert.Matches("Item &lt;[0-9]+&gt; &amp; more", html);      // a title is encoded (the list shows no note any more, as the 0.x list did not)
        Assert.DoesNotContain("Item <", html);

        // no script, no inline style, no handler (SEC-02, PAGE-01 of the design)
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/)", html);        // a script is a module file under the build id, never inline (the list has a deferred part and a table with script)
        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);

        // the next page costs the same
        var next = Regex.Match(html, "href=\"(\\?after=[A-Za-z0-9_-]+)\"").Groups[1].Value;
        var second = await client.SendAsync(kit.Get("/" + next, member.Token));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.StartsWith("calls=1, trips=2, statements=2, ", second.Headers.GetValues("X-Base-Counts").Single());
        Assert.Equal(50, Regex.Matches(await second.Content.ReadAsStringAsync(), "<tr class=\"t-row\"[ >]").Count);
    }

    [Fact]
    public async Task No_session_goes_to_sign_in_and_a_role_without_the_permission_is_403()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db, items: 10);
        await using var _ = kit;
        var client = kit.Client;
        var guest = await kit.AddPersonAsync("Test Guest", "guest");              // a role the app's table does not know has no permission at all

        Assert.Equal(HttpStatusCode.SeeOther, (await client.SendAsync(kit.Get("/", null))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await client.SendAsync(kit.Get("/", "no-such-session"))).StatusCode);
        var denied = await client.SendAsync(kit.Get("/", guest.Token));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("<table", await denied.Content.ReadAsStringAsync());
        // a viewer may read the list but sees no form
        var viewerPage = await (await client.SendAsync(kit.Get("/", viewer.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Nothing on the list yet.", viewerPage);         // the viewer's own list is empty (the items belong to the member)
        Assert.DoesNotContain("/items/new", viewerPage);      // no form and no link of a new entry (the forms left are the sign-out and the preferences of the person menu, and the search, which asks)
    }

    [Fact]
    public async Task Files_live_under_the_build_id_for_good_and_another_id_is_404()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db);
        await using var _ = kit;
        var client = kit.Client;

        var html = await (await client.SendAsync(kit.Get("/", member.Token))).Content.ReadAsStringAsync();
        var css = Regex.Match(html, "href=\"(/a/([0-9a-f]{16})/tokens\\.css)\"");
        Assert.True(css.Success, "the head links the stylesheet under the build id");
        var file = await client.GetAsync(css.Groups[1].Value);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Contains("immutable", file.Headers.CacheControl!.ToString());
        Assert.Equal("text/css", file.Content.Headers.ContentType!.MediaType);
        Assert.Contains("--", await file.Content.ReadAsStringAsync());

        var br = new HttpRequestMessage(HttpMethod.Get, css.Groups[1].Value);
        br.Headers.Add("Accept-Encoding", "br");
        var compressed = await client.SendAsync(br);
        Assert.Equal("br", compressed.Content.Headers.ContentEncoding.Single());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/a/0000000000000000/tokens.css")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/a/{css.Groups[2].Value}/nothing.css")).StatusCode);
    }

    [Fact]
    public async Task The_read_source_refuses_a_write()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _) = await StartAsync(db, items: 1);
        await using var _ = kit;
        var sources = (DataSources)kit.App.Services.GetService(typeof(DataSources))!;
        var ex = await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => sources.Read.ExecAsync("insert into sk_items (id, user_id, title) values (gen_random_uuid(), gen_random_uuid(), 'x')", CancellationToken.None));
        Assert.Equal("25006", ex.SqlState); // read_only_sql_transaction
    }

    [Fact]
    public async Task A_post_is_one_service_call_one_read_trip_and_one_write_transaction_of_three_trips()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, items: 10);
        await using var _ = kit;

        var post = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("Buy milk", "two litres")));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        // the read side: the caller statement is the only trip. The write side: the check of the session (AUTH-12) with BEGIN in the same send,
        // the insert, COMMIT: BEGIN (and the reset of the pooled connection) travel with the first command, so they are not trips of their own (decision 159).
        Assert.Equal("calls=1, trips=1, statements=1, wtrips=3, wstatements=2", StartAppKit.Numbers(post));

        // an invalid input is refused before any transaction: no write trip at all; the page of the form is shown again for the answer (it reads nothing of its own, so no call and no trip beyond the caller)
        var invalid = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("calls=0, trips=1, statements=1, wtrips=0, wstatements=0", StartAppKit.Numbers(invalid));

        // and the page itself still costs what it did, with the new row in it
        var page = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(page));
        Assert.Contains("Buy milk", await page.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Every page of the start app, asked once with 10 000 made-up rows behind the list, keeps the default budgets (calls at most 3, trips at most 3, HTML at most 100 kB), and the exact counts are the ones written here:
    /// a page that starts asking in a loop, or grows by one small service at a time, is red here. The shell around each page reads nothing, so a page that reads one thing is two trips: the caller and the page's batch.
    /// </summary>
    [Fact]
    public async Task Every_page_of_the_start_app_keeps_the_default_budgets_with_10000_rows_and_these_exact_counts()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;
        var id = await db.ScalarAsync<Guid>("select id from sk_items limit 1");

        var asked = new List<(string Name, string Counts)>();
        async Task Get(string url)
        {
            var response = await kit.Client.SendAsync(kit.Get(url, member.Token));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var m = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            Assert.InRange(int.Parse(m.Groups[1].Value), 0, 3);                       // service calls
            Assert.InRange(int.Parse(m.Groups[2].Value), 0, 3);                       // trips
            Assert.InRange(int.Parse(m.Groups[4].Value), 1, 100_000);                 // bytes
            Assert.True(StartAppKit.ForeignWork(response) is null, url + ": " + StartAppKit.ForeignWork(response));       // no connection of its own behind an Execute service (PERF-02)
            asked.Add(("GET " + url, StartAppKit.Numbers(response)));
        }
        foreach (var url in new[] { "/", "/?q=Item&open=1", "/?after=garbage&open=0", "/items/new", $"/items/{id}", $"/items/{id}/edit", "/settings", "/settings/list", "/about", "/items/counts", "/ask", "/settings/ai", "/overview", "/items/import", "/items/import?done=3" }) await Get(url);

        async Task Post(string url, params (string, string)[] fields)
        {
            var response = await kit.Client.SendAsync(kit.Post(url, member, member.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));
            Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
            asked.Add(("POST " + url, StartAppKit.Numbers(response)));
        }
        await Post("/items/new", ("title", "New"), ("note", ""));
        await Post("/items/import", ("step", "2"), ("lines", "One\nTwo"), ("keep", "0"), ("keep", "1"));
        await Post($"/items/{id}/edit", ("title", "Changed"), ("note", "x"));
        await Post($"/items/{id}/done", ("done", "1"), ("next", "/"));
        await Post("/settings/appearance", ("scheme", "dark"), ("lang", "en"), ("accent", "#1e6fd9"), ("accent_custom", "#888888"), ("accent_custom_was", "#888888"));       // the base's card posts to the base's own address (step 6a)
        await Post("/settings/appearance", ("scheme", "dark"), ("lang", "en"), ("accent", ""), ("accent_custom", "#888888"), ("accent_custom_was", "#888888"));       // the app's colour: the setting goes away
        await Post("/settings/list", ("hideDone", "1"));                                                                                                                  // the app's own card
        await Post("/preferences", ("scheme", "light"), ("next", "/"));
        await Post($"/items/{id}/trash");

        var table = asked.Select(a => $"{a.Name.Replace(id.ToString(), "ID")} => {a.Counts}").ToArray();
        TestContext.Current.SendDiagnosticMessage(string.Join("\n", table));
        const string Read = "calls=1, trips=2, statements=2, wtrips=0, wstatements=0";          // the caller, then the page's one batch
        const string Nothing = "calls=0, trips=1, statements=1, wtrips=0, wstatements=0";        // a page that reads nothing of its own: the caller only
        const string Ai = "calls=1, trips=2, statements=4, wtrips=0, wstatements=0";             // the AI state: the hub's rows, the person's two settings and the calls of today in ONE batch (1.0 step 7d: a real read), after the caller
        const string Write = "calls=1, trips=1, statements=1, wtrips=3, wstatements=2";          // the check of the session, the statement, the commit (BEGIN travels with the first)
        string[] expected =
        [
            "GET / => " + Read, "GET /?q=Item&open=1 => " + Read, "GET /?after=garbage&open=0 => " + Read, "GET /items/new => " + Nothing,
            "GET /items/ID => calls=2, trips=3, statements=5, wtrips=0, wstatements=0", "GET /items/ID/edit => " + Read, "GET /settings => " + Nothing, "GET /settings/list => calls=1, trips=2, statements=2, wtrips=0, wstatements=0", "GET /about => " + Nothing, "GET /items/counts => " + Read, "GET /ask => " + Ai, "GET /settings/ai => " + Ai, "GET /overview => calls=2, trips=3, statements=3, wtrips=0, wstatements=0", "GET /items/import => " + Nothing, "GET /items/import?done=3 => " + Nothing,           // the settings page: the AI card's state (one batch, one trip); the list setting is the page of its own area (one trip). The part: the caller, then its one statement (the list page itself keeps its two trips: the counting moved here)
            "POST /items/new => " + Write, "POST /items/import => " + Write, "POST /items/ID/edit => " + Write, "POST /items/ID/done => " + Write,
            "POST /settings/appearance => " + Write, "POST /settings/appearance => calls=1, trips=1, statements=1, wtrips=4, wstatements=3", "POST /settings/list => " + Write, "POST /preferences => " + Write, "POST /items/ID/trash => " + Write,
        ];
        Assert.Equal(expected, table);
    }

    /// <summary>
    /// The pages of the base itself (step 6a): the account, the people, the invitation and the settings, asked once with made-up rows in bulk (300 people), keep the budget each declares (the default of 3 calls, 3 trips and
    /// 100 kB, the account too, since its three reads travel as one batch) and these exact counts. The services that hash a password are Execute and cost a call and no trip; those that own their connections (the confirm page, the invitation link) are counted too since 1.0.2 and their pages declare a budget.
    /// </summary>
    [Fact]
    public async Task Every_page_of_the_base_keeps_its_budget_with_300_people_and_these_exact_counts()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var kit = await StartAppKit.StartAsync(db);
        await using var _ = kit;
        var admin = await kit.AddRealPersonAsync("root", "admin");
        await kit.AddPersonAsync("mia", "member");
        await db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) select gen_random_uuid(), 'person' || g, '', '', true, array['member'], 'active' from generate_series(1, 300) g");
        var someone = await db.ScalarAsync<Guid>("select id from users where name = 'person7'");
        var invited = (await kit.Accounts.People.CreateAsync(await kit.Accounts.WhoAsync(admin.Token), "ivy", "member", TestAccounts.Ip)).Value;
        var deviceId = await db.ScalarAsync<Guid>("select id from sessions where user_id = $1", admin.Id);
        var tokenId = Guid.NewGuid();
        await db.ExecAsync("insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at) select $1, id, 'laptop', 'made-up-hash', true, now(), id, now() + interval '30 days' from users where name = 'root'", tokenId);

        var asked = new List<(string Name, string Counts, string Budget)>();
        async Task Get(string url, TestPerson? who, HttpStatusCode expect = HttpStatusCode.OK)
        {
            var response = await kit.Client.SendAsync(kit.Get(url, who?.Token));
            Assert.True(response.StatusCode == expect, $"{url} answered {(int)response.StatusCode}");
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Regex.Match(response.Headers.GetValues("X-Base-Budget").Single(), @"calls=(\d+), trips=(\d+), kb=(\d+)");
            Assert.InRange(int.Parse(counts.Groups[1].Value), 0, int.Parse(budget.Groups[1].Value));      // service calls
            Assert.InRange(int.Parse(counts.Groups[2].Value), 0, int.Parse(budget.Groups[2].Value));      // trips
            Assert.InRange(int.Parse(counts.Groups[4].Value), 1, int.Parse(budget.Groups[3].Value) * 1000);   // bytes
            Assert.True(StartAppKit.ForeignWork(response) is null, url + ": " + StartAppKit.ForeignWork(response));      // no connection of its own behind an Execute service, unless the page declares why (PERF-02)
            asked.Add(("GET " + url, StartAppKit.Numbers(response), $"calls={budget.Groups[1]}, trips={budget.Groups[2]}, kb={budget.Groups[3]}"));
        }
        foreach (var url in new[]
        {
            "/account", "/account/password", "/account/authenticator", $"/account/devices/{deviceId}/end", "/account/devices/end-others",
            "/people", "/people/new", $"/people/{someone}", $"/people/{invited.Person.Id}/invite", $"/people/{someone}/role", $"/people/{someone}/block", $"/people/{someone}/unblock", $"/people/{someone}/delete", $"/people/{someone}/history",
            "/settings/appearance", "/settings/installation", "/settings/connections", "/settings/connections/hub/remove", "/settings/connections/ai/remove", "/settings/ai",
            "/settings/access-tokens", "/settings/access-tokens/new", $"/settings/access-tokens/{tokenId}/revoke",
            "/settings/ai-tools", "/settings/ai-tools/set_item_done", "/settings/ai-activity",
        }) await Get(url, admin.Who);
        await Get($"/invite/{invited.Invite.Token}", null);
        await Get("/invite/a-link-that-leads-nowhere", null, HttpStatusCode.NotFound);               // the card of a dead link: a 404 that costs the same

        var table = asked.Select(a => $"{a.Name.Replace(deviceId.ToString(), "DEVICE").Replace(someone.ToString(), "PERSON").Replace(invited.Person.Id.ToString(), "IVY").Replace(invited.Invite.Token, "TOKEN").Replace(tokenId.ToString(), "ACCESS")} => {a.Counts} [{a.Budget}]").ToArray();
        TestContext.Current.SendDiagnosticMessage(string.Join("\n", table));
        const string Default = "[calls=3, trips=3, kb=100]";
        string[] expected =
        [
            "GET /account => calls=2, trips=3, statements=10, wtrips=0, wstatements=0 " + Default,                                    // the files' space (an app that offers files: its own batch of the settings and the sum) and one page read: the recovery codes left, the devices, the history, the passkeys, whether the account is local and the devices of the phone push in ONE batch (the caller is the other trip)
            "GET /account/password => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,                          // the caller, and one read: whether the person has a password (the form changes it or adds the first, decision 788)
            "GET /account/authenticator => calls=0, trips=1, statements=1, wtrips=0, wstatements=0 [calls=3, trips=16, kb=100]",
            "GET /account/devices/DEVICE/end => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /account/devices/end-others => calls=0, trips=1, statements=1, wtrips=0, wstatements=0 " + Default,
            "GET /people => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,                                     // one page of the list with the open invitations in ONE statement, whatever the number of people
            "GET /people/new => calls=1, trips=1, statements=1, wtrips=0, wstatements=0 [calls=3, trips=7, kb=100]",                                 // the roles are in memory: a call, no trip
            "GET /people/PERSON => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /people/IVY/invite => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 [calls=3, trips=7, kb=100]",
            "GET /people/PERSON/role => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 [calls=3, trips=4, kb=100]",                          // one page read: the person and the roles of the app (in memory)
            "GET /people/PERSON/block => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /people/PERSON/unblock => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /people/PERSON/delete => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /people/PERSON/history => calls=1, trips=2, statements=3, wtrips=0, wstatements=0 " + Default,                     // one page read: the person and their history in ONE batch
            "GET /settings/appearance => calls=0, trips=1, statements=1, wtrips=0, wstatements=0 " + Default,
            "GET /settings/installation => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /settings/connections => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 [calls=3, trips=5, kb=100]",                       // the settings of the two hubs: one read of the instance's rows on the request's connection (1.0 step 7d), the connections made from them in memory
            "GET /settings/connections/hub/remove => calls=0, trips=1, statements=1, wtrips=0, wstatements=0 " + Default,           // a question reads nothing
            "GET /settings/connections/ai/remove => calls=0, trips=1, statements=1, wtrips=0, wstatements=0 " + Default,
            "GET /settings/ai => calls=1, trips=2, statements=4, wtrips=0, wstatements=0 " + Default,                              // the AI state: one batch of three statements
            "GET /settings/access-tokens => calls=1, trips=2, statements=3, wtrips=0, wstatements=0 " + Default,                  // the tokens and the people a token can be made for: ONE batch of two statements (the caller is the other trip)
            "GET /settings/access-tokens/new => calls=1, trips=2, statements=3, wtrips=0, wstatements=0 " + Default,
            "GET /settings/access-tokens/ACCESS/revoke => calls=1, trips=2, statements=3, wtrips=0, wstatements=0 " + Default,
            "GET /settings/ai-tools => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,                        // the person's freed tools: ONE statement (the tools themselves are in memory)
            "GET /settings/ai-tools/set_item_done => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 " + Default,
            "GET /settings/ai-activity => calls=1, trips=2, statements=4, wtrips=0, wstatements=0 " + Default,                      // the person's own calls, the changes of the AI and the undo state of each call: three statements in ONE trip
            "GET /invite/TOKEN => calls=1, trips=2, statements=2, wtrips=0, wstatements=0 [calls=3, trips=14, kb=100]",                              // public: no session, so no caller to read; the check of the link is an Execute service whose logic owns its connections (counted since 1.0.2)
            "GET /invite/a-link-that-leads-nowhere => calls=1, trips=1, statements=1, wtrips=0, wstatements=0 [calls=3, trips=14, kb=100]",
        ];
        Assert.Equal(expected, table);
    }
}
