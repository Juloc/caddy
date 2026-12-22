using System.Net;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Core;

namespace Base.Tests;

/// <summary>
/// "Remember this device for 30 days" (AUTH-18, decision 419): a box on the page of the code, a device token in a cookie limited to the sign-in, only its hash in the table, and a sign-in that skips the code only with the right password and a valid
/// device of THAT person. Through the pages of the start app and, for what a page cannot reach, through the logic. Throwaway values only.
/// </summary>
public partial class DoorPageTests
{
    private const string Firefox = "Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0";

    private static Task<long> Remembered(TestDb db) => db.ScalarAsync<long>("select count(*) from remembered_devices");

    /// <summary>Signs in through both steps with the box ticked (or not) and gives the cookie of the device as a <c>Cookie</c> header value, or null when none was set; the session cookie of that sign-in comes with it.</summary>
    private static async Task<(string? Device, string Session)> SignInRememberingAsync(StartAppKit kit, string secret, string user = "jul", bool remember = true)
    {
        var step = await BeginStepAsync(kit, user, Password);
        var req = Post(kit, "/sign-in/code", Fields([("code", kit.Accounts.Code(secret)), .. remember ? new[] { ("remember", "1") } : []]), cookie: step);
        req.Headers.Add("User-Agent", Firefox);
        var ok = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        kit.Accounts.NextStep();
        var device = StartAppKit.SetCookie(ok, StartAppKit.DeviceCookie).Value;
        return (device is null ? null : StartAppKit.DeviceCookie + "=" + device, StartAppKit.Cookie + "=" + StartAppKit.SetCookie(ok, StartAppKit.Cookie).Value);
    }

