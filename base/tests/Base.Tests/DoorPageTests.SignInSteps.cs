using System.Net;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Core;

namespace Base.Tests;

/// <summary>
/// The sign-in in two steps (AUTH-06, AUTH-08, decision 417): the password first, then, only after it was right, the code, with a pending step in between that lives in the person's cookie and as a hash in the table.
/// Through the pages of the start app and, for what a page cannot reach, through the logic. Throwaway values only.
/// </summary>
public partial class DoorPageTests
{
    private static Task<long> Steps(TestDb db) => db.ScalarAsync<long>("select count(*) from sign_in_steps");

    private static string CookieOf(string header) => header.Split('=', 2)[1];

    // ---- the first step ----

    [Fact]
    public async Task A_right_password_makes_no_session_but_a_pending_step_in_a_cookie_that_is_kept_only_as_a_hash()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit);

        var first = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields(("user", "jul"), ("password", Password), ("next", "/?after=abc"))));
        Assert.Equal(HttpStatusCode.SeeOther, first.StatusCode);
        Assert.Equal("/sign-in/code?next=%2F%3Fafter%3Dabc", first.Headers.Location!.OriginalString);
        Assert.Null(StartAppKit.SetCookie(first, StartAppKit.Cookie).Value);                          // no session yet
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(1L, await Steps(db));

        var (token, header) = StartAppKit.SetCookie(first, StartAppKit.StepCookie);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.True(Convert.FromBase64String(token!.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')).Length >= 32);      // 256 bits
        var lower = header!.ToLowerInvariant();
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("path=/sign-in", lower);
        Assert.Contains("max-age=300", lower);
        Assert.DoesNotContain("secure", lower);                                                       // plain http on this machine
        // the table holds the SHA-256 of the token and never the token; the password is nowhere in the cookie, the row or the answer
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), await db.ScalarAsync<string>("select encode(hash, 'hex') from sign_in_steps"));
        Assert.DoesNotContain(Password, header + await first.Content.ReadAsStringAsync() + string.Join(' ', first.Headers.Select(h => string.Join(' ', h.Value))));
        Assert.DoesNotContain(token, await db.ScalarAsync<string>("select row_to_json(s)::text from sign_in_steps s"));
        Assert.DoesNotContain(Password, await db.ScalarAsync<string>("select row_to_json(s)::text from sign_in_steps s"));

        // the page of the second step: one field for the code, the way to a recovery code, the next stop, and not a trace of the password or the name
        var (page, html) = await Send(kit, Get(kit, "/sign-in/code?next=%2F%3Fafter%3Dabc", StartAppKit.StepCookie + "=" + token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("autocomplete=\"one-time-code\"", html);
        Assert.Contains("inputmode=\"numeric\"", html);
        Assert.Contains("autofocus", html);
        Assert.Contains("href=\"/sign-in/code?recovery=1&amp;next=%2F%3Fafter%3Dabc\"", html);
        Assert.DoesNotContain(Password, html);
        Assert.DoesNotContain("name=\"password\"", html);
        Assert.DoesNotContain("name=\"user\"", html);
        Assert.DoesNotContain("jul", html);
        Assert.DoesNotContain(token, html);
        Assert.Equal("/?after=abc", HiddenFields(html)["next"]);
    }

    [Fact]
    public async Task Over_https_the_cookie_of_the_step_is_secure_and_limited_to_the_sign_in_pages()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db, https: true);
        await using var _ = kit;
        await AccountAsync(kit);

        var first = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields(("user", "jul"), ("password", Password))));
        var (_, header) = StartAppKit.SetCookie(first, StartAppKit.SecureStepCookie);
        Assert.NotNull(header);
        var lower = header!.ToLowerInvariant();
        Assert.Contains("secure", lower);
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("path=/sign-in", lower);
    }

    [Fact]
    public async Task A_wrong_password_answers_alike_for_a_person_with_and_without_an_authenticator_and_for_a_name_nobody_has()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit);
        const string Wrong = "wrong horse battery staple";

        var withAuthenticator = await SendFull(kit, SignInFields("jul", Wrong, ""));
        var nobody = await SendFull(kit, SignInFields("nobody", Wrong, ""));
        // the person's authenticator is gone: the right password is then refused like a wrong one, and a wrong one answers as before
        await db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) select gen_random_uuid(), 'kim', password_hash, totp_secret, false, roles from users where name = 'jul'");
        var withoutRight = await SendFull(kit, SignInFields("kim", Password, ""));
        var withoutWrong = await SendFull(kit, SignInFields("kim", Wrong, ""));

        foreach (var a in new[] { withAuthenticator, nobody, withoutRight, withoutWrong })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, a.Response.StatusCode);
            Assert.Equal("Sign-in failed. Check your entries.", Notice(a.Html));
            Assert.Null(StartAppKit.SetCookie(a.Response, StartAppKit.StepCookie).Value);
        }
        string Plain(string html, string name) => html.Replace($"value=\"{name}\"", "value=\"\"");
        Assert.Equal(Plain(withAuthenticator.Html, "jul"), Plain(nobody.Html, "nobody"));
        Assert.Equal(Plain(withAuthenticator.Html, "jul"), Plain(withoutRight.Html, "kim"));
        Assert.Equal(Plain(withAuthenticator.Html, "jul"), Plain(withoutWrong.Html, "kim"));
        Assert.Equal(0L, await Steps(db));
        Assert.Equal(0L, await Sessions(db));
    }

    // ---- the second step ----

    [Fact]
    public async Task A_right_code_makes_the_session_uses_the_step_up_and_clears_its_cookie()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        var ok = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret)), ("next", "/?after=abc")), cookie: step));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/?after=abc", ok.Headers.Location!.OriginalString);
        var (session, header) = StartAppKit.SetCookie(ok, StartAppKit.Cookie);
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Contains("httponly", header!.ToLowerInvariant());
        Assert.Contains("samesite=strict", header.ToLowerInvariant());
        var (cleared, clearHeader) = StartAppKit.SetCookie(ok, StartAppKit.StepCookie);
        Assert.Equal("", cleared);                                                                    // the cookie of the step is cleared
        Assert.Contains("path=/sign-in", clearHeader!.ToLowerInvariant());
        Assert.Equal(1L, await Sessions(db));
        Assert.Equal(0L, await Steps(db));
        // the session is as strong as the one-form sign-in made it: the time of the sign-in is written (no step decides on it any more) and the history says so
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions where confirmed_at is not null"));
        Assert.Equal("password", await db.ScalarAsync<string>("select strength from sessions"));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'login.ok'"));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/", StartAppKit.Cookie + "=" + session))).StatusCode);
    }

    [Fact]
    public async Task A_step_works_once_a_second_use_of_the_same_cookie_signs_nobody_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: step))).StatusCode);
        Assert.Equal(1L, await Sessions(db));

        kit.Accounts.NextStep();
        var again = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: step));
        Assert.Equal(HttpStatusCode.SeeOther, again.StatusCode);
        Assert.StartsWith("/sign-in", again.Headers.Location!.OriginalString);
        Assert.DoesNotContain("/code", again.Headers.Location.OriginalString);
        Assert.Null(StartAppKit.SetCookie(again, StartAppKit.Cookie).Value);
        Assert.Equal(1L, await Sessions(db));
        // and the page of the second step sends the cookie back to the first
        var page = await kit.Client.SendAsync(Get(kit, "/sign-in/code", step));
        Assert.Equal("/sign-in", page.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Five_wrong_codes_end_the_step_and_the_person_begins_again_with_a_word_that_says_so()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        for (var i = 1; i <= 4; i++)
        {
            var wrong = await Send(kit, Post(kit, "/sign-in/code", Fields(("code", "000000")), cookie: step));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
            Assert.Equal("Sign-in failed. Check your entries.", Notice(wrong.Html));
            Assert.Equal(1L, await Steps(db));
        }
        // the fifth: the step is gone, the person is led back with a hint, no session, the cookie cleared
        var fifth = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", "000000")), cookie: step));
        Assert.Equal(HttpStatusCode.SeeOther, fifth.StatusCode);
        Assert.Equal("/sign-in", fifth.Headers.Location!.OriginalString);
        Assert.Equal("", StartAppKit.SetCookie(fifth, StartAppKit.StepCookie).Value);
        Assert.NotNull(StartAppKit.SetCookie(fifth, "startapp_hint").Value);
        Assert.Equal(0L, await Steps(db));
        // not even the right code opens it now
        kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(2));
        var right = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: step));
        Assert.Equal("/sign-in", right.Headers.Location!.OriginalString);
        Assert.Equal(0L, await Sessions(db));
    }

    [Fact]
    public async Task A_step_runs_out_after_five_minutes()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(50));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/sign-in/code", step))).StatusCode);       // still there
        kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(20));
        var page = await kit.Client.SendAsync(Get(kit, "/sign-in/code", step));
        Assert.Equal(HttpStatusCode.SeeOther, page.StatusCode);
        Assert.Equal("/sign-in", page.Headers.Location!.OriginalString);
        var post = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: step));
        Assert.Equal("/sign-in", post.Headers.Location!.OriginalString);
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(0L, await Steps(db));              // looked up, found too old, deleted
    }

    [Fact]
    public async Task Without_the_cookie_or_with_one_nobody_made_the_second_step_leads_back_and_signs_nobody_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        await BeginStepAsync(kit, "jul", Password);                                                  // a step exists, but this visitor does not hold it

        foreach (var cookie in new string?[] { null, StartAppKit.StepCookie + "=", StartAppKit.StepCookie + "=" + new string('a', 43), StartAppKit.StepCookie + "=" + new string('a', 500) })
        {
            var page = await kit.Client.SendAsync(Get(kit, "/sign-in/code", cookie));
            Assert.Equal("/sign-in", page.Headers.Location!.OriginalString);
            var post = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: cookie));
            Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
            Assert.Equal("/sign-in", post.Headers.Location!.OriginalString);
            Assert.Null(StartAppKit.SetCookie(post, StartAppKit.Cookie).Value);
        }
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(1L, await Steps(db));                                                           // the step of the person is not touched by strangers
    }

    [Fact]
    public async Task A_recovery_code_works_in_the_second_step_and_only_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (_, recovery) = await AccountAsync(kit);

        var step = await BeginStepAsync(kit, "jul", Password);
        var ok = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", recovery[0]), ("recovery", "1")), cookie: step));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/", ok.Headers.Location!.OriginalString);
        Assert.Equal(1L, await Sessions(db));
        var again = await BeginStepAsync(kit, "jul", Password);
        var second = await Send(kit, Post(kit, "/sign-in/code", Fields(("code", recovery[0]), ("recovery", "1")), cookie: again));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.Response.StatusCode);
        Assert.Equal(1L, await Sessions(db));
    }

    // ---- the logic behind it ----

    [Fact]
    public async Task A_step_belongs_to_the_address_that_gave_the_password_and_another_address_neither_uses_nor_ends_it()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();
        a.NextStep();

        var begun = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, "192.0.2.1");
        Assert.True(begun.Ok);
        var token = begun.Value.StepToken;

        var stranger = await a.Service.FinishLoginAsync(token, a.Code(secret), "192.0.2.99", null);
        Assert.Equal("auth.step_gone", stranger.Error!.Code);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions"));                // the one of the setup, no other
        Assert.False(await a.Service.SignInStepOpenAsync(token, "192.0.2.99"));
        Assert.True(await a.Service.SignInStepOpenAsync(token, "192.0.2.1"));                      // the person's own step is still there, with no try spent
        Assert.Equal(0, await db.ScalarAsync<int>("select tries from sign_in_steps"));

        var own = await a.Service.FinishLoginAsync(token, a.Code(secret), "192.0.2.1", "agent");
        Assert.True(own.Ok, own.Error?.Code);
    }

    [Fact]
    public async Task Wrong_codes_count_against_the_person_and_the_address_like_wrong_passwords_and_a_known_password_gives_no_way_round()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();
        a.NextStep();

        var token = (await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip)).Value.StepToken;
        for (var i = 0; i < 5; i++) Assert.Equal("auth.failed", (await a.Service.FinishLoginAsync(token, "000000", TestAccounts.Ip, null)).Error!.Code);
        Assert.True(a.Limiter.WaitSeconds("user:jul") > 0);                                         // five failures lock the person, as five wrong passwords did
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        // beginning again with the right password does not reset the count: the lock stays until it ends
        var locked = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal(ErrorKind.TooMany, locked.Error!.Kind);
        a.Clock.Advance(TimeSpan.FromSeconds(31));
        var fresh = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.True(fresh.Ok);
        Assert.True((await a.Service.FinishLoginAsync(fresh.Value.StepToken, a.Code(secret), TestAccounts.Ip, "agent")).Ok);
    }

    [Fact]
    public async Task The_same_code_sent_twice_at_once_for_one_step_signs_in_once()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();
        a.NextStep();

        var token = (await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip)).Value.StepToken;
        var code = a.Code(secret);
        var both = await Task.WhenAll(a.Service.FinishLoginAsync(token, code, TestAccounts.Ip, null), a.Service.FinishLoginAsync(token, code, TestAccounts.Ip, null));
        Assert.Single(both, r => r.Ok);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from sessions"));                // the one of the setup and one new
    }

    [Fact]
    public async Task Open_steps_are_few_per_person_and_a_new_one_from_the_same_address_replaces_the_old()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        await a.SetUpAsync();
        var id = await db.ScalarAsync<Guid>("select id from users");

        var first = await a.SignInSteps.IssueAsync(id, "192.0.2.1", a.Clock.GetUtcNow());
        var second = await a.SignInSteps.IssueAsync(id, "192.0.2.1", a.Clock.GetUtcNow());
        Assert.NotEqual(first, second);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.False(await a.SignInSteps.IsOpenAsync(first, "192.0.2.1", a.Clock.GetUtcNow()));
        for (var i = 0; i < 20; i++) await a.SignInSteps.IssueAsync(id, "192.0.2." + (10 + i), a.Clock.GetUtcNow().AddSeconds(i));
        Assert.Equal((long)SignInStepStore.MaxOpenPerPerson, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        // what ran out goes with the next one made
        a.Clock.Advance(TimeSpan.FromMinutes(10));
        await a.SignInSteps.IssueAsync(id, "192.0.2.1", a.Clock.GetUtcNow());
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
    }

    [Fact]
    public async Task A_person_who_is_deleted_takes_the_open_steps_with_them()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        await a.SetUpAsync();
        Assert.True((await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip)).Ok);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        await db.ExecAsync("delete from users");
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
    }
}
