using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Core;
using Base.Service;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The people pages of 1.0 (step 6a, SEC-03, AUTH-10, AUTH-11, AUTH-12): the list, the invitation, the role, block, delete and the history, all through plain forms without script, on the skeleton with a real database. The page-level mirror of
/// what <c>PeopleTests</c> asserts over the logic and the JSON API. Throwaway values only.
/// </summary>
public class PeoplePageTests
{
    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db, Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null)
    {
        var kit = await StartAppKit.StartAsync(db, options: options);
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    [Fact]
    public async Task Every_page_and_every_post_of_the_people_needs_the_permission_a_member_gets_403_on_each()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("mia", "member");
        var viewer = await kit.AddPersonAsync("vic", "viewer");
        var anna = (await kit.Accounts.People.CreateAsync(await kit.Accounts.WhoAsync(admin.Token), "anna", "member", TestAccounts.Ip)).Value.Person;

        string[] pages = ["/people", "/people/new", $"/people/{anna.Id}", $"/people/{anna.Id}/invite", $"/people/{anna.Id}/role", $"/people/{anna.Id}/block", $"/people/{anna.Id}/unblock", $"/people/{anna.Id}/delete", $"/people/{anna.Id}/history"];
        foreach (var url in pages)
        {
            Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync(url, admin.Who)).Response.StatusCode);
            foreach (var who in new[] { member, viewer })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, who)).Response.StatusCode);
                // a post is refused before the form is looked at (the pages that only show something take none: 405 for the administrator)
                if (!url.EndsWith("/history", StringComparison.Ordinal) && url != "/people" && url != $"/people/{anna.Id}")
                    Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendFormAsync(url, who, ("name", "evil"), ("role", "admin"))).Response.StatusCode);
            }
            Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync(url, null)).Response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.SendFormAsync("/people", admin.Who)).Response.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where name = 'evil'"));
        // nothing was made or changed by the refused posts
        Assert.Equal(["admin"], await db.Data.QueryAsync("select roles[1] from users where name = 'root'", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Equal(["member"], await db.Data.QueryAsync("select roles[1] from users where name = 'anna'", r => r.GetString(0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_role_of_the_app_may_hold_the_permission_of_the_base_without_being_admin()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db, o => o with
        {
            Roles =
            [
                new(Roles.Admin, new Localized("Administrator")),
                new("member", new Localized("Member"), ["items.read", "items.write", BasePermissions.People]),
                new("viewer", new Localized("Viewer"), ["items.read"]),
            ],
        });
        await using var _ = kit;
        var member = await kit.AddPersonAsync("mia", "member");
        var viewer = await kit.AddPersonAsync("vic", "viewer");

        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/people", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/people", viewer)).Response.StatusCode);
        // the permission of the people is not the permission of the installation
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/settings/installation", member)).Response.StatusCode);
        // "People" is an area of the settings for whoever holds the permission, and only for them; never a place of the app's menu (decision 774)
        Assert.Contains("href=\"/people\"", (await kit.VisitAsync("/administration", member)).Html);          // an area of the administration (decision 859), not of the settings
        Assert.DoesNotContain("href=\"/people\"", (await kit.VisitAsync("/settings", member)).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/administration", viewer)).Response.StatusCode);
        Assert.DoesNotContain("href=\"/people\"", (await kit.VisitAsync("/", member)).Html);
    }

    [Fact]
    public async Task The_list_shows_the_people_with_role_state_and_where_they_come_from_and_people_is_an_area_of_the_settings_not_a_place()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        await kit.AddPersonAsync("mia", "member");
        await kit.Accounts.People.CreateAsync(await kit.Accounts.WhoAsync(admin.Token), "ines", "viewer", TestAccounts.Ip);

        var (response, html) = await kit.VisitAsync("/people", admin.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("calls=1, trips=2, statements=2", Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        Assert.Equal(3, Regex.Matches(html, "<tr class=\"t-row\">").Count);
        var text = StartAppKit.Plain(html);
        foreach (var part in new[] { "root", "mia", "ines", "Administrator", "Member", "Viewer", "Active", "Invited", "This installation" })
            Assert.Contains(part, text);
        Assert.Matches("href=\"/people/[0-9a-f-]{36}\"", html);
        Assert.Contains("href=\"/people/new\"", html);
        // the menu: People is an area of the settings beside Installation (decision 774), shown in the settings' side menu on its own page; the app's menu has no People
        Assert.Contains("<a class=\"nav-item nav-area\" href=\"/people\" data-nav=\"/people\" aria-current=\"page\">", html);
        Assert.Contains("href=\"/settings/installation\"", html);
        var ad2 = await kit.AddPersonAsync("ad2", "admin");
        var settingsMenu = (await kit.VisitAsync("/administration", ad2)).Html;
        Assert.Contains("href=\"/settings/installation\"", settingsMenu);
        Assert.Contains("href=\"/people\"", settingsMenu);
        var home = (await kit.VisitAsync("/", ad2)).Html;
        Assert.DoesNotContain("href=\"/people\"", home);
        Assert.Contains("<a class=\"nav-item person-row\" href=\"/notifications\"", home);
        Assert.DoesNotContain("data-nav=\"/account\"", home);
        var memberMenu = (await kit.VisitAsync("/", await kit.AddPersonAsync("mo", "member"))).Html;
        Assert.DoesNotContain("href=\"/people\"", memberMenu);
        Assert.DoesNotContain("href=\"/settings/installation\"", memberMenu);
        Assert.Contains("<a class=\"nav-item person-row\" href=\"/notifications\"", memberMenu);
    }

    [Fact]
    public async Task Adding_a_person_shows_the_link_once_and_makes_an_invited_person_with_the_chosen_role()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        // problems stand at their fields, and nothing is made
        var taken = await kit.SendFormAsync("/people/new", admin.Who, ("name", "root"), ("role", "member"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.Response.StatusCode);
        Assert.Contains("This name is taken.", taken.Html);
        Assert.Contains("1 to 32 characters", (await kit.SendFormAsync("/people/new", admin.Who, ("name", "Not Valid!"), ("role", "member"))).Html);
        Assert.Contains("This role does not exist.", (await kit.SendFormAsync("/people/new", admin.Who, ("name", "anna"), ("role", "root"))).Html);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users"));

        // the answer to the post is the page that shows the link, with the token in its path
        var made = await kit.SendFormAsync("/people/new", admin.Who, ("name", "Anna"), ("role", "viewer"));
        Assert.Equal(HttpStatusCode.OK, made.Response.StatusCode);
        Assert.Equal("no-store", made.Response.Headers.CacheControl?.ToString());
        var token = StartAppKit.InviteTokenOf(made.Html);
        Assert.NotNull(token);
        Assert.Equal(43, token!.Length);                                                               // 256 random bits, URL-safe
        Assert.Contains($"<code class=\"secret link-box\" aria-label=\"Invitation link\">http://localhost/invite/{token}</code>", made.Html);
        Assert.Contains("It works once and until", StartAppKit.Plain(made.Html));
        var anna = await db.Data.QueryAsync("select state || ' ' || roles[1] from users where name = 'anna'", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(["invited viewer"], anna);
        // only its hash is stored
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from invites where token_hash = $1", token));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from invites where token_hash = $1", SessionTokens.Hash(token)));

        // never again: not on the list, not on the person's page, not on a visit of the form
        foreach (var url in new[] { "/people", "/people/new", $"/people/{await db.ScalarAsync<Guid>("select id from users where name = 'anna'")}" })
            Assert.DoesNotContain(token, (await kit.VisitAsync(url, admin.Who)).Html);
        // the history of the person names the administrator and holds no token
        var history = await kit.VisitAsync($"/people/{await db.ScalarAsync<Guid>("select id from users where name = 'anna'")}/history", admin.Who);
        Assert.Contains("Person invited", StartAppKit.Plain(history.Html));
        Assert.DoesNotContain(token, history.Html);
    }

    [Fact]
    public async Task Inviting_again_kills_the_old_link_and_shows_the_new_one_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var first = (await kit.SendFormAsync("/people/new", admin.Who, ("name", "anna"), ("role", "member"))).Html;
        var oldToken = StartAppKit.InviteTokenOf(first)!;
        var id = await db.ScalarAsync<Guid>("select id from users where name = 'anna'");

        var question = await kit.VisitAsync($"/people/{id}/invite", admin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Null(StartAppKit.InviteTokenOf(question.Html));                                           // a visit makes nothing
        var again = await kit.SendFormAsync($"/people/{id}/invite", admin.Who);
        Assert.Equal(HttpStatusCode.OK, again.Response.StatusCode);
        var newToken = StartAppKit.InviteTokenOf(again.Html)!;
        Assert.NotEqual(oldToken, newToken);
        Assert.False((await kit.Accounts.People.CheckInviteAsync(oldToken, TestAccounts.Ip)).Ok);
        Assert.True((await kit.Accounts.People.CheckInviteAsync(newToken, TestAccounts.Ip)).Ok);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from invites where user_id = $1", id));
        // a person who has finished the setup has no link to renew
        var mia = await kit.AddPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await kit.SendFormAsync($"/people/{mia.Id}/invite", admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task A_role_change_applies_at_once_and_a_role_that_does_not_exist_is_refused()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/items/new", mia)).Response.StatusCode);          // a member may write

        Assert.Contains("This role does not exist.", (await kit.SendFormAsync($"/people/{mia.Id}/role", admin.Who, ("role", "root"))).Html);
        var saved = await kit.SendFormAsync($"/people/{mia.Id}/role", admin.Who, ("role", "viewer"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal($"/people/{mia.Id}", StartAppKit.Location(saved.Response));
        // the open session of the person sees it on the next request
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/items/new", mia)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/", mia)).Response.StatusCode);
        Assert.Contains("Role changed", StartAppKit.Plain((await kit.VisitAsync($"/people/{mia.Id}/history", admin.Who)).Html));
    }

    [Fact]
    public async Task The_role_of_a_person_of_the_hub_is_not_changed_here_and_the_list_says_where_they_come_from()
    {
        // 0.x: the role comes from the hub at every sign-in, so nobody here can overrule it (HubSignInTests.The_role_comes_from_the_hub_at_every_sign_in_and_cannot_be_set_here)
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var anna = await kit.AddPersonAsync("anna", "member");
        await db.ExecAsync("update users set hub_sub = 'sub-anna' where id = $1", anna.Id);

        var refused = await kit.SendFormAsync($"/people/{anna.Id}/role", admin.Who, ("role", "viewer"));
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Response.StatusCode);
        Assert.Contains("The role of this person comes from the central sign-in.", StartAppKit.Plain(refused.Html));
        Assert.Equal(["member"], await db.Data.QueryAsync("select roles[1] from users where name = 'anna'", r => r.GetString(0), TestContext.Current.CancellationToken));
        // the list says where the person comes from
        Assert.Contains("Central sign-in", StartAppKit.Plain((await kit.VisitAsync("/people", admin.Who)).Html));
    }

    [Fact]
    public async Task A_delete_with_the_press_runs_at_once_and_one_without_asks_Really_and_deletes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var anna = await kit.AddPersonAsync("anna", "member");
        var asked = await kit.SendFormAsync($"/people/{anna.Id}/delete", admin.Who);
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", anna.Id));
        var pressed = await kit.PressReallyAsync(admin.Who, asked.Html);
        Assert.Equal("/people", StartAppKit.Location(pressed.Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", anna.Id));
        Assert.Equal("/people", StartAppKit.Location((await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, (StepUpRule.ButtonField, "people.delete"))).Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
    }

    [Fact]
    public async Task The_last_administrator_cannot_be_demoted_blocked_or_deleted_and_nobody_acts_on_themselves()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        var demote = await kit.SendFormAsync($"/people/{admin.Id}/role", admin.Who, ("role", "member"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, demote.Response.StatusCode);
        Assert.Contains("The last administrator cannot lose the role, be blocked or be deleted.", StartAppKit.Plain(demote.Html));
        var block = await kit.SendFormAsync($"/people/{admin.Id}/block", admin.Who);
        Assert.Contains("You cannot do this to yourself.", StartAppKit.Plain(block.Html));
        var delete = await kit.SendFormAsync($"/people/{admin.Id}/delete", admin.Who, (StepUpRule.ButtonField, "people.delete"));
        Assert.Contains("You cannot do this to yourself.", StartAppKit.Plain(delete.Html));
        Assert.Equal(["admin"], await db.Data.QueryAsync("select roles[1] from users where name = 'root'", r => r.GetString(0), TestContext.Current.CancellationToken));

        // the actions that would be refused are not even offered on the person's own page
        var own = (await kit.VisitAsync($"/people/{admin.Id}", admin.Who)).Html;
        Assert.DoesNotContain("/block\"", own);
        Assert.DoesNotContain("/delete\"", own);

        // with a second administrator the first may step down, and the second is then the last
        var second = await kit.AddPersonAsync("sam", "admin");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{admin.Id}/role", second, ("role", "member"))).Response.StatusCode);
        var blockLast = await kit.SendFormAsync($"/people/{second.Id}/block", admin.Who);          // admin is a member now: no permission
        Assert.Equal(HttpStatusCode.Forbidden, blockLast.Response.StatusCode);
    }

    [Fact]
    public async Task Blocking_ends_the_sessions_at_once_and_unblocking_lets_the_person_in_again()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var phone = await kit.AddDeviceAsync(mia.Id);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/", phone)).Response.StatusCode);

        var question = await kit.VisitAsync($"/people/{mia.Id}/block", admin.Who);
        Assert.Contains("mia", StartAppKit.Plain(question.Html));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{mia.Id}/block", admin.Who)).Response.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", mia.Id));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/", mia)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/", phone)).Response.StatusCode);
        Assert.Contains("Blocked", StartAppKit.Plain((await kit.VisitAsync("/people", admin.Who)).Html));
        // a blocked person cannot sign in with anything they know
        Assert.Equal("blocked", await db.ScalarAsync<string>("select state from users where id = $1", mia.Id));

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{mia.Id}/unblock", admin.Who)).Response.StatusCode);
        Assert.Equal("active", await db.ScalarAsync<string>("select state from users where id = $1", mia.Id));
    }

    [Fact]
    public async Task Deleting_a_person_names_them_asks_Really_on_the_same_page_and_removes_the_person_for_good_with_one_press()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        await kit.AddDeviceAsync(mia.Id);

        // the question names the person; a visit changes nothing
        var question = await kit.VisitAsync($"/people/{mia.Id}/delete", admin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("mia", StartAppKit.Plain(question.Html));
        Assert.Contains("This cannot be undone.", StartAppKit.Plain(question.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));

        // a post without the press of the button runs nothing: "Really?" stands over the same page (status 200, no redirect), with the words of the step
        var refused = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who);
        Assert.True(StartAppKit.IsReally(refused.Response, refused.Html));
        Assert.Contains("Deleting a person cannot be undone.", StartAppKit.Plain(refused.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));

        // one press: the button of the question posts the same form again and the delete runs by itself; nobody signs in again
        var done = await kit.PressReallyAsync(admin.Who, refused.Html);
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/people", StartAppKit.Location(done.Response));
        Assert.Equal("people.deleted", StartAppKit.SetCookie(done.Response, "startapp_hint").Value);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", mia.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/people/{mia.Id}", admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task The_history_of_a_person_shows_what_happened_and_never_a_secret()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var made = await kit.SendFormAsync("/people/new", admin.Who, ("name", "anna"), ("role", "member"));
        var token = StartAppKit.InviteTokenOf(made.Html)!;
        var id = await db.ScalarAsync<Guid>("select id from users where name = 'anna'");
        await kit.SendFormAsync($"/people/{id}/invite", admin.Who);
        await kit.SendFormAsync($"/people/{id}/role", admin.Who, ("role", "viewer"));

        var (response, html) = await kit.VisitAsync($"/people/{id}/history", admin.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = StartAppKit.Plain(html);
        foreach (var part in new[] { "Person invited", "New invitation link", "Role changed" }) Assert.Contains(part, text);
        Assert.DoesNotContain(token, html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/people/{Guid.NewGuid()}/history", admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task An_app_may_leave_out_the_people_pages_and_they_are_then_not_there()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db, o => o with { BaseApp = Base.Web.BasePageSet.Account | Base.Web.BasePageSet.Settings });
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/people", admin.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/invite/anything", null)).Response.StatusCode);
        Assert.DoesNotContain("href=\"/people\"", (await kit.VisitAsync("/", admin.Who)).Html);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/account", admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task An_app_may_leave_out_the_AI_pages_and_the_cards_of_it_on_the_connections_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db, o => o with { BaseApp = Base.Web.BasePageSet.All & ~Base.Web.BasePageSet.Ai });
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/settings/ai", admin.Who)).Response.StatusCode);
        var (response, html) = await kit.VisitAsync("/settings/connections", admin.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("name=\"hub_url\"", html);
        Assert.DoesNotContain("name=\"ai_url\"", html);
        Assert.DoesNotContain("name=\"ai_own\"", html);
        Assert.DoesNotContain("name=\"ai_cap\"", html);
    }

    [Fact]
    public async Task The_AI_pages_and_cards_are_there_by_default()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/settings/ai", admin.Who)).Response.StatusCode);
        var html = (await kit.VisitAsync("/settings/connections", admin.Who)).Html;
        Assert.Contains("name=\"ai_own\"", html);
        Assert.Contains("name=\"ai_cap\"", html);
    }

    [Fact]
    public async Task The_list_comes_in_pages_by_cursor_on_the_name_with_none_missed_and_none_twice()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) select gen_random_uuid(), 'person' || lpad(g::text, 3, '0'), '', '', true, array['member'], 'active' from generate_series(1, 120) g");

        var names = new List<string>();
        var url = "/people";
        for (var page = 0; page < 5; page++)
        {
            var (response, html) = await kit.VisitAsync(url, admin.Who);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.StartsWith("calls=1, trips=2, statements=2, ", StartAppKit.Counts(response));                       // the same on every page
            names.AddRange(Regex.Matches(html, "<a href=\"/people/[0-9a-f-]{36}\">([^<]+)</a>").Select(m => m.Groups[1].Value));
            var next = Regex.Match(html, "href=\"(\\?after=[A-Za-z0-9_-]+)\"");
            if (!next.Success) break;
            url = "/people" + next.Groups[1].Value;
        }
        Assert.Equal(121, names.Count);
        Assert.Equal(121, names.Distinct().Count());
        Assert.Equal(names.Order(StringComparer.Ordinal).ToArray(), names.ToArray());                               // by name
        Assert.Equal("person001", names[0]);
        // a cursor that is none starts the list again
        Assert.Equal(50, Regex.Matches((await kit.VisitAsync("/people?after=garbage", admin.Who)).Html, "<tr class=\"t-row\">").Count);
    }
}