    private static async Task<HttpResponseMessage> PasswordStepAsync(StartAppKit kit, string user, string password, string? deviceCookie)
    {
        var req = Post(kit, "/sign-in", Fields(("user", user), ("password", password)), cookie: deviceCookie);
        req.Headers.Add("User-Agent", Firefox);
        return await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static bool SignedInAtOnce(HttpResponseMessage r) =>
        r.StatusCode == HttpStatusCode.SeeOther && r.Headers.Location!.OriginalString == "/" && !string.IsNullOrEmpty(StartAppKit.SetCookie(r, StartAppKit.Cookie).Value) && StartAppKit.SetCookie(r, StartAppKit.StepCookie).Value is null or "";          // (a step cookie of an earlier try is cleared)

    // ---- the box and the cookie ----

    [Fact]
    public async Task The_code_page_has_the_box_off_and_ticking_it_makes_a_device_in_a_cookie_that_is_kept_only_as_a_hash()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        var (_, html) = await Send(kit, Get(kit, "/sign-in/code", step));
        Assert.Matches("<input type=\"checkbox\" name=\"remember\" value=\"1\">", html);              // not ticked
        Assert.Contains("Remember this device for 30 days", html);

        // not ticked: no device, no cookie
        var (none, _) = await SignInRememberingAsync(kit, secret, remember: false);
        Assert.Null(none);
        Assert.Equal(0L, await Remembered(db));

        // ticked: a cookie that is HttpOnly, SameSite=Strict, limited to the sign-in, 30 days; the table holds only its SHA-256, the person, the dates and a short name
        step = await BeginStepAsync(kit, "jul", Password);
        var req = Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret)), ("remember", "1")), cookie: step);
        req.Headers.Add("User-Agent", Firefox);
        var ok = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        var (token, header) = StartAppKit.SetCookie(ok, StartAppKit.DeviceCookie);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.True(Convert.FromBase64String(token!.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')).Length >= 32);        // 256 bits
        var lower = header!.ToLowerInvariant();
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("path=/sign-in", lower);
        Assert.Contains("max-age=2592000", lower);
        Assert.DoesNotContain("secure", lower);                                                          // plain http on this machine
        Assert.Equal(1L, await Remembered(db));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), await db.ScalarAsync<string>("select encode(hash, 'hex') from remembered_devices"));
        Assert.DoesNotContain(token, await db.ScalarAsync<string>("select row_to_json(d)::text from remembered_devices d"));
        Assert.Equal("Firefox · Linux", await db.ScalarAsync<string>("select label from remembered_devices"));
        Assert.Equal(30, await db.ScalarAsync<int>("select round(extract(epoch from expires_at - created_at) / 86400)::int from remembered_devices"));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'device.remembered'"));
    }

    [Fact]
    public async Task Over_https_the_cookie_of_the_device_is_secure_and_limited_to_the_sign_in_pages()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db, https: true);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var first = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields(("user", "jul"), ("password", Password))), TestContext.Current.CancellationToken);
        var stepName = StartAppKit.SecureStepCookie;
        var ok = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret)), ("remember", "1")), cookie: stepName + "=" + StartAppKit.SetCookie(first, stepName).Value), TestContext.Current.CancellationToken);
        var (_, header) = StartAppKit.SetCookie(ok, StartAppKit.SecureDeviceCookie);
        Assert.NotNull(header);
        var lower = header!.ToLowerInvariant();
        Assert.Contains("secure", lower);
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("path=/sign-in", lower);
    }

    // ---- what the device does ----

    [Fact]
    public async Task A_remembered_device_skips_the_code_only_with_the_right_password_and_the_session_and_the_history_say_so()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var (device, _) = await SignInRememberingAsync(kit, secret);
        Assert.NotNull(device);
        await db.ExecAsync("delete from sessions");

        // the right password with the device: the session at once, no step, no code
        var again = await PasswordStepAsync(kit, "jul", Password, device);
        Assert.True(SignedInAtOnce(again), $"{again.StatusCode} {again.Headers.Location} {string.Join('|', again.Headers.Select(h => h.Key + '=' + string.Join(',', h.Value)))}");
        Assert.Equal(0L, await Steps(db));
        Assert.Equal("password+device", await db.ScalarAsync<string>("select strength from sessions"));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'signin.remembered_device'"));
        Assert.True(await db.ScalarAsync<bool>("select last_used is not null from remembered_devices"));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/", StartAppKit.Cookie + "=" + StartAppKit.SetCookie(again, StartAppKit.Cookie).Value))).StatusCode);

        // a wrong password with the device answers exactly as without it: the same words, no session, no step, and it counts
        var withDevice = await PasswordStepAsync(kit, "jul", "not the password", device);
        var without = await PasswordStepAsync(kit, "jul", "not the password", null);
        Assert.Equal(without.StatusCode, withDevice.StatusCode);
        Assert.Equal(Notice(await without.Content.ReadAsStringAsync()), Notice(await withDevice.Content.ReadAsStringAsync()));
        Assert.Null(StartAppKit.SetCookie(withDevice, StartAppKit.Cookie).Value);
        Assert.Equal(1L, await Sessions(db));
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'login.failed'"));

        // no device: the code is asked, as always
        var plain = await PasswordStepAsync(kit, "jul", Password, null);
        Assert.Equal("/sign-in/code", plain.Headers.Location!.OriginalString);
        Assert.False(SignedInAtOnce(plain));
    }

    [Fact]
    public async Task The_lockout_stands_with_a_device_too_and_an_unknown_name_with_a_device_fails_like_any_other()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var (device, _) = await SignInRememberingAsync(kit, secret);
        await db.ExecAsync("delete from sessions");

        for (var i = 0; i < 5; i++) await PasswordStepAsync(kit, "jul", "wrong " + i, device);
        var locked = await PasswordStepAsync(kit, "jul", Password, device);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);                              // the right password and the device do not open a locked person
        Assert.Equal(0L, await Sessions(db));

        var unknown = await PasswordStepAsync(kit, "nobody", Password, device);
        Assert.NotEqual(HttpStatusCode.SeeOther, unknown.StatusCode);
    }

    [Fact]
    public async Task The_device_of_another_person_does_not_help()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var bob = await kit.AddRealPersonAsync("bob", "member");
        var (julsDevice, _) = await SignInRememberingAsync(kit, secret);
        Assert.NotNull(julsDevice);
        await db.ExecAsync("delete from sessions");

        // bob has the right password and jul's device cookie: the code is asked
        var attempt = await PasswordStepAsync(kit, "bob", Password, julsDevice);
        Assert.False(SignedInAtOnce(attempt));
        Assert.Equal("/sign-in/code", attempt.Headers.Location!.OriginalString);
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", await db.ScalarAsync<Guid>("select id from users where name = 'jul'")));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", bob.Who.Id));
        Assert.False(await db.ScalarAsync<bool>("select bool_or(last_used is not null) from remembered_devices"));
    }

    [Fact]
    public async Task An_expired_forgotten_or_unknown_device_does_not_help_and_it_is_valid_for_30_days_from_its_day_however_often_it_is_used()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var (device, _) = await SignInRememberingAsync(kit, secret);
        await db.ExecAsync("delete from sessions");

        Assert.False(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, "startapp_device=not-a-device")));
        // used at day 20 and day 29: it still works (not moved by use) ...
        kit.Accounts.Clock.Advance(TimeSpan.FromDays(20));
        Assert.True(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, device)));
        kit.Accounts.Clock.Advance(TimeSpan.FromDays(9));
        Assert.True(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, device)));
        // ... and at day 30 and a minute it does not: the code is asked
        kit.Accounts.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        Assert.False(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, device)));

        // forgotten: the same
        await db.ExecAsync("delete from sessions");
        kit.Accounts.NextStep();
        var (fresh, _) = await SignInRememberingAsync(kit, secret);
        await db.ExecAsync("delete from sessions");
        Assert.True(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, fresh)));
        await db.ExecAsync("delete from remembered_devices");
        Assert.False(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, fresh)));
    }

    [Fact]
    public async Task A_new_password_a_new_authenticator_a_block_the_end_of_the_other_devices_and_a_delete_forget_every_device()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var accounts = kit.Accounts;
        var root = await kit.AddRealPersonAsync("root", "admin");
        var jul = await db.ScalarAsync<Guid>("select id from users where name = 'jul'");

        async Task<SessionIdentity> WithDeviceAsync()
        {
            var (_, session) = await SignInRememberingAsync(kit, secret);
            Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", jul));
            return await accounts.WhoAsync(session.Split('=', 2)[1]);
        }

        // the password changes: every device is forgotten (this session stays)
        var who = await WithDeviceAsync();
        Assert.True((await accounts.Service.ChangePasswordAsync(who, Password, "a new long password 1", TestAccounts.Ip)).Ok);
        Assert.Equal(0L, await Remembered(db));
        await db.ExecAsync("update users set password_hash = $2 where id = $1", jul, await accounts.HashAsync(Password));
        // the authenticator is set up again
        accounts.NextStep();
        who = await WithDeviceAsync();
        var begin = await accounts.Service.BeginTotpChangeAsync(who, Password, TestAccounts.Ip);
        Assert.True(begin.Ok);
        accounts.NextStep();
        Assert.True((await accounts.Service.FinishTotpChangeAsync(who, accounts.Code(begin.Value.Secret), TestAccounts.Ip)).Ok);
        Assert.Equal(0L, await Remembered(db));
        // "end all other devices"
        secret = (await accounts.Users.FindByNameAsync("jul"))!.TotpSecret;
        accounts.NextStep();
        who = await WithDeviceAsync();
        await accounts.Service.LogoutOthersAsync(who, TestAccounts.Ip);
        Assert.Equal(0L, await Remembered(db));
        // blocked
        accounts.NextStep();
        who = await WithDeviceAsync();
        Assert.True((await accounts.People.SetBlockedAsync(await accounts.WhoAsync(root.Who.Token), jul, true, TestAccounts.Ip)).Ok);
        Assert.Equal(0L, await Remembered(db));
        Assert.True((await accounts.People.SetBlockedAsync(await accounts.WhoAsync(root.Who.Token), jul, false, TestAccounts.Ip)).Ok);
        // deleted: the rows go with the person (on delete cascade)
        accounts.NextStep();
        await WithDeviceAsync();
        Assert.True((await accounts.People.DeleteAsync(await accounts.CallerAsync(root.Who.Token), jul, TestAccounts.Ip)).Ok);
        Assert.Equal(0L, await Remembered(db));
    }

    [Fact]
    public async Task At_most_ten_devices_of_a_person_and_the_oldest_goes()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit);
        var jul = await db.ScalarAsync<Guid>("select id from users where name = 'jul'");
        var bob = await kit.AddRealPersonAsync("bob", "member");
        var store = kit.Accounts.Devices;
        var tokens = new List<string>();
        for (var i = 0; i < 12; i++)
        {
            tokens.Add(await store.IssueAsync(jul, "d" + i, kit.Accounts.Clock.GetUtcNow()));
            kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        await store.IssueAsync(bob.Who.Id, "bob's", kit.Accounts.Clock.GetUtcNow());
        Assert.Equal(10L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", jul));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", bob.Who.Id));
        var now = kit.Accounts.Clock.GetUtcNow();
        Assert.False(await store.UseAsync(tokens[0], jul, now));
        Assert.False(await store.UseAsync(tokens[1], jul, now));
        Assert.True(await store.UseAsync(tokens[2], jul, now));
        Assert.True(await store.UseAsync(tokens[11], jul, now));
    }

    // ---- the list on /account ----

    [Fact]
    public async Task The_account_lists_the_remembered_devices_and_forgets_one_or_all_and_never_another_persons()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var bob = await kit.AddRealPersonAsync("bob", "member");
        var (device, session) = await SignInRememberingAsync(kit, secret);
        await kit.Accounts.Devices.IssueAsync(bob.Who.Id, "Safari · iOS", kit.Accounts.Clock.GetUtcNow());
        var julId = await db.ScalarAsync<Guid>("select id from users where name = 'jul'");
        var julPerson = new TestPerson(julId, session.Split('=', 2)[1], await db.ScalarAsync<string>("select form_token from sessions where user_id = $1", julId));

        var (_, account) = await kit.VisitAsync("/account", julPerson);
        var text = StartAppKit.Plain(account);
        Assert.Contains("Remembered devices", text);
        Assert.Contains("Firefox on Linux", text[text.IndexOf("Remembered devices", StringComparison.Ordinal)..]);          // the stored "Firefox · Linux" in the words of the language
        Assert.DoesNotContain("Safari", text);                                                          // bob's is bob's
        Assert.Contains("Forget all", text);
        Assert.DoesNotContain(device!.Split('=', 2)[1], account);                                         // never the token

        // another person's device is no page for jul
        var bobsId = await db.ScalarAsync<Guid>("select id from remembered_devices where user_id = $1", bob.Who.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/account/remembered/{bobsId}/forget", julPerson)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync($"/account/remembered/{bobsId}/forget", julPerson)).Response.StatusCode);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", bob.Who.Id));

        // forgetting one: the question, then the press; the device asks the code again
        var mine = await db.ScalarAsync<Guid>("select id from remembered_devices where user_id = $1", julId);
        var question = await kit.VisitAsync($"/account/remembered/{mine}/forget", julPerson);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("Forget this device?", StartAppKit.Plain(question.Html));
        var done = await kit.SendFormAsync($"/account/remembered/{mine}/forget", julPerson);
        Assert.Equal("/account", StartAppKit.Location(done.Response));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", julId));
        Assert.False(SignedInAtOnce(await PasswordStepAsync(kit, "jul", Password, device)));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'device.forgotten'"));

        // forget all
        await kit.Accounts.Devices.IssueAsync(julId, "Firefox · Linux", kit.Accounts.Clock.GetUtcNow());
        await kit.Accounts.Devices.IssueAsync(julId, "Chrome · Windows", kit.Accounts.Clock.GetUtcNow());
        var all = await kit.SendFormAsync("/account/remembered/forget-all", julPerson);
        Assert.Equal("/account", StartAppKit.Location(all.Response));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", julId));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", bob.Who.Id));
        // a press without the token of the form forgets nothing (SEC-04)
        await kit.Accounts.Devices.IssueAsync(julId, "x", kit.Accounts.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/account/remembered/forget-all", julPerson, null, []), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from remembered_devices where user_id = $1", julId));
    }
}
