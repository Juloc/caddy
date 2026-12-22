using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The invitation behind a link, <c>/invite/&lt;token&gt;</c> (step 6a, AUTH-11): the two steps through plain forms without script, one calm card for every kind of dead link, the limit per address, and that the base's own log never holds the
/// token. The page-level mirror of what <c>PeopleTests</c> asserts over the logic and the JSON API. Throwaway values only.
/// </summary>
public class InvitePageTests
{
    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    /// <summary>The way an administrator makes a link: through the page, which is the one place that shows it.</summary>
    private static async Task<string> InviteAsync(StartAppKit kit, RealPerson admin, string name = "anna", string role = "member")
    {
        var made = await kit.SendFormAsync("/people/new", admin.Who, ("name", name), ("role", role));
        return StartAppKit.InviteTokenOf(made.Html)!;
    }

    [Fact]
    public async Task The_two_steps_through_forms_make_the_person_with_the_chosen_role_and_sign_them_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var token = await InviteAsync(kit, admin, "anna", "viewer");

        // step 1: who is invited, and the password field; never cached, and the address is kept from other sites
        var (first, html) = await kit.VisitAsync($"/invite/{token}", null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Equal("no-referrer", first.Headers.GetValues("Referrer-Policy").Single());
        var text = StartAppKit.Plain(html);
        Assert.Contains("anna was invited to Start App (role: Viewer).", text);
        Assert.Contains($"<form class=\"auth-form\" method=\"post\" action=\"/invite/{token}\">", html);
        Assert.Contains("type=\"password\"", html);
        Assert.Contains("aria-label=\"Step 1 of 2\"", html);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/kit\.js"")", html);      // the door has no script of its own; the kit's one file (the eye and Copy, 1.3.1) is the only one it may link

