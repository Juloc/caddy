using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The account pages of 1.0 (step 6a, AUTH-04, AUTH-07, AUTH-10): the password, the authenticator, the devices and the history, all through plain forms without script, on the skeleton with a real database.
/// The page-level mirror of what <c>AccountServiceTests</c> asserts over the logic and the JSON API. Throwaway values only.
/// </summary>
public class AccountPageTests
{
    private const string Password = TestAccounts.Password;
    private const string NewPassword = "another throwaway phrase 42";

    private static async Task<(StartAppKit Kit, RealPerson Jul)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddRealPersonAsync("jul", "member"));
    }

    [Fact]
    public async Task The_account_page_shows_password_authenticator_devices_and_history_with_one_page_read_and_no_script_of_its_own()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;
        await kit.AddDeviceAsync(jul.Id);

        var (response, html) = await kit.VisitAsync("/account", jul.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("calls=2, trips=3, statements=10", Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        Assert.Equal("calls=3, trips=3, kb=100", response.Headers.GetValues("X-Base-Budget").Single());
        var text = StartAppKit.Plain(html);
        foreach (var part in new[] { "Account and safety", "Password", "Authenticator", $"{RecoveryCodes.Count} recovery codes left", "Devices", "This device", "Firefox on Linux", "Safari on iOS", "Security history", "Sign out all others" })
            Assert.Contains(part, text);
        foreach (var link in new[] { "href=\"/account/password\"", "href=\"/account/authenticator\"", "href=\"/account/devices/end-others\"" })
            Assert.Contains(link, html);
        // no script but the one small module that registers the worker (the app is installable), and no handler or style in the page
        Assert.Equal(5, Regex.Matches(html, "<script").Count);                          // the notifications (Notify.js), the row menu (Menu.js),  the pill, the worker and the report of the device's zone
        Assert.Matches("<script type=\"module\" src=\"/a/[0-9a-f]{16}/pwa\\.js\"", html);
        Assert.DoesNotMatch(@"\son[a-z]+\s*=|\sstyle\s*=", html);
        // nothing secret is on the page
        Assert.DoesNotContain(jul.Secret, html);
        Assert.DoesNotContain(jul.Recovery[0], html);
    }

    [Fact]
    public async Task Every_account_page_needs_a_session_and_a_changing_request_needs_the_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;

        foreach (var url in new[] { "/account", "/account/password", "/account/authenticator", "/account/devices/end-others" })
        {
            var anonymous = (await kit.VisitAsync(url, null)).Response;
            Assert.Equal(HttpStatusCode.SeeOther, anonymous.StatusCode);
            Assert.StartsWith("/sign-in?next=", StartAppKit.Location(anonymous));
        }
        // a post without the form token is refused, whoever sends it; the list itself takes no post
        foreach (var url in new[] { "/account/password", "/account/authenticator", "/account/devices/end-others" })
        {
            var noToken = await kit.Client.SendAsync(kit.Post(url, jul.Who, null, [new("current", Password)]), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, noToken.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.SendFormAsync(url, null)).Response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.SendFormAsync("/account", jul.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_needs_the_current_one_signs_out_the_other_devices_and_is_in_the_history_without_secrets()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;
        var other = await kit.AddDeviceAsync(jul.Id);

        // the form is a dialog page with its two fields
        var (form, html) = await kit.VisitAsync("/account/password", jul.Who);
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.Contains("name=\"current\"", html);
        Assert.Contains("name=\"next\"", html);

        // a wrong current password changes nothing and stands at its field; the old password still signs in
        var wrong = await kit.SendFormAsync("/account/password", jul.Who, ("current", "not the password at all"), ("next", NewPassword));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The current password is not right.", wrong.Html);
        Assert.DoesNotContain(NewPassword, wrong.Html);                       // a password is never written back into a page
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", jul.Id));

        // a weak new password stands at its field
        var weak = await kit.SendFormAsync("/account/password", jul.Who, ("current", Password), ("next", "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.Response.StatusCode);
        Assert.Contains("The password needs at least 12 characters.", weak.Html);

        // the right current password: back on the account with a hint, the other device is signed out, this one stays
        var changed = await kit.SendFormAsync("/account/password", jul.Who, ("current", Password), ("next", NewPassword));
        Assert.Equal(HttpStatusCode.SeeOther, changed.Response.StatusCode);
        Assert.Equal("/account", StartAppKit.Location(changed.Response));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", jul.Id));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/account", other)).Response.StatusCode);            // the other device has to sign in again
        var back = await kit.Client.SendAsync(kit.Get("/account", jul.Token, extraCookie: StartAppKit.SetCookie(changed.Response, "startapp_hint").Value is { } hint ? "startapp_hint=" + hint : null), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Contains("Password changed, other devices signed out.", await back.Content.ReadAsStringAsync());

        // the new password signs in, the old one no longer does
        kit.Accounts.NextStep();
        Assert.False((await kit.Accounts.Service.LoginAsync("jul", Password, kit.Accounts.Code(jul.Secret), TestAccounts.Ip, "agent")).Ok);
        kit.Accounts.NextStep();
        Assert.True((await kit.Accounts.Service.LoginAsync("jul", NewPassword, kit.Accounts.Code(jul.Secret), TestAccounts.Ip, "agent")).Ok);

        // the history says so, and no password is in it
        var history = (await kit.VisitAsync("/account", jul.Who)).Html;
        Assert.Contains("Password changed", StartAppKit.Plain(history));
        var audit = string.Join('\n', await db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') || ' ' || coalesce(ip, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Contains("password.changed", audit);
        Assert.DoesNotContain(Password, audit);
        Assert.DoesNotContain(NewPassword, audit);
    }

    [Fact]
    public async Task Wrong_current_passwords_count_and_lock_like_a_sign_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;

        var before = await db.ScalarAsync<string>("select password_hash from users where id = $1", jul.Id);
        HttpStatusCode last = default;
        var tries = 0;
        for (; tries < 20 && last != HttpStatusCode.TooManyRequests; tries++)
            last = (await kit.SendFormAsync("/account/password", jul.Who, ("current", "wrong " + tries), ("next", NewPassword))).Response.StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.InRange(tries, 2, 10);
        // locked: not even the right password is looked at now, and the answer says how long to wait
        var locked = await kit.SendFormAsync("/account/password", jul.Who, ("current", Password), ("next", NewPassword));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.True(locked.Response.Headers.RetryAfter is not null);
        Assert.Contains("Too many attempts.", locked.Html);
        Assert.Equal(before, await db.ScalarAsync<string>("select password_hash from users where id = $1", jul.Id));        // nothing was changed by any of it
    }

    [Fact]
    public async Task A_new_authenticator_shows_the_new_codes_once_and_the_old_ones_are_dead()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;
        var other = await kit.AddDeviceAsync(jul.Id);

        // step 1 asks for the current password; a wrong one makes no key
        var refused = await kit.SendFormAsync("/account/authenticator", jul.Who, ("current", "not the password"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Response.StatusCode);
        Assert.Null(StartAppKit.SecretOf(refused.Html));

        // the right one: the answer (not a redirect) is step 2 with the key as text and as a QR code drawn by the server, and no recovery codes yet
        var started = await kit.SendFormAsync("/account/authenticator", jul.Who, ("current", Password));
        Assert.Equal(HttpStatusCode.OK, started.Response.StatusCode);
        var secret = StartAppKit.SecretOf(started.Html);
        Assert.NotNull(secret);
        Assert.Matches("<path d=\"[^\"]+\" fill=\"#000\">", started.Html);
        Assert.Empty(StartAppKit.CodesOf(started.Html));
        Assert.Contains("name=\"step\" value=\"2\"", started.Html);

        // a wrong first code: step 2 again, no key and no codes, the error at the field; the key the person scanned stays valid
        var wrong = await kit.SendFormAsync("/account/authenticator", jul.Who, ("step", "2"), ("code", "000000"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The code is not right.", wrong.Html);
        Assert.Null(StartAppKit.SecretOf(wrong.Html));
        Assert.Empty(StartAppKit.CodesOf(wrong.Html));

        // the right code: the NEW recovery codes, shown on this answer only
        kit.Accounts.NextStep();
        var done = await kit.SendFormAsync("/account/authenticator", jul.Who, ("step", "2"), ("code", kit.Accounts.Code(secret!)));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        var codes = StartAppKit.CodesOf(done.Html);
        Assert.Equal(RecoveryCodes.Count, codes.Length);
        Assert.Empty(codes.Intersect(jul.Recovery));                                       // new codes, not the old ones
        Assert.Equal(RecoveryCodes.Count, await db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", jul.Id));
        foreach (var old in jul.Recovery) Assert.False(await kit.Accounts.Users.ConsumeRecoveryCodeAsync(jul.Id, RecoveryCodes.Hash(old)));
        Assert.True(await kit.Accounts.Users.ConsumeRecoveryCodeAsync(jul.Id, RecoveryCodes.Hash(codes[0])));

        // never again: not on the account, not on the form, not on a reload of the page that follows
        foreach (var url in new[] { "/account", "/account/authenticator" })
        {
            var again = (await kit.VisitAsync(url, jul.Who)).Html;
            Assert.DoesNotContain(codes[1], again);
            Assert.Empty(StartAppKit.CodesOf(again));
        }
        // the other devices were signed out, and the old key no longer signs in
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/account", other)).Response.StatusCode);
        kit.Accounts.NextStep();
        Assert.False((await kit.Accounts.Service.LoginAsync("jul", Password, kit.Accounts.Code(jul.Secret), TestAccounts.Ip, "agent")).Ok);
        kit.Accounts.NextStep();
        Assert.True((await kit.Accounts.Service.LoginAsync("jul", Password, kit.Accounts.Code(secret!), TestAccounts.Ip, "agent")).Ok);
        Assert.Contains("totp.changed", string.Join(' ', await db.Data.QueryAsync("select event from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task A_device_can_be_ended_by_its_person_only_and_ending_the_own_device_signs_out()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;
        var anna = await kit.AddRealPersonAsync("anna", "member");
        var phone = await kit.AddDeviceAsync(jul.Id);
        var phoneId = await db.ScalarAsync<Guid>("select id from sessions where hash = $1", SessionTokens.Hash(phone.Token));
        var thisId = await db.ScalarAsync<Guid>("select id from sessions where hash = $1", SessionTokens.Hash(jul.Token));
        var annaId = await db.ScalarAsync<Guid>("select id from sessions where user_id = $1", anna.Id);

        // the question names the device
        var (question, html) = await kit.VisitAsync($"/account/devices/{phoneId}/end", jul.Who);
        Assert.Equal(HttpStatusCode.OK, question.StatusCode);
        Assert.Contains("Safari on iOS", StartAppKit.Plain(html));

        // another person's device is "not found" for a visit and for a post, the same as one that does not exist, and stays as it was
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/account/devices/{annaId}/end", jul.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync($"/account/devices/{annaId}/end", jul.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync($"/account/devices/{Guid.NewGuid()}/end", jul.Who)).Response.StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sessions where id = $1", annaId));

        // ending the phone: back on the account with a hint; the phone has to sign in again, this device does not
        var ended = await kit.SendFormAsync($"/account/devices/{phoneId}/end", jul.Who);
        Assert.Equal(HttpStatusCode.SeeOther, ended.Response.StatusCode);
        Assert.Equal("/account", StartAppKit.Location(ended.Response));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/account", phone)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/account", jul.Who)).Response.StatusCode);

        // ending all others: the count is what was there
        await kit.AddDeviceAsync(jul.Id);
        await kit.AddDeviceAsync(jul.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/account/devices/end-others", jul.Who)).Response.StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", jul.Id));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", anna.Id));           // nobody else's

        // ending the own device signs out: the cookie is cleared and the sign-in follows
        var own = await kit.SendFormAsync($"/account/devices/{thisId}/end", jul.Who);
        Assert.Equal(HttpStatusCode.SeeOther, own.Response.StatusCode);
        Assert.Equal("/sign-in", StartAppKit.Location(own.Response));
        Assert.Contains("startapp_sid=;", own.Response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("startapp_sid=", StringComparison.Ordinal)));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", jul.Id));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/account", jul.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task With_an_optional_second_factor_the_account_page_removes_the_authenticator_with_the_password_and_adds_it_again_and_with_a_required_one_there_is_no_way_to_remove_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SecondFactor = SecondFactorMode.Optional });
        var jul = await kit.AddRealPersonAsync("jul", "member");
        var other = await kit.AddDeviceAsync(jul.Id);
        Assert.Contains("href=\"/account/authenticator?remove=1\"", (await kit.VisitAsync("/account", jul.Who)).Html);
        Assert.Contains("name=\"remove\"", (await kit.VisitAsync("/account/authenticator?remove=1", jul.Who)).Html);

        var wrong = await kit.SendFormAsync("/account/authenticator", jul.Who, ("remove", "1"), ("current", "not the password"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.False(await db.ScalarAsync<bool>("select no_totp from users where name = 'jul'"));

        var removed = await kit.SendFormAsync("/account/authenticator", jul.Who, ("remove", "1"), ("current", Password));
        Assert.Equal(HttpStatusCode.SeeOther, removed.Response.StatusCode);
        Assert.True(await db.ScalarAsync<bool>("select no_totp from users where name = 'jul'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/account", other)).Response.StatusCode);           // the other device is signed out
        var account = (await kit.VisitAsync("/account", jul.Who)).Html;
        Assert.DoesNotContain("remove=1", account);
        Assert.Contains("href=\"/account/authenticator\"", account);                                                       // the way to add one

        // the password alone signs in now; adding one again asks for its code again
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/sign-in", null, ("user", "jul"), ("password", Password))).Response.StatusCode);
        var started = await kit.SendFormAsync("/account/authenticator", jul.Who, ("current", Password));
        var secret = StartAppKit.SecretOf(started.Html);
        kit.Accounts.NextStep();
        var done = await kit.SendFormAsync("/account/authenticator", jul.Who, ("step", "2"), ("code", kit.Accounts.Code(secret!)));
        Assert.Equal(RecoveryCodes.Count, StartAppKit.CodesOf(done.Html).Length);
        Assert.False(await db.ScalarAsync<bool>("select no_totp from users where name = 'jul'"));
    }

    [Fact]
    public async Task With_a_required_second_factor_the_account_page_offers_no_removal_and_a_forged_one_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, jul) = await StartAsync(db);
        await using var _ = kit;
        Assert.DoesNotContain("remove=1", (await kit.VisitAsync("/account", jul.Who)).Html);
        Assert.DoesNotContain("name=\"remove\"", (await kit.VisitAsync("/account/authenticator?remove=1", jul.Who)).Html);

        var forged = await kit.SendFormAsync("/account/authenticator", jul.Who, ("remove", "1"), ("current", Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.Response.StatusCode);       // the page says no, as for any refused form
        Assert.False(await db.ScalarAsync<bool>("select no_totp from users where name = 'jul'"));
        Assert.Equal((long)RecoveryCodes.Count, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
    }
}
