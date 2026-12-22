using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Data;

namespace Base.Tests;

/// <summary>
/// An invitation finished with a passkey (decision 788, AUTH-11, AUTH-17, AUTH-07; security critical): the whole ceremony with a software authenticator against the real host and database. The link stays single use, the begin and the finish of a registration are bound to each other
/// and to the link, a finished invitation cannot be finished again, and the recovery codes are shown once and stored as hashes. Throwaway values only.
/// </summary>
public class InvitePasskeyTests
{
    private const string Begin = "/api/passkey/invite/begin";
    private const string Origin = "http://localhost";

    internal static async Task<string> InviteAsync(PasskeyTests.Rig r, RealPerson admin, string name)
    {
        var made = await r.Kit.SendFormAsync("/people/new", admin.Who, ("name", name), ("role", "member"));
        return StartAppKit.InviteTokenOf(made.Html)!;
    }

    internal static Task<HttpResponseMessage> BeginAsync(PasskeyTests.Rig r, string token) => r.Send(Begin, new { token });

    internal static Task<(HttpResponseMessage Response, string Html)> FinishAsync(PasskeyTests.Rig r, string token, string credentialJson) =>
        r.Kit.SendFormAsync($"/invite/{token}", null, ("step", "passkey"), ("credential", credentialJson));

    [Fact]
    public async Task An_invitation_finishes_with_a_passkey_shows_the_recovery_codes_once_stores_them_hashed_and_the_link_is_single_use()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var token = await InviteAsync(r, admin, "carla");

        // the page offers the primary button of the passkey, and the password way under it (the button is shown by script only)
        var (_, visit) = await r.Kit.VisitAsync($"/invite/{token}", null);
        Assert.Contains("<b-passkey", visit);
        Assert.Contains("Create with a passkey", visit);
        Assert.Contains("Use a password instead", StartAppKit.Plain(visit));

        var begin = await BeginAsync(r, token);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var options = await begin.Content.ReadAsStringAsync();
        Assert.Equal("none", JsonDocument.Parse(options).RootElement.GetProperty("attestation").GetString());
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where user_id = (select id from users where name = 'carla') and session_id is null"));

        var done = await FinishAsync(r, token, r.Device.Register(options, Origin));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        var session = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", session), TestContext.Current.CancellationToken)).StatusCode);

