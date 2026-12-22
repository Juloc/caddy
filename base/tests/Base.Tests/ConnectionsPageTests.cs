using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The connections page (step 6b, 0.x: <c>hubCard()</c> and <c>connectionsCard()</c>), page level, against the small hub of the tests (<see cref="TestHub"/>) and the small AI gateway (<see cref="TestAiHub"/>): who may open it, the empty and the filled page,
/// the step-up for a secret and a key, what is stored encrypted and never written into a page again, an address that is refused at its field, the checks that show their result on the page, the level of the AI and the removal. No script is needed for any of it.
/// The classes under it (the stores, the address checks, the directory) are the 0.x ones and keep their own tests (<see cref="HubSignInTests"/>, <see cref="HubAiTests"/>).
/// </summary>
public class ConnectionsPageTests
{
    private const string Page = "/settings/connections";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required RealPerson Admin;
        public TestHub? Hub;
        public TestAiHub? Ai;

        public static async Task<World> CreateAsync(bool hub = false, bool ai = false)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db);
            var w = new World { Db = db, Kit = kit, Admin = await kit.AddRealPersonAsync("root", "admin") };
            if (hub) w.Hub = await TestHub.StartAsync();
            if (ai) w.Ai = await TestAiHub.StartAsync();
            return w;
        }

        /// <summary>A post of the page's form as the browser sends it: <c>do</c> names the button, the fields are the form's. The Save button of a secret names its purpose and is the confirmation (decision 465), so it is sent unless the call names one itself.</summary>
        public Task<(HttpResponseMessage Response, string Html)> PostAsync(string step, params (string Name, string Value)[] fields)
        {
            var named = fields.Any(f => f.Name == "_confirms");
            var purpose = step switch { "hub-save" => "hub.secret", "ai-save" or "own-save" => "ai.key", _ => null };
            return purpose is null || named ? PostUnpressedAsync(step, fields) : PostUnpressedAsync(step, [.. fields, ("_confirms", purpose)]);
        }

        /// <summary>The same post as a form that does not name the purpose of its secret: no press.</summary>
        public Task<(HttpResponseMessage Response, string Html)> PostUnpressedAsync(string step, params (string Name, string Value)[] fields) =>
            Kit.SendFormAsync(Page, Admin.Who, [("do", step), .. fields]);

        public Task<(HttpResponseMessage Response, string Html)> VisitAsync(string url = Page) => Kit.VisitAsync(url, Admin.Who);

        public Task<string> StoredAsync(string key) => Db.ScalarAsync<string>("select coalesce((select value::text from instance_settings where key = $1), '')", key);

        public string Logs => Kit.Logs.All;

        public async ValueTask DisposeAsync()
        {
            if (Hub is not null) await Hub.DisposeAsync();
            if (Ai is not null) await Ai.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- who ----

    [Fact]
    public async Task Only_whoever_holds_the_permission_of_the_settings_opens_the_page_or_posts_to_it()
    {
        await using var w = await World.CreateAsync();
        var member = await w.Kit.AddPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.VisitAsync(Page, null)).Response.StatusCode);
        foreach (var url in new[] { Page, Page + "/hub/remove", Page + "/ai/remove", Page + "/ai-own/remove" })
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(url, member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync(Page, member, ("do", "hub-save"), ("hub_url", "https://hub.example.test"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync(Page + "/hub/remove", member)).Response.StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
        // the administration (decision 859) has the area for the administrator; a member has no administration at all, and nobody finds the area under the settings
        Assert.Contains("href=\"/settings/connections\"", (await w.Kit.VisitAsync("/administration", w.Admin.Who)).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync("/administration", member)).Response.StatusCode);
        foreach (var who in new[] { w.Admin.Who, member }) Assert.DoesNotContain("href=\"/settings/connections\"", (await w.Kit.VisitAsync("/settings", who)).Html);
        Assert.DoesNotContain("href=\"/administration\"", (await w.Kit.VisitAsync("/settings", member)).Html);
    }

    // ---- the empty page ----

    [Fact]
    public async Task The_empty_page_shows_the_three_cards_the_addresses_to_enter_at_the_hub_and_no_script_of_its_own()
    {
        await using var w = await World.CreateAsync();
        var (response, html) = await w.VisitAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("calls=1, trips=2, statements=2", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        var text = StartAppKit.Plain(html);
        foreach (var part in new[] { "Central sign-in", "Address of the centre", "Client id", "Secret", "Sign-in through the centre", "Check connection", "What to enter at the centre", "Return address", "Address after sign-out",
            "Back-channel logout address", "Roles of this app: admin (Administrator), member (Member), viewer (Viewer)", "Connections", "Not connected. Every AI feature says it is not available.", "App key", "Level of the AI",
            "Calls a day for everybody", "Save level" })
            Assert.Contains(part, text);
        // the three addresses are those of this very server: where the hub sends the browser back, where it sends it after sign-out, and the logout of its server
        foreach (var address in new[] { "http://localhost/api/auth/hub/callback", "http://localhost/", "http://localhost/api/auth/hub/backchannel-logout" })
            Assert.Contains(">" + address + "<", html);
        // every button names its own step and no form has a second "do" (a browser would send both): the first button of each form is Save, which Enter presses
        Assert.DoesNotContain("type=\"hidden\" name=\"do\"", html);
        foreach (var step in new[] { "hub-save", "hub-check", "ai-save", "ai-check", "level-save" }) Assert.Contains($"name=\"do\" value=\"{step}\"", html);
        Assert.Matches("<button[^>]*name=\"do\" value=\"hub-save\".*?name=\"do\" value=\"hub-check\"", html.Replace("\n", " "));
        // the secret and the key are password fields that are never filled; nothing to remove yet
        Assert.Matches("<input[^>]*type=\"password\"[^>]*name=\"hub_secret\"|<input[^>]*name=\"hub_secret\"[^>]*type=\"password\"", html);
        Assert.DoesNotContain("/hub/remove", html);
        Assert.DoesNotContain("/ai/remove", html);
        // nothing needs script: the page has the registration of the worker and the module of the dropdown that improves the two choices (the selects work without it), never an inline script, a handler or a style
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "<script type=\"module\" src=\"/a/[0-9a-f]{16}/(pwa|c/Dock|c/Dropdown|c/Notify|c/Zone)\\.js\"").Count);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "<script").Count);
        Assert.DoesNotMatch(@"\son[a-z]+\s*=|\sstyle\s*=", html);
        // no note about confirming first: a secret is confirmed by the press of its Save button (AUTH-15)
        Assert.DoesNotContain("first confirm that it is you", text);
    }

    // ---- the hub for signing in ----

    [Fact]
    public async Task The_hub_for_signing_in_is_saved_checked_switched_on_and_the_sign_in_page_shows_its_button()
    {
        await using var w = await World.CreateAsync(hub: true);
        // the address and the client id first (the secret is the next step)
        var saved = await w.PostAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal(Page, StartAppKit.Location(saved.Response));
        Assert.Equal("settings.saved", StartAppKit.SetCookie(saved.Response, "startapp_hint").Value);
        Assert.Contains(w.Hub.Url, await w.StoredAsync("hub.url"));
        Assert.DoesNotContain("Sign in with", (await w.Kit.VisitAsync("/sign-in", null)).Html);

        // the switch on needs all three: no secret yet, so it is refused in words (a notice at the top, nothing is switched on)
        var early = await w.PostAsync("hub-save", ("hub_url", w.Hub.Url), ("hub_client_id", TestHub.ClientId), ("hub_enabled", "1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.Response.StatusCode);
        Assert.Contains("Address, client id and secret are still missing.", StartAppKit.Plain(early.Html));
        Assert.Equal("false", await w.StoredAsync("hub.enabled"));

        // the secret and the switch together: stored, switched on, and the button stands on the sign-in page with the name the hub gave itself
        var all = await w.PostAsync("hub-save", ("hub_url", w.Hub.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret), ("hub_enabled", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, all.Response.StatusCode);
        Assert.Equal("true", await w.StoredAsync("hub.enabled"));
        Assert.Contains("Sign in with Test Hub", StartAppKit.Plain((await w.Kit.VisitAsync("/sign-in", null)).Html));

        // the page says the secret is stored, keeps the others, and never writes the secret
        var (_, html) = await w.VisitAsync();
        Assert.Contains("A secret is stored. Leave empty to keep it.", StartAppKit.Plain(html));
        Assert.Contains($"value=\"{w.Hub.Url}\"", html);
        Assert.Contains($"value=\"{TestHub.ClientId}\"", html);
        Assert.DoesNotContain(TestHub.Secret, html);
        Assert.Contains("href=\"/settings/connections/hub/remove\"", html);

        // saving again without a secret keeps the stored one; the sign-in keeps working
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PostAsync("hub-save", ("hub_url", w.Hub.Url), ("hub_client_id", TestHub.ClientId), ("hub_enabled", "1"))).Response.StatusCode);
        Assert.Contains("Sign in with Test Hub", StartAppKit.Plain((await w.Kit.VisitAsync("/sign-in", null)).Html));
        // and a person of the hub signs in with it, through the same pages
        var begin = await w.Kit.Client.SendAsync(w.Kit.Post(HubPaths.Begin, null, null, []), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);                                                    // the page that moves on to the hub
    }

    [Fact]
    public async Task A_secret_is_stored_encrypted_asks_Really_without_the_press_and_is_never_in_a_page_a_log_or_the_history()
    {
        await using var w = await World.CreateAsync(hub: true);
        await w.Db.ExecAsync("update sessions set confirmed_at = null");                        // nothing decides on the sign-in time (AUTH-15)

        // the forms name the purposes of their secrets, so Save is the confirmation (decision 465); no note about confirming first
        var (_, before) = await w.VisitAsync();
        Assert.DoesNotContain("first confirm that it is you", StartAppKit.Plain(before));
        Assert.Contains("name=\"_confirms\" value=\"hub.secret\"", before);
        Assert.Contains("name=\"_confirms\" value=\"ai.key\"", before);

        // a post of a form that does not name the purpose: the same page asks "Really?", no detour, the secret is not stored
        var asked = await w.PostUnpressedAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret), ("hub_enabled", "1"));
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Null(asked.Response.Headers.Location);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.secret'"));

        // the press of the question: the same post runs at once and stores it
        var stored = await w.Kit.PressReallyAsync(w.Admin.Who, asked.Html);
        Assert.Equal(HttpStatusCode.SeeOther, stored.Response.StatusCode);
        Assert.Equal(Page, StartAppKit.Location(stored.Response));

        // encrypted in the table, sealed to a fixed owner; not in any other place of the database; not in a page, not in the log, not in the history
        var cell = await w.StoredAsync("hub.secret");
        Assert.NotEqual("", cell);
        Assert.DoesNotContain(TestHub.Secret, cell);
        Assert.DoesNotContain(TestHub.Secret, await w.Db.ScalarAsync<string>("select string_agg(value::text, ' ') from instance_settings"));
        Assert.DoesNotContain(TestHub.Secret, await w.Db.ScalarAsync<string>("select coalesce(string_agg(coalesce(detail, '') || ' ' || event, ' '), '') from account_audit"));
        Assert.DoesNotContain(TestHub.Secret, w.Logs);
        Assert.DoesNotContain(TestHub.Secret, (await w.VisitAsync()).Html);
        Assert.DoesNotContain(TestHub.Secret, stored.Html);
        var events = string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Contains("hub.settings secret changed", events);

        // a wrong one is refused at its field and keeps what was typed apart from the secret
        var shortOne = await w.PostAsync("hub-save", ("hub_url", w.Hub.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, shortOne.Response.StatusCode);
        Assert.Contains("The secret has 8 to 200 characters.", StartAppKit.Plain(shortOne.Html));
        Assert.Equal(cell, await w.StoredAsync("hub.secret"));                                             // nothing was changed
    }

    [Fact]
    public async Task An_address_or_an_id_that_is_not_safe_is_refused_at_its_field_and_nothing_is_stored()
    {
        await using var w = await World.CreateAsync();
        // the secret travels to this address, so: https, or this machine; no path, no password in the address
        foreach (var bad in new[] { "http://hub.example.test", "ftp://hub.example.test", "https://hub.example.test/path", "https://hub.example.test@attacker.example.test", "javascript:alert(1)", "hub.example.test" })
        {
            var r = await w.PostAsync("hub-save", ("hub_url", bad), ("hub_client_id", "app"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.Response.StatusCode);
            var text = StartAppKit.Plain(r.Html);
            Assert.Contains("The address must start with https:// (http only for this machine) and have no path.", text);
            Assert.Matches("class=\"field invalid\"", r.Html);
            Assert.Contains("aria-invalid=\"true\"", r.Html);
        }
        var id = await w.PostAsync("hub-save", ("hub_url", "https://hub.example.test"), ("hub_client_id", "bad id!"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, id.Response.StatusCode);
        Assert.Contains("The client id has 1 to 100 characters", StartAppKit.Plain(id.Html));
        Assert.Contains("value=\"bad id!\"", id.Html);                                                      // what was typed stays
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
        // this machine over http is fine
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PostAsync("hub-save", ("hub_url", "http://127.0.0.1:9"), ("hub_client_id", "app"))).Response.StatusCode);

        // the AI's addresses: the public one like the sign-in's, the inner one https or inside the own network; a key of the wrong shape
        foreach (var bad in new[] { "http://hub.example.test", "https://hub.example.test/path", "ftp://x" })
            Assert.Contains("The address must start with https://", StartAppKit.Plain((await w.PostAsync("ai-save", ("ai_url", bad))).Html));
        var inner = await w.PostAsync("ai-save", ("ai_url", "https://hub.example.test"), ("ai_inner_url", "http://hub.example.test"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inner.Response.StatusCode);
        Assert.Contains("The inner address is https, or http inside your own network", StartAppKit.Plain(inner.Html));
        var key = await w.PostAsync("ai-save", ("ai_url", "https://hub.example.test"), ("ai_key", "has space in it"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, key.Response.StatusCode);
        Assert.Contains("The key has 8 to 300 characters, without spaces.", StartAppKit.Plain(key.Html));
        Assert.DoesNotContain("has space in it", key.Html);                                                 // a key is never written back, even a wrong one
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'hub.api%' or key like 'hub.inner%' or key like 'hub.app%'"));
    }

    [Fact]
    public async Task Check_reads_the_hub_shows_its_name_on_the_page_and_says_in_words_when_it_cannot()
    {
        await using var w = await World.CreateAsync(hub: true);
        // nothing saved yet: the check says so in words
        var none = await w.PostAsync("hub-check");
        Assert.Equal(HttpStatusCode.OK, none.Response.StatusCode);
        Assert.Contains("Enter the address of the centre and save first.", StartAppKit.Plain(none.Html));

        await w.PostAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret));
        var ok = await w.PostAsync("hub-check");
        Assert.Equal(HttpStatusCode.OK, ok.Response.StatusCode);                                            // the answer is the page itself, nothing is redirected
        Assert.Contains("Connected to Test Hub.", StartAppKit.Plain(ok.Html));
        Assert.Contains("\"Test Hub\"", await w.StoredAsync("hub.name"));

        // a hub that names another issuer is not accepted; a hub that is away is said in words and health says degraded
        w.Hub.ReportedIssuer = "http://127.0.0.1:1";
        Assert.Contains("The description of the centre does not fit", StartAppKit.Plain((await w.PostAsync("hub-check")).Html));
        w.Hub.ReportedIssuer = null;
        await w.Hub.StopAsync();
        var away = await w.PostAsync("hub-check");
        Assert.Contains("The centre cannot be reached. The own form still works.", StartAppKit.Plain(away.Html));
        var health = JsonDocument.Parse(await (await w.Kit.Client.GetAsync("/api/health", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("degraded", health.RootElement.GetProperty("status").GetString());
        Assert.DoesNotContain("Exception", away.Html);
    }

    [Fact]
    public async Task Removing_the_hub_asks_first_deletes_address_id_and_secret_and_takes_the_button_away()
    {
        await using var w = await World.CreateAsync(hub: true);
        await w.PostAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret), ("hub_enabled", "1"));
        Assert.Contains("Sign in with", (await w.Kit.VisitAsync("/sign-in", null)).Html);

        var question = await w.VisitAsync(Page + "/hub/remove");
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("People who sign in only through the centre cannot get in afterwards.", StartAppKit.Plain(question.Html));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.secret'"));    // a visit changes nothing

        var done = await w.Kit.SendFormAsync(Page + "/hub/remove", w.Admin.Who);
        Assert.Equal(Page, StartAppKit.Location(done.Response));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'hub.%'"));
        Assert.DoesNotContain("Sign in with", (await w.Kit.VisitAsync("/sign-in", null)).Html);
        Assert.Contains("hub.settings removed", string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));
    }

    // ---- the hub for the AI ----

    [Fact]
    public async Task The_ai_connection_is_saved_with_its_key_encrypted_the_key_forgotten_when_an_address_changes_and_removable()
    {
        await using var w = await World.CreateAsync(ai: true);
        var state = async () => StartAppKit.Plain((await w.VisitAsync()).Html);

        // the address alone: the AI stays off until a key comes, and the page says so
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PostAsync("ai-save", ("ai_url", w.Ai!.Url))).Response.StatusCode);
        Assert.Contains("The address is set; the key of this app is still missing.", await state());
        // the key with the address (fresh proof): stored encrypted, never shown
        var keyed = await w.PostAsync("ai-save", ("ai_url", w.Ai.Url), ("ai_key", TestAiHub.Key));
        Assert.Equal(HttpStatusCode.SeeOther, keyed.Response.StatusCode);
        Assert.Contains("Set up for 127.0.0.1.", await state());
        var cell = await w.StoredAsync("hub.app_key");
        Assert.NotEqual("", cell);
        Assert.DoesNotContain(TestAiHub.Key, cell);
        var page = (await w.VisitAsync()).Html;
        Assert.DoesNotContain(TestAiHub.Key, page);
        Assert.Contains("A key is stored. Leave empty to keep it.", StartAppKit.Plain(page));
        Assert.DoesNotContain(TestAiHub.Key, w.Logs);
        Assert.DoesNotContain(TestAiHub.Key, await w.Db.ScalarAsync<string>("select coalesce(string_agg(coalesce(detail, ''), ' '), '') from account_audit"));

        // saving the same address again keeps the key; another address forgets it, so it never travels to an address it was not given for
        await w.PostAsync("ai-save", ("ai_url", w.Ai.Url));
        Assert.Equal(cell, await w.StoredAsync("hub.app_key"));
        await w.PostAsync("ai-save", ("ai_url", w.Ai.Url), ("ai_inner_url", "http://127.0.0.1:1"));
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Contains("The address is set; the key of this app is still missing.", await state());
        Assert.Contains("hub.connection address, key forgotten", string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));

        // a key needs an address first
        await w.Kit.SendFormAsync(Page + "/ai/remove", w.Admin.Who);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'hub.api%' or key like 'hub.inner%' or key like 'hub.app%'"));
        Assert.Contains("Not connected.", await state());
        var noAddress = await w.PostAsync("ai-save", ("ai_key", TestAiHub.Key));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noAddress.Response.StatusCode);                       // the address is the first field
    }

    [Fact]
    public async Task The_AI_at_its_own_address_is_a_card_of_its_own_its_removal_leaves_the_hubs_connection_and_the_switch_off_forgets_it()
    {
        await using var w = await World.CreateAsync(ai: true);
        var plain = async () => StartAppKit.Plain((await w.VisitAsync()).Html);
        var html = (await w.VisitAsync()).Html;
        Assert.Contains("name=\"do\" value=\"own-save\"", html);
        Assert.Contains("name=\"do\" value=\"own-check\"", html);
        Assert.Contains("Off. The AI uses the connection above.", StartAppKit.Plain(html));
        Assert.DoesNotContain("/ai-own/remove", html);
        // the hub's connection first, then the AI's own beside it
        await w.PostAsync("ai-save", ("ai_url", w.Ai!.Url), ("ai_key", TestAiHub.Key));
        var own = await w.PostAsync("own-save", ("ai_own", "1"), ("own_url", w.Ai.Url), ("own_key", TestAiHub.Key));
        Assert.Equal(HttpStatusCode.SeeOther, own.Response.StatusCode);
        var shown = await plain();
        Assert.Contains("Set up for 127.0.0.1.", shown);
        Assert.Contains("/ai-own/remove", (await w.VisitAsync()).Html);
        Assert.NotEqual("", await w.StoredAsync("ai.app_key"));
        Assert.DoesNotContain(TestAiHub.Key, await w.StoredAsync("ai.app_key"));
        Assert.DoesNotContain(TestAiHub.Key, (await w.VisitAsync()).Html);
        // a key without the press asks "Really?" on the same page and nothing of it is stored; the address alone needs none
        var keyBefore = await w.StoredAsync("ai.app_key");
        var keyAsked = await w.PostUnpressedAsync("own-save", ("ai_own", "1"), ("own_url", w.Ai.Url), ("own_key", TestAiHub.Key + "x"));
        Assert.True(StartAppKit.IsReally(keyAsked.Response, keyAsked.Html));
        Assert.Equal(keyBefore, await w.StoredAsync("ai.app_key"));
        Assert.Equal(Page, StartAppKit.Location((await w.PostAsync("own-save", ("ai_own", "1"), ("own_url", w.Ai.Url))).Response));
        // a bad address stands at its own field and stores nothing new
        var bad = await w.PostAsync("own-save", ("ai_own", "1"), ("own_url", "http://ai.example.test"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Response.StatusCode);
        // the remove question removes only the AI's own connection
        var asked = await w.Kit.VisitAsync(Page + "/ai-own/remove", w.Admin.Who);
        Assert.Equal(HttpStatusCode.OK, asked.Response.StatusCode);
        await w.Kit.SendFormAsync(Page + "/ai-own/remove", w.Admin.Who);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%url' or key = 'ai.app_key'"));
        Assert.Equal(2, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key in ('hub.api_url', 'hub.app_key')"));
        // the switch off forgets it as well; the hub's stays
        await w.PostAsync("own-save", ("ai_own", "1"), ("own_url", w.Ai.Url), ("own_key", TestAiHub.Key));
        await w.PostAsync("own-save", ("own_url", w.Ai.Url));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%url' or key = 'ai.app_key'"));
        Assert.Equal(2, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key in ('hub.api_url', 'hub.app_key')"));
    }

    [Fact]
    public async Task Saving_the_own_address_with_the_switch_off_says_so_and_stores_nothing()
    {
        await using var w = await World.CreateAsync(ai: true);
        var off = await w.PostAsync("own-save", ("own_url", w.Ai!.Url));                                      // no ai_own: the switch is off
        Assert.Equal(HttpStatusCode.UnprocessableEntity, off.Response.StatusCode);
        Assert.Contains("the switch", StartAppKit.Plain(off.Html));
        Assert.Contains(w.Ai.Url, off.Html);                                                                    // what was typed is still there
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%url'"));
    }

    [Fact]
    public async Task The_press_of_Really_saves_a_secret_and_a_key_without_typing_them_again()
    {
        await using var w = await World.CreateAsync(hub: true, ai: true);
        // the secret of the hub: the post without the press asks "Really?" on the same page, nothing of the secret is stored yet
        var asked = await w.PostUnpressedAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret), ("hub_enabled", "1"));
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.secret'"));
        // the person presses the one button and nothing more: the same post runs again with the fields of the question and stores the secret
        var done = await w.Kit.PressReallyAsync(w.Admin.Who, asked.Html);
        Assert.Equal(Page, StartAppKit.Location(done.Response));
        Assert.Equal("settings.saved", StartAppKit.SetCookie(done.Response, "startapp_hint").Value);
        Assert.NotEqual("", await w.StoredAsync("hub.secret"));
        Assert.DoesNotContain(TestHub.Secret, await w.StoredAsync("hub.secret"));
        Assert.DoesNotContain(TestHub.Secret, w.Logs);
        Assert.Contains("hub.settings secret changed", string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));

        // the key of the AI the same way
        var key = await w.PostUnpressedAsync("ai-save", ("ai_url", w.Ai!.Url), ("ai_key", TestAiHub.Key));
        Assert.True(StartAppKit.IsReally(key.Response, key.Html));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.app_key'"));
        var keyDone = await w.Kit.PressReallyAsync(w.Admin.Who, key.Html);
        Assert.Equal(Page, StartAppKit.Location(keyDone.Response));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.app_key'"));
        Assert.DoesNotContain(TestAiHub.Key, await w.StoredAsync("hub.app_key"));
        Assert.DoesNotContain(TestAiHub.Key, w.Logs);
    }

    [Fact]
    public async Task The_save_button_of_the_hub_the_ai_and_the_own_ai_is_the_confirmation_one_press_stores_the_secret_without_a_question()
    {
        await using var w = await World.CreateAsync(hub: true, ai: true);
        var hub = await w.PostAsync("hub-save", ("hub_url", w.Hub!.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret), ("_confirms", "hub.secret"));
        Assert.Equal(Page, StartAppKit.Location(hub.Response));                                                // no question, no detour
        Assert.False(StartAppKit.IsReally(hub.Response, hub.Html));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.secret'"));
        var ai = await w.PostAsync("ai-save", ("ai_url", w.Ai!.Url), ("ai_key", TestAiHub.Key), ("_confirms", "ai.key"));
        Assert.Equal(Page, StartAppKit.Location(ai.Response));
        Assert.NotEqual("", await w.StoredAsync("hub.app_key"));
        var own = await w.PostAsync("own-save", ("ai_own", "1"), ("own_url", w.Ai.Url), ("own_key", TestAiHub.Key), ("_confirms", "ai.key"));
        Assert.Equal(Page, StartAppKit.Location(own.Response));
        Assert.NotEqual("", await w.StoredAsync("ai.app_key"));
        // a secret posted with the purpose of ANOTHER step is not confirmed: the page asks "Really?" and the stored secret stays
        var secret = await w.StoredAsync("hub.secret");
        var wrong = await w.PostAsync("hub-save", ("hub_url", w.Hub.Url), ("hub_client_id", TestHub.ClientId), ("hub_secret", TestHub.Secret + "x"), ("_confirms", "ai.key"));
        Assert.True(StartAppKit.IsReally(wrong.Response, wrong.Html));
        Assert.Equal(secret, await w.StoredAsync("hub.secret"));
    }

    [Fact]
    public async Task A_key_asks_Really_too_and_the_address_alone_does_not()
    {
        await using var w = await World.CreateAsync(ai: true);
        var addressOnly = await w.PostUnpressedAsync("ai-save", ("ai_url", w.Ai!.Url));
        Assert.Equal(Page, StartAppKit.Location(addressOnly.Response));                                        // no question: nothing here is a secret
        var asked = await w.PostUnpressedAsync("ai-save", ("ai_url", w.Ai.Url), ("ai_key", TestAiHub.Key));
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Null(asked.Response.Headers.Location);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'hub.app_key'"));
    }

    [Fact]
    public async Task Check_lists_the_models_of_the_hub_in_the_choice_and_the_level_is_saved_with_its_rules()
    {
        await using var w = await World.CreateAsync(ai: true);
        await w.PostAsync("ai-save", ("ai_url", w.Ai!.Url), ("ai_key", TestAiHub.Key));
        // before a check only "default" is in the choice; the page makes no call to the hub of its own
        var before = (await w.VisitAsync()).Html;
        Assert.DoesNotContain("example/fast", before);
        Assert.Equal(0, w.Ai.ModelCalls);

        var checkedPage = await w.PostAsync("ai-check");
        Assert.Equal(HttpStatusCode.OK, checkedPage.Response.StatusCode);
        var text = StartAppKit.Plain(checkedPage.Html);
        Assert.Contains("Connected to 127.0.0.1.", text);
        Assert.Equal(1, w.Ai.ModelCalls);
        foreach (var model in new[] { "value=\"example/fast\"", "value=\"example/deep\"", "value=\"local/small\"" }) Assert.Contains(model, checkedPage.Html);
        Assert.Contains("Fast · default", text);                                                             // the hub's own default is marked
        Assert.DoesNotContain("not a model id", checkedPage.Html);                                           // a model that is no id is left out
        Assert.Contains("Not available right now: other", text);                                             // a provider that is away is said quietly, never as an error
        Assert.DoesNotContain("not a provider", checkedPage.Html);

        // the level: model, effort, the cap, the pseudonym switch
        var saved = await w.PostAsync("level-save", ("ai_model", "example/deep"), ("ai_effort", "high"), ("ai_cap", "25"), ("ai_person_header", "1"));
        Assert.Equal(Page, StartAppKit.Location(saved.Response));
        Assert.Equal("\"example/deep\"", await w.StoredAsync("ai.model"));
        Assert.Equal("\"high\"", await w.StoredAsync("ai.effort"));
        Assert.Equal("25", await w.StoredAsync("ai.daily_calls_cap"));
        Assert.Equal("", await w.StoredAsync("ai.person_header"));                                           // on is the default: the switch on takes the setting away
        await w.PostAsync("level-save", ("ai_model", "example/deep"), ("ai_effort", "high"), ("ai_cap", "25"));
        Assert.Equal("false", await w.StoredAsync("ai.person_header"));                                       // off is stored
        var shown = (await w.VisitAsync()).Html;
        Assert.Contains("<option value=\"example/deep\" selected", shown);                                    // the stored model is in the choice before any check
        Assert.Contains("<option value=\"high\" selected", shown);
        Assert.Contains("value=\"25\"", shown);

        // the default of the hub and of the model and an empty cap take the settings away
        await w.PostAsync("level-save", ("ai_model", "default"), ("ai_effort", ""), ("ai_cap", ""), ("ai_person_header", "1"));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%'"));

        // a cap that is not a whole number of 1 to 1000 stands at its field in words; a made-up model changes nothing
        foreach (var bad in new[] { "0", "1001", "ten", "-1", "2.5" })
        {
            var r = await w.PostAsync("level-save", ("ai_model", "default"), ("ai_cap", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.Response.StatusCode);
            Assert.Contains("A whole number from 1 to 1000.", StartAppKit.Plain(r.Html));
        }
        var made = await w.PostAsync("level-save", ("ai_model", "not a model!"), ("ai_effort", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, made.Response.StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%'"));
    }

    [Fact]
    public async Task A_check_that_the_hub_refuses_or_cannot_answer_is_said_in_words_and_a_form_that_names_no_step_fails()
    {
        await using var w = await World.CreateAsync(ai: true);
        Assert.Contains("The AI is off.", StartAppKit.Plain((await w.PostAsync("ai-check")).Html));            // no connection yet: the AI's own words
        await w.PostAsync("ai-save", ("ai_url", w.Ai!.Url), ("ai_key", TestAiHub.Key));
        w.Ai.ModelsAnswer = _ => TestAiHub.Error(401, "invalid_key");
        Assert.Contains("The AI is not available now. Please try again later.", StartAppKit.Plain((await w.PostAsync("ai-check")).Html));
        w.Ai.ModelsAnswer = _ => Microsoft.AspNetCore.Http.Results.Text("not json", "application/json");
        Assert.Contains("The AI did not give a usable answer.", StartAppKit.Plain((await w.PostAsync("ai-check")).Html));
        Assert.DoesNotContain(TestAiHub.HubMessage, (await w.PostAsync("ai-check")).Html);                       // what the hub writes never reaches the person
        await w.Ai.StopAsync();
        Assert.Contains("The AI is not available now.", StartAppKit.Plain((await w.PostAsync("ai-check")).Html));
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Kit.SendFormAsync(Page, w.Admin.Who, ("do", "something-else"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Kit.SendFormAsync(Page, w.Admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task The_forms_of_the_page_keep_the_rules_of_a_post_the_origin_and_the_form_token()
    {
        await using var w = await World.CreateAsync();
        var fields = new[] { new KeyValuePair<string, string>("do", "hub-save"), new("hub_url", "https://hub.example.test") };
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(w.Kit.Post(Page, w.Admin.Who, null, fields), TestContext.Current.CancellationToken)).StatusCode);                  // no token
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(w.Kit.Post(Page, w.Admin.Who, w.Admin.Who.FormToken, fields, origin: "https://evil.example"), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(w.Kit.Post(Page + "/hub/remove", w.Admin.Who, null, []), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
    }
}
