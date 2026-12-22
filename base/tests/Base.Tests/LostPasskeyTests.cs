using System.Net;
using Base.Accounts;
using Base.Data;

namespace Base.Tests;

/// <summary>
/// The way back for a person who has no password and lost the passkey (AUTH-07, AUTH-17; security critical): the name and one recovery code of the invitation. It works once, only for a person without a password, makes a session whose fresh window is open,
/// and every other answer (a password, an unknown name, a wrong code) is the failure of any wrong sign-in (AUTH-08) that counts toward the lockout (AUTH-05). Throwaway values only.
/// </summary>
public class LostPasskeyTests
{
    private const string Lost = "/sign-in/lost";

    /// <summary>A person made by an invitation with a passkey: their recovery codes, as the page showed them once.</summary>
    private static async Task<string[]> PasskeyOnlyAsync(PasskeyTests.Rig r, RealPerson admin, string name)
    {
        var token = await InvitePasskeyTests.InviteAsync(r, admin, name);
        var options = await (await InvitePasskeyTests.BeginAsync(r, token)).Content.ReadAsStringAsync();
        var done = await InvitePasskeyTests.FinishAsync(r, token, r.Device.Register(options, "http://localhost"));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        return StartAppKit.CodesOf(done.Html);
    }

    [Fact]
    public async Task A_recovery_code_signs_a_person_without_a_password_in_once_opens_the_fresh_window_and_is_written_to_the_history()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var codes = await PasskeyOnlyAsync(r, admin, "carla");
        var id = await r.Db.ScalarAsync<Guid>("select id from users where name = 'carla'");

        // the page is linked from the sign-in page and works without script (a plain form)
        Assert.Contains("Lost your passkey?", StartAppKit.Plain((await r.Kit.VisitAsync("/sign-in", null)).Html));
        var form = (await r.Kit.VisitAsync(Lost, null)).Html;
        Assert.Contains("name=\"code\"", form);
        Assert.Contains("name=\"user\"", form);

        var ok = await r.Kit.SendFormAsync(Lost, null, ("user", "Carla"), ("code", codes[3].ToLowerInvariant()));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Response.StatusCode);
        Assert.Equal("/account", ok.Response.Headers.Location?.OriginalString);
        Assert.Equal("account.lost_passkey_notice", StartAppKit.SetCookie(ok.Response, "startapp_hint").Value ?? "");
        var session = StartAppKit.SetCookie(ok.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Equal(1L, await r.AuditCount("signin.passkey_lost"));
        Assert.Equal((long)RecoveryCodes.Count - 1, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", id));

        // the window is open: a password is added at once, without a passkey sign-in before
        var who = new TestPerson(id, session!, await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(session!)));
        Assert.True(await r.Db.ScalarAsync<bool>("select confirmed_at is not null from sessions where hash = $1", SessionTokens.Hash(session!)));
        var added = await r.Kit.SendFormAsync("/account/password", who, ("next", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.SeeOther, added.Response.StatusCode);

        // the same code works once; and with a password the way is closed for every other code too
        var sessions = await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", id);
        var twice = await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", codes[3]));
        Assert.NotEqual(HttpStatusCode.SeeOther, twice.Response.StatusCode);
        var withPassword = await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", codes[4]));
        Assert.NotEqual(HttpStatusCode.SeeOther, withPassword.Response.StatusCode);
        Assert.Equal(sessions, await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", id));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1 and code_hash = $2", id, RecoveryCodes.Hash(codes[4])));
    }

    [Fact]
    public async Task A_wrong_code_an_unknown_name_and_a_person_with_a_password_all_look_alike_and_a_right_code_of_a_person_with_a_password_is_not_spent()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var codes = await PasskeyOnlyAsync(r, admin, "carla");

        var before = await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = (select id from users where name = 'carla')");
        var unknown = await r.Kit.SendFormAsync(Lost, null, ("user", "nobody"), ("code", codes[0]));
        var wrong = await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", "AAAA-BBBB-CCCC-DDDD"));
        var withPassword = await r.Kit.SendFormAsync(Lost, null, ("user", "root"), ("code", admin.Recovery[0]));       // a right code of a person who has a password
        var anna = await r.Kit.SendFormAsync(Lost, null, ("user", "anna"), ("code", admin.Recovery[1]));              // another person with a password, a code that is not theirs

        foreach (var answer in new[] { unknown, wrong, withPassword, anna })
        {
            Assert.Equal(unknown.Response.StatusCode, answer.Response.StatusCode);
            Assert.NotEqual(HttpStatusCode.SeeOther, answer.Response.StatusCode);
            Assert.Null(StartAppKit.SetCookie(answer.Response, StartAppKit.Cookie).Value);
        }
        Assert.Equal(StartAppKit.Plain(unknown.Html).Trim(), StartAppKit.Plain(wrong.Html).Trim());
        Assert.Equal(StartAppKit.Plain(unknown.Html).Trim(), StartAppKit.Plain(withPassword.Html).Trim().Replace("root", "nobody"));
        Assert.Contains("Sign-in failed", StartAppKit.Plain(wrong.Html));

        // nothing was spent, no session was made for them
        var rootId = await r.Db.ScalarAsync<Guid>("select id from users where name = 'root'");
        Assert.Equal((long)admin.Recovery.Length, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", rootId));
        Assert.Equal((long)RecoveryCodes.Count, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = (select id from users where name = 'carla')"));
        Assert.Equal(before, await r.Db.ScalarAsync<long>("select count(*) from sessions where user_id = (select id from users where name = 'carla')"));
    }

    [Fact]
    public async Task Wrong_codes_count_toward_the_lockout_and_then_a_right_code_waits()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        var codes = await PasskeyOnlyAsync(r, admin, "carla");

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", "AAAA-BBBB-CCCC-DDD" + i))).Response.StatusCode);
        var locked = await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", codes[0]));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.Equal((long)RecoveryCodes.Count, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = (select id from users where name = 'carla')"));

        // after the wait the right code works
        r.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.SeeOther, (await r.Kit.SendFormAsync(Lost, null, ("user", "carla"), ("code", codes[0]))).Response.StatusCode);
    }

    [Fact]
    public async Task Two_removals_of_the_last_two_passkeys_at_once_leave_one_for_a_person_without_a_password()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var admin = await r.Kit.AddRealPersonAsync("root", "admin");
        await PasskeyOnlyAsync(r, admin, "carla");
        var id = await r.Db.ScalarAsync<Guid>("select id from users where name = 'carla'");
        var login = await r.LoginAsync();
        var cookie = PasskeyTests.Rig.CookieOf(login);
        var who = new TestPerson(id, cookie, await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(cookie)));
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync("Second", who: who, device: new SoftAuthenticator())).StatusCode);
        var keys = await r.Db.Data.QueryAsync("select id from passkeys where user_id = $1", rd => rd.GetGuid(0), TestContext.Current.CancellationToken, id);
        Assert.Equal(2, keys.Count);

        // both removals at the same moment: the row of the person is locked, so the second one sees the first and stops at the last way in
        await Task.WhenAll(keys.Select(k => r.Kit.SendFormAsync($"/account/passkeys/{k}/remove", who)));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", id));
    }
}