        // a weak password stands at its field; nothing is set up
        var weak = await kit.SendFormAsync($"/invite/{token}", null, ("password", "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.Response.StatusCode);
        Assert.Contains("The password needs at least 12 characters.", weak.Html);
        Assert.Equal("", await db.ScalarAsync<string>("select password_hash from users where name = 'anna'"));

        // the answer to the right password is step 2: the key (text and QR code) and the recovery codes, shown once
        var second = await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, second.Response.StatusCode);
        var secret = StartAppKit.SecretOf(second.Html);
        Assert.NotNull(secret);
        Assert.Matches("<path d=\"[^\"]+\" fill=\"#000\">", second.Html);
        Assert.Equal(RecoveryCodes.Count, StartAppKit.CodesOf(second.Html).Length);
        Assert.Contains("aria-label=\"Step 2 of 2\"", second.Html);
        Assert.Contains("name=\"saved\"", second.Html);
        Assert.DoesNotContain(TestAccounts.Password, second.Html);
        // the codes were shown once: a visit shows step 1 again and no codes, and nothing counts before the first code
        Assert.Empty(StartAppKit.CodesOf((await kit.VisitAsync($"/invite/{token}", null)).Html));
        Assert.Equal("invited", await db.ScalarAsync<string>("select state from users where name = 'anna'"));

        // a wrong code stands at its field and shows step 2 again without the key and the codes
        kit.Accounts.NextStep();
        var wrong = await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("saved", "1"), ("totp", "000000"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The code is not right.", wrong.Html);
        Assert.Null(StartAppKit.SecretOf(wrong.Html));
        Assert.Empty(StartAppKit.CodesOf(wrong.Html));
        // "I have saved the codes" is asked before the person is let in
        var unsaved = await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("totp", kit.Accounts.Code(secret!)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsaved.Response.StatusCode);
        Assert.Equal("invited", await db.ScalarAsync<string>("select state from users where name = 'anna'"));

        // the first code: signed in, the person is active with the chosen role
        var done = await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("saved", "1"), ("totp", kit.Accounts.Code(secret!)));
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/", StartAppKit.Location(done.Response));
        var cookie = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(cookie));
        Assert.Equal("active viewer", await db.ScalarAsync<string>("select state || ' ' || roles[1] from users where name = 'anna'"));
        var home = await kit.Client.SendAsync(kit.Get("/", cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Contains("anna", await home.Content.ReadAsStringAsync());

        // used: the link is dead for every step, with the one card
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/invite/{token}", null)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password))).Response.StatusCode);
        // and the person signs in with password and code like everybody
        kit.Accounts.NextStep();
        Assert.True((await kit.Accounts.Service.LoginAsync("anna", TestAccounts.Password, kit.Accounts.Code(secret!), TestAccounts.Ip, "agent")).Ok);
    }

    [Fact]
    public async Task A_wrong_used_expired_and_replaced_link_show_the_same_card_with_the_same_status()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        var replaced = await InviteAsync(kit, admin, "bea");
        var id = await db.ScalarAsync<Guid>("select id from users where name = 'bea'");
        var current = StartAppKit.InviteTokenOf((await kit.SendFormAsync($"/people/{id}/invite", admin.Who)).Html)!;
        var used = await InviteAsync(kit, admin, "cam");
        await kit.Accounts.People.BeginInviteAsync(used, TestAccounts.Password, TestAccounts.Ip);
        var usedPerson = await kit.Accounts.Users.FindByNameAsync("cam");
        await db.ExecAsync("update invites set used_at = now() where user_id = $1", usedPerson!.Id);
        var expiring = await InviteAsync(kit, admin, "dan");
        kit.Accounts.Clock.Advance(TimeSpan.FromHours(25));                          // dan's link and bea's current one are out of date now

        var dead = new[] { "no-such-link", new string('x', 43), replaced, used, expiring, current };
        var seen = new List<(HttpStatusCode Status, string Html)>();
        // every dead link counts against the address (AUTH-05), and a few lock it: this test is about the card, so the count starts again for each
        var limiter = kit.App.Services.GetRequiredService<LoginLimiter>();
        foreach (var token in dead)
        {
            limiter.Succeed("invite:" + TestAccounts.Ip);
            var (response, html) = await kit.VisitAsync($"/invite/{token}", null);
            seen.Add((response.StatusCode, html));
            // a dead link on a post is the same card too
            limiter.Succeed("invite:" + TestAccounts.Ip);
            var posted = await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password));
            Assert.Equal(response.StatusCode, posted.Response.StatusCode);
            Assert.Equal(html.Replace(token, "T"), posted.Html.Replace(token, "T"));
            // nothing about which kind of dead it was: no word of expiry, use or replacement
            Assert.DoesNotMatch("(?i)expired|used|replaced|unknown|no such", StartAppKit.Plain(html));
        }
        Assert.All(seen, s => Assert.Equal(HttpStatusCode.NotFound, s.Status));
        Assert.Single(seen.Select(s => s.Html.Replace(Regex.Match(s.Html, "/a/[0-9a-f]{16}/").Value, "")).Distinct());          // byte for byte the same card
        Assert.Contains("This invitation link is not valid (anymore). Ask for a new one.", StartAppKit.Plain(seen[0].Html));
        Assert.Contains("href=\"/sign-in\"", seen[0].Html);
    }

    [Fact]
    public async Task Guessing_links_locks_the_address_and_says_how_long_to_wait()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var token = await InviteAsync(kit, admin);

        var last = HttpStatusCode.OK;
        var tries = 0;
        for (; tries < 40 && last != HttpStatusCode.TooManyRequests; tries++)
            last = (await kit.VisitAsync("/invite/guess-" + tries, null)).Response.StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.InRange(tries, 3, 20);
        // locked: even the right link is not looked at, on a visit and on a post, and the answer says how long to wait
        var locked = await kit.VisitAsync($"/invite/{token}", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.NotNull(locked.Response.Headers.RetryAfter);
        Assert.Contains("Too many attempts.", locked.Html);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password))).Response.StatusCode);
        Assert.Equal("", await db.ScalarAsync<string>("select password_hash from users where name = 'anna'"));
        // after the wait the right link works again
        kit.Accounts.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync($"/invite/{token}", null)).Response.StatusCode);
    }

    [Fact]
    public async Task The_token_is_in_no_line_of_the_log_for_a_good_link_a_dead_one_a_wrong_code_or_a_failure()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var token = await InviteAsync(kit, admin);
        var dead = "d" + new string('e', 41) + "d";

        await kit.VisitAsync($"/invite/{token}", null);
        await kit.VisitAsync($"/invite/{dead}", null);
        await kit.VisitAsync($"/invite/{new string('z', 300)}", null);                                      // too long to be a link
        var begun = await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password));
        kit.Accounts.NextStep();
        await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("saved", "1"), ("totp", "000000"));
        await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("saved", "1"), ("totp", kit.Accounts.Code(StartAppKit.SecretOf(begun.Html)!)));
        await kit.VisitAsync($"/invite/{token}", null);                                                       // used now
        // a body that is too large is a 413 with the path in the request
        var big = new HttpRequestMessage(HttpMethod.Post, $"/invite/{token}") { Content = new StringContent(new string('x', 100_000), System.Text.Encoding.UTF8, "application/x-www-form-urlencoded") };
        big.Headers.Add("Origin", kit.Origin);
        await kit.Client.SendAsync(big, TestContext.Current.CancellationToken);

        var log = kit.Logs.All;
        Assert.True(log.Length > 100, "the test captured the log of the app");
        Assert.DoesNotContain(token, log);
        Assert.DoesNotContain(dead, log);
        Assert.DoesNotContain(SessionTokens.Hash(token), log);
    }

    [Fact]
    public async Task An_unexpected_error_on_an_invitation_logs_the_route_and_never_the_path()
    {
        // the error boundary logs "Unexpected error in {Method} {Path}" for any page: for the page with the token in its path that would write the token to the log, so it names the route instead
        var logs = new TestLogs();
        var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var boundary = new PagesErrorBoundary(_ => throw new InvalidOperationException("boom"), factory.CreateLogger<PagesErrorBoundary>());
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/invite/SECRET-TOKEN-0123456789";
        ctx.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/invite/{token}"), 0, EndpointMetadataCollection.Empty, "invite"));
        ctx.RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(new Base.Ui.ErrorPages(new Base.Ui.TextCatalog(new Dictionary<string, Base.Ui.TextSet>()), new Base.Ui.Assets(), null)).BuildServiceProvider();
        ctx.Request.Headers.Accept = "application/json";
        ctx.Response.Body = new MemoryStream();
        await boundary.InvokeAsync(ctx);

        Assert.Equal(500, ctx.Response.StatusCode);
        Assert.Contains("/invite/{token}", logs.All);
        Assert.DoesNotContain("SECRET-TOKEN", logs.All);
        // without an endpoint (the request never matched a page) no path is written either
        ctx.SetEndpoint(null);
        ctx.Response.Body = new MemoryStream();
        await boundary.InvokeAsync(ctx);
        Assert.DoesNotContain("SECRET-TOKEN", logs.All);
    }

    [Fact]
    public async Task With_an_optional_second_factor_the_invitation_page_lets_the_person_leave_the_authenticator_for_later_and_signs_them_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SecondFactor = SecondFactorMode.Optional });
        var admin = await kit.AddRealPersonAsync("root", "admin");
        var token = await InviteAsync(kit, admin, "anna", "viewer");

        // step 1: the password, as before; the passkey button is not there without an address for passkeys and without script
        var (_, html) = await kit.VisitAsync($"/invite/{token}", null);
        Assert.Contains("anna was invited to Start App (role: Viewer). Choose a password.", StartAppKit.Plain(html));
        Assert.DoesNotContain("b-passkey", html);

        // step 2: the key and the codes are shown once, and under the form of the code there is one button "Later"
        var second = await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, second.Response.StatusCode);
        Assert.Contains("Later", StartAppKit.Plain(second.Html));
        Assert.Contains("<input type=\"hidden\" name=\"later\" value=\"1\">", second.Html);
        Assert.Equal("invited", await db.ScalarAsync<string>("select state from users where name = 'anna'"));       // nothing counts before the end

        var done = await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("later", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/", StartAppKit.Location(done.Response));
        var cookie = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(cookie));
        Assert.Equal("active viewer true", await db.ScalarAsync<string>("select state || ' ' || roles[1] || ' ' || no_totp::text from users where name = 'anna'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = (select id from users where name = 'anna')"));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", cookie), TestContext.Current.CancellationToken)).StatusCode);

        // used: the same one card, and the person signs in at the door with the password alone
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/invite/{token}", null)).Response.StatusCode);
        var signIn = await kit.SendFormAsync("/sign-in", null, ("user", "anna"), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.SeeOther, signIn.Response.StatusCode);
        Assert.False(string.IsNullOrEmpty(StartAppKit.SetCookie(signIn.Response, StartAppKit.Cookie).Value));
        // a wrong password is the same refusal as ever
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await kit.SendFormAsync("/sign-in", null, ("user", "anna"), ("password", "not the password at all"))).Response.StatusCode);
    }

    [Fact]
    public async Task With_a_required_second_factor_the_invitation_page_has_no_later_button_and_a_forged_one_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);                                     // the tests' default is Required
        await using var _ = kit;
        var token = await InviteAsync(kit, admin, "bob");
        var second = await kit.SendFormAsync($"/invite/{token}", null, ("password", TestAccounts.Password));
        Assert.DoesNotContain("Later", StartAppKit.Plain(second.Html));
        Assert.DoesNotContain("name=\"later\"", second.Html);

        var forged = await kit.SendFormAsync($"/invite/{token}", null, ("step", "2"), ("later", "1"));
        Assert.NotEqual(HttpStatusCode.SeeOther, forged.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(StartAppKit.SetCookie(forged.Response, StartAppKit.Cookie).Value));
        Assert.Equal("invited", await db.ScalarAsync<string>("select state from users where name = 'bob'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions where user_id = (select id from users where name = 'bob')"));
    }
}