        // the codes are on the answer, once; the table holds only their hashes
        var codes = StartAppKit.CodesOf(done.Html);
        Assert.Equal(RecoveryCodes.Count, codes.Length);
        var carla = await r.Db.ScalarAsync<Guid>("select id from users where name = 'carla'");
        Assert.Equal((long)RecoveryCodes.Count, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", carla));
        foreach (var code in codes)
        {
            Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1 and code_hash = $2", carla, RecoveryCodes.Hash(code)));
            Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where code_hash in ($1, $2)", code, RecoveryCodes.Normalize(code)));
        }
        // the person: active, no password, no authenticator, one passkey, a passkey session; the link is used
        Assert.Equal("active  true true passkey", await r.Db.ScalarAsync<string>(
            "select u.state || ' ' || u.password_hash || ' ' || u.no_totp::text || ' ' || u.totp_confirmed::text || ' ' || (select strength from sessions s where s.user_id = u.id limit 1) from users u where u.name = 'carla'"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", carla));
        Assert.Equal(1L, await r.AuditCount("passkey.added"));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from invites where user_id = $1 and used_at is null", carla));

        // single use: the link and the same answer once more are the one dead-link card, and nothing is added
        Assert.Equal(HttpStatusCode.NotFound, (await FinishAsync(r, token, r.Device.Register(options, Origin))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await BeginAsync(r, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync($"/invite/{token}", null)).Response.StatusCode);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", carla));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", carla));

        // the person signs in with the passkey; a password opens nothing for them and the answer is the one of any wrong name (AUTH-08)
        var login = await r.LoginAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var wrong = await r.Kit.SendFormAsync("/sign-in", null, ("user", "carla"), ("password", TestAccounts.Password));
        var unknown = await r.Kit.SendFormAsync("/sign-in", null, ("user", "nobody"), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Equal(unknown.Response.StatusCode, wrong.Response.StatusCode);
    }

    [Fact]
    public async Task A_finish_without_its_own_begin_fails_and_leaves_the_link_open_and_nothing_made()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var carlaToken = await InviteAsync(r, admin, "carla");
        var daveToken = await InviteAsync(r, admin, "dave");

        async Task Refused(HttpResponseMessage response, string token)
        {
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
            Assert.Equal(2L, await r.Sessions());           // the two that were there: the rig's person and the administrator
            Assert.Equal(2L, await r.Db.ScalarAsync<long>("select count(*) from users where state = 'invited'"));
            Assert.True(string.IsNullOrEmpty(StartAppKit.SetCookie(response, StartAppKit.Cookie).Value));
            Assert.Equal(HttpStatusCode.OK, (await r.Kit.VisitAsync($"/invite/{token}", null)).Response.StatusCode);       // the link is still open
        }

        // no begin at all: the options come from a registration of a signed-in person (bound to that session), not from this link
        var other = await r.Send("/api/passkey/register/begin", null, admin.Who.Token);
        var foreign = (await FinishAsync(r, carlaToken, r.Device.Register(await other.Content.ReadAsStringAsync(), Origin)));
        await Refused(foreign.Response, carlaToken);

        // the begin of ANOTHER link: carla answer cannot finish dave invitation
        var carlaOptions = await (await BeginAsync(r, carlaToken)).Content.ReadAsStringAsync();
        var crossed = await FinishAsync(r, daveToken, r.Device.Register(carlaOptions, Origin));
        await Refused(crossed.Response, daveToken);

        // the challenge was used by that try: it works once, also for its own link
        var used = await FinishAsync(r, carlaToken, r.Device.Register(carlaOptions, Origin));
        await Refused(used.Response, carlaToken);

        // a begin and a finish for the same link work, and a begin of a link that does not exist is the one dead-link answer
        Assert.Equal(HttpStatusCode.Forbidden, (await BeginAsync(r, "not-a-link")).StatusCode);
        var fresh = await (await BeginAsync(r, carlaToken)).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await FinishAsync(r, carlaToken, r.Device.Register(fresh, Origin))).Response.StatusCode);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
    }

    [Fact]
    public async Task An_answer_for_another_address_or_a_challenge_that_ran_out_does_not_finish_the_invitation()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var token = await InviteAsync(r, admin, "carla");
        var options = await (await BeginAsync(r, token)).Content.ReadAsStringAsync();
        var wrongOrigin = await FinishAsync(r, token, r.Device.Register(options, Origin, new SoftAuthenticator.Behaviour(Origin: "http://evil.example.com")));
        Assert.NotEqual(HttpStatusCode.OK, wrongOrigin.Response.StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));

        var again = await (await BeginAsync(r, token)).Content.ReadAsStringAsync();
        r.Time.Advance(PasskeyRules.ChallengeLifetime + TimeSpan.FromSeconds(1));
        var late = await FinishAsync(r, token, r.Device.Register(again, Origin));
        Assert.NotEqual(HttpStatusCode.OK, late.Response.StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
        Assert.Equal("invited", await r.Db.ScalarAsync<string>("select state from users where name = 'carla'"));
    }

    /// <summary>A person made by an invitation with a passkey, signed in again with it just now.</summary>
    private static async Task<(TestPerson Who, Guid Id)> PasskeyOnlyAsync(PasskeyTests.Rig r, string name)
    {
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var token = await InviteAsync(r, admin, name);
        var options = await (await BeginAsync(r, token)).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await FinishAsync(r, token, r.Device.Register(options, Origin))).Response.StatusCode);
        var login = await r.LoginAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = PasskeyTests.Rig.CookieOf(login);
        var id = await r.Db.ScalarAsync<Guid>("select id from users where name = $1", name);
        return (new TestPerson(id, cookie, await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(cookie))), id);
    }

    [Fact]
    public async Task A_person_with_a_passkey_only_adds_a_password_inside_the_fresh_window_and_outside_it_is_asked_to_sign_in_with_the_passkey_again()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var (who, id) = await PasskeyOnlyAsync(r, "carla");

        // the page offers to add one (no current password to ask for)
        var (_, page) = await r.Kit.VisitAsync("/account/password", who);
        Assert.DoesNotContain("name=\"current\"", page);
        Assert.Contains("name=\"next\"", page);

        // outside the window of the passkey sign-in: refused, nothing changes
        r.Time.Advance(AccountService.PasswordAddWindow + TimeSpan.FromSeconds(1));
        var late = await r.Kit.SendFormAsync("/account/password", who, ("next", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.Response.StatusCode);
        Assert.Contains("Sign in with the passkey again", StartAppKit.Plain(late.Html));
        Assert.Equal("", await r.Db.ScalarAsync<string>("select password_hash from users where id = $1", id));

        // a passkey sign-in opens the window again
        var again = await r.LoginAsync();
        var fresh = PasskeyTests.Rig.CookieOf(again);
        var freshWho = new TestPerson(id, fresh, await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(fresh)));
        var weak = await r.Kit.SendFormAsync("/account/password", freshWho, ("next", "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.Response.StatusCode);
        var added = await r.Kit.SendFormAsync("/account/password", freshWho, ("next", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.SeeOther, added.Response.StatusCode);
        Assert.NotEqual("", await r.Db.ScalarAsync<string>("select password_hash from users where id = $1", id));
        Assert.Equal(1L, await r.AuditCount("password.added"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", id));          // the other device is signed out, this one stays

        // a second try is a change, which needs the current password
        var twice = await r.Kit.SendFormAsync("/account/password", freshWho, ("next", "another long password 456"));
        Assert.NotEqual(HttpStatusCode.SeeOther, twice.Response.StatusCode);
    }

    [Fact]
    public async Task The_last_passkey_of_a_person_without_a_password_cannot_be_removed()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var (who, id) = await PasskeyOnlyAsync(r, "carla");
        var key = await r.Db.ScalarAsync<Guid>("select id from passkeys where user_id = $1", id);
        var removed = await r.Kit.SendFormAsync($"/account/passkeys/{key}/remove", who);
        Assert.NotEqual(HttpStatusCode.SeeOther, removed.Response.StatusCode);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", id));
    }
}
