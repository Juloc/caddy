using System.Net;
using Base.Accounts;

namespace Base.Tests;

/// <summary>
/// The sign-in of a person who was imported with an old password (decision 757, AUTH-06), through the pages of the start app: the right old password answers with the setup card of the invitation (the key, the codes once, the field) and a pending step of the purpose
/// "setup" in its cookie; the session exists only after the first right code. Throwaway values only.
/// </summary>
public partial class DoorPageTests
{
    private const string OldPassword = "old password from the other system";

    private static async Task<Guid> ImportAsync(StartAppKit kit, string name = "ada", string role = "member", bool blocked = false)
    {
        var made = await kit.Accounts.Import.ImportAsync(name, TestAccounts.LegacyHash(OldPassword), role, blocked);
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    [Fact]
    public async Task An_imported_person_signs_in_with_the_old_password_into_the_setup_of_the_invitation_and_gets_a_session_only_with_the_first_code()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await ImportAsync(kit);

        // the sign-in page is there (an account exists), not the setup
        var page = await kit.Client.SendAsync(Get(kit, "/sign-in"));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        // the right old password: the answer is the setup card itself, the pending step in its cookie, and no session
        var (first, html) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "ada"), ("password", OldPassword), ("next", "/?after=abc"))));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Null(StartAppKit.SetCookie(first, StartAppKit.Cookie).Value);
        Assert.Equal(0L, await Sessions(db));
        var (step, header) = StartAppKit.SetCookie(first, StepCookie);
        Assert.False(string.IsNullOrEmpty(step));
        var lower = header!.ToLowerInvariant();
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("path=/sign-in", lower);
        Assert.Contains("max-age=900", lower);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sign_in_steps where purpose = 'setup'"));
        Assert.StartsWith("argon2id$", await db.ScalarAsync<string>("select password_hash from users"));

        // the same card as the invitation's second step: the key (text and QR), the recovery codes, the box, the field; posting to the setup page; nothing of the password or the token
        var secret = StartAppKit.SecretOf(html);
        Assert.NotNull(secret);
        Assert.Matches("<path d=\"[^\"]+\" fill=\"#000\">", html);
        Assert.Equal(RecoveryCodes.Count, StartAppKit.CodesOf(html).Length);
        Assert.Contains("aria-label=\"Step 2 of 2\"", html);
        Assert.Contains("name=\"saved\"", html);
        Assert.Contains("name=\"totp\"", html);
        Assert.Contains("<form class=\"auth-form\" method=\"post\" action=\"/sign-in/setup\">", html);
        Assert.Equal("/?after=abc", HiddenFields(html)["next"]);
        Assert.DoesNotContain(OldPassword, html);
        Assert.DoesNotContain(step!, html);
        var cookie = StepCookie + "=" + step;

        // a visit shows the field only: the key and the codes were shown once; without the cookie the page leads back to the sign-in
        var (visit, visitHtml) = await Send(kit, Get(kit, "/sign-in/setup", cookie));
        Assert.Equal(HttpStatusCode.OK, visit.StatusCode);
        Assert.Null(StartAppKit.SecretOf(visitHtml));
        Assert.Empty(StartAppKit.CodesOf(visitHtml));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(Get(kit, "/sign-in/setup"))).StatusCode);

        // "I have kept the codes" is asked first; a wrong code stands at its field; no session either way
        kit.Accounts.NextStep();
        var unsaved = await Send(kit, Post(kit, "/sign-in/setup", Fields(("totp", kit.Accounts.Code(secret!))), cookie: cookie));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsaved.Response.StatusCode);
        var wrong = await Send(kit, Post(kit, "/sign-in/setup", Fields(("saved", "1"), ("totp", "000000")), cookie: cookie));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The code is not right.", wrong.Html);
        Assert.Null(StartAppKit.SecretOf(wrong.Html));
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users where imported"));

        // the first right code: the session, the way on, the step used up, a normal person from now on
        var done = await kit.Client.SendAsync(Post(kit, "/sign-in/setup", Fields(("saved", "1"), ("totp", kit.Accounts.Code(secret!)), ("next", "/?after=abc")), cookie: cookie));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("/?after=abc", done.Headers.Location!.OriginalString);
        var session = StartAppKit.SetCookie(done, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Equal(1L, await Sessions(db));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users where imported"));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", session), TestContext.Current.CancellationToken)).StatusCode);

        // the same cookie again does nothing; the next sign-in is password and code
        var again = await kit.Client.SendAsync(Post(kit, "/sign-in/setup", Fields(("saved", "1"), ("totp", kit.Accounts.Code(secret!))), cookie: cookie));
        Assert.NotEqual(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1L, await Sessions(db));
        kit.Accounts.NextStep();
        var next = await SendFull(kit, SignInFields("ada", OldPassword, kit.Accounts.Code(secret!)));
        Assert.Equal(HttpStatusCode.SeeOther, next.Response.StatusCode);
        Assert.False(string.IsNullOrEmpty(CookieValue(next.Response)));
    }

    [Fact]
    public async Task A_wrong_old_password_and_a_blocked_import_answer_like_any_failed_sign_in_and_make_no_step()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit, "jul");                                      // first: the first setup is closed once an imported person is there
        await ImportAsync(kit, "ada");
        await ImportAsync(kit, "bob", blocked: true);

        var (wrong, wrongHtml) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "ada"), ("password", "wrong password 123"))));
        var (blocked, blockedHtml) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "bob"), ("password", OldPassword))));
        var (normal, normalHtml) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "jul"), ("password", "wrong password 123"))));
        var (unknown, unknownHtml) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "nobody"), ("password", "wrong password 123"))));
        foreach (var (response, html) in new[] { (wrong, wrongHtml), (blocked, blockedHtml), (unknown, unknownHtml) })
        {
            Assert.Equal(normal.StatusCode, response.StatusCode);
            Assert.Equal(Notice(normalHtml), Notice(html));
            Assert.Null(StartAppKit.SetCookie(response, StepCookie).Value);
            Assert.Null(StartAppKit.SecretOf(html));
        }
        Assert.Equal(0L, await Steps(db));
        Assert.Equal(0L, await Sessions(db));
        Assert.StartsWith(LegacyHashes.AspNetIdentity, await db.ScalarAsync<string>("select password_hash from users where name = 'bob'"));
        Assert.StartsWith(LegacyHashes.AspNetIdentity, await db.ScalarAsync<string>("select password_hash from users where name = 'ada'"));
    }

    [Fact]
    public async Task The_setup_step_ends_with_its_tries_and_its_time_and_is_no_step_of_the_second_step_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await ImportAsync(kit);

        var (first, html) = await Send(kit, Post(kit, "/sign-in", Fields(("user", "ada"), ("password", OldPassword))));
        var secret = StartAppKit.SecretOf(html)!;
        var cookie = StepCookie + "=" + StartAppKit.SetCookie(first, StepCookie).Value;

        // the page of the code of a confirmed person does not take it
        var asCode = await kit.Client.SendAsync(Get(kit, "/sign-in/code", cookie));
        Assert.Equal(HttpStatusCode.SeeOther, asCode.StatusCode);
        Assert.Equal("/sign-in", asCode.Headers.Location!.OriginalString);
        var asCodePost = await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", kit.Accounts.Code(secret))), cookie: cookie));
        Assert.Equal(0L, await Sessions(db));
        Assert.NotEqual(HttpStatusCode.OK, asCodePost.StatusCode);

        // after its time the right code does nothing, and the person is led back to the start
        kit.Accounts.Clock.Advance(SignInStepStore.SetupLifetime + TimeSpan.FromMinutes(1));
        var late = await kit.Client.SendAsync(Post(kit, "/sign-in/setup", Fields(("saved", "1"), ("totp", kit.Accounts.Code(secret))), cookie: cookie));
        Assert.Equal(HttpStatusCode.SeeOther, late.StatusCode);
        Assert.Equal("/sign-in", late.Headers.Location!.OriginalString);
        Assert.Equal(0L, await Sessions(db));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users where imported"));
    }
}
