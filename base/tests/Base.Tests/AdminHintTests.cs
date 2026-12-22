using System.Net;
using Base.Accounts;

namespace Base.Tests;

/// <summary>
/// The notice to an administrator whose password is all there is (decision 789): shown to a person who holds the admin role, has a password and has neither a passkey nor an authenticator; on the account page and once on the first page after a password sign-in;
/// to nobody else, and never a block. Throwaway values only.
/// </summary>
public class AdminHintTests
{
    private const string Hint = "You are an admin and sign in with a password only.";

    [Theory]
    [InlineData("admin", true, false, false, true)]
    [InlineData("admin", true, true, false, false)]       // a passkey
    [InlineData("admin", true, false, true, false)]       // an authenticator
    [InlineData("admin", false, false, false, false)]     // no password at all (a passkey alone)
    [InlineData("member", true, false, false, false)]     // not an administrator
    public void The_hint_is_for_an_administrator_with_a_password_alone_only(string role, bool password, bool passkey, bool authenticator, bool expected) =>
        Assert.Equal(expected, AdminHint.Applies([role], password, passkey, authenticator));

    [Fact]
    public async Task The_account_page_shows_the_hint_to_an_administrator_with_a_password_alone_and_to_nobody_else_and_the_first_page_after_the_sign_in_carries_it_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SecondFactor = SecondFactorMode.Optional });
        var admin = await kit.AddRealPersonAsync("root", "admin");                       // a real authenticator: no hint
        var alone = await kit.AddRealPersonAsync("ada", "admin");
        var member = await kit.AddRealPersonAsync("bob", "member");
        await db.ExecAsync("update users set no_totp = true where name in ('ada', 'bob')");
        var withKey = await kit.AddRealPersonAsync("eve", "admin");
        await db.ExecAsync("update users set no_totp = true where name = 'eve'");
        await db.ExecAsync("insert into passkeys (id, user_id, credential_id, public_key, sign_count, name, backup_eligible, backed_up, created_at) values ($1, $2, $3, $4, 0, 'Phone', false, false, now())",
            Guid.NewGuid(), withKey.Who.Id, new byte[16], new byte[] { 4, 5, 6 });

        Assert.DoesNotContain(Hint, StartAppKit.Plain((await kit.VisitAsync("/account", admin.Who)).Html));
        var shown = await kit.VisitAsync("/account", alone.Who);
        Assert.Equal(HttpStatusCode.OK, shown.Response.StatusCode);
        Assert.Contains(Hint, StartAppKit.Plain(shown.Html));
        Assert.Contains("Add a passkey", StartAppKit.Plain(shown.Html));
        Assert.DoesNotContain(Hint, StartAppKit.Plain((await kit.VisitAsync("/account", member.Who)).Html));
        Assert.DoesNotContain(Hint, StartAppKit.Plain((await kit.VisitAsync("/account", withKey.Who)).Html));

        // the sign-in itself: the administrator is let in and the first page says so once (a hint, never a block); a member is not told
        var signIn = await kit.SendFormAsync("/sign-in", null, ("user", "ada"), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.SeeOther, signIn.Response.StatusCode);
        Assert.Equal("account.admin_hint", StartAppKit.SetCookie(signIn.Response, "startapp_hint").Value ?? "");
        var memberIn = await kit.SendFormAsync("/sign-in", null, ("user", "bob"), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.SeeOther, memberIn.Response.StatusCode);
        Assert.NotEqual("account.admin_hint", StartAppKit.SetCookie(memberIn.Response, "startapp_hint").Value ?? "");
    }
}
