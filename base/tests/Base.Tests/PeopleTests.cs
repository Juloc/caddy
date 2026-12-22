using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Base.Tests;

/// <summary>Roles and the management of people: invitation links, one role per person, the last admin, blocking, deleting (AUTH-11, AUTH-12, SEC-03).</summary>
public class PeopleTests
{
    private const string Pw = "purple orchid sunrise";

    private static async Task<(string Token, TestAccounts A, SessionIdentity Admin)> AdminAsync(TestDb db)
    {
        var a = new TestAccounts(db);
        var (_, token, _) = await a.SetUpAsync("jul");
        return (token, a, await a.WhoAsync(token));
    }

    /// <summary>Creates a person and walks through the invitation as that person; returns the session token.</summary>
    private static async Task<(PersonCreated Made, string Token)> JoinAsync(TestAccounts a, SessionIdentity admin, string name, string role)
    {
        var made = await a.People.CreateAsync(admin, name, role, TestAccounts.Ip);
        Assert.True(made.Ok, made.Error?.Code);
        var begun = await a.People.BeginInviteAsync(made.Value.Invite.Token, Pw, TestAccounts.Ip);
        Assert.True(begun.Ok, begun.Error?.Code);
        var done = await a.People.FinishInviteAsync(made.Value.Invite.Token, a.Code(begun.Value.Secret), TestAccounts.Ip, "agent");
        Assert.True(done.Ok, done.Error?.Code);
        a.NextStep();
        return (made.Value, done.Value.Token);
    }

    [Fact]
    public async Task The_first_person_of_the_setup_is_an_admin_and_roles_are_the_list_of_the_app()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, admin) = await AdminAsync(db);
        Assert.Equal(["admin"], admin.Roles);
        Assert.Equal(["admin", "member", "viewer"], a.Roles.All.Select(r => r.Key));
        Assert.False((await a.People.CreateAsync(admin, "anna", "root", TestAccounts.Ip)).Ok);
        Assert.Throws<InvalidOperationException>(() => new AppRoles([new("member", new Localized("Member"))]));                       // no admin
        Assert.Throws<InvalidOperationException>(() => new AppRoles([new("admin", new Localized("A")), new("admin", new Localized("B"))]));   // twice
        Assert.Throws<InvalidOperationException>(() => new AppRoles([new("admin", new Localized("A")), new("Bad Key", new Localized("B"))]));
        Assert.Throws<InvalidOperationException>(() => new AppRoles([.. Enumerable.Range(0, 9).Select(i => new AppRole(i == 0 ? "admin" : "r" + i, new Localized("x")))]));
    }

    [Fact]
    public async Task An_invitation_link_works_once_and_makes_a_person_with_the_chosen_role()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, admin) = await AdminAsync(db);
        var made = (await a.People.CreateAsync(admin, "Anna", "member", TestAccounts.Ip)).Value;
        Assert.Equal("anna", made.Person.Name);
        var token = made.Invite.Token;

        Assert.Equal("anna", (await a.People.CheckInviteAsync(token, TestAccounts.Ip)).Value.User);
        // before the setup is finished the person cannot sign in, whatever they know
        var begun = (await a.People.BeginInviteAsync(token, TestAccounts.Password, TestAccounts.Ip)).Value;
        Assert.False((await a.Service.LoginAsync("anna", TestAccounts.Password, a.Code(begun.Secret), TestAccounts.Ip, "agent")).Ok);
        a.NextStep();
        Assert.False((await a.People.FinishInviteAsync(token, "000000", TestAccounts.Ip, "agent")).Ok);                   // a wrong code finishes nothing
        var done = await a.People.FinishInviteAsync(token, a.Code(begun.Secret), TestAccounts.Ip, "agent");
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(["member"], done.Value.Roles);
        Assert.Equal(["member"], (await a.WhoAsync(done.Value.Token)).Roles);

        // used: the link is dead for every step
        Assert.Equal("invite.invalid", (await a.People.CheckInviteAsync(token, TestAccounts.Ip)).Error!.Code);
        Assert.False((await a.People.BeginInviteAsync(token, TestAccounts.Password, TestAccounts.Ip)).Ok);
        Assert.False((await a.People.FinishInviteAsync(token, a.Code(begun.Secret), TestAccounts.Ip, "agent")).Ok);
        // and the person now signs in with password and code like everybody
        a.NextStep();
        Assert.True((await a.Service.LoginAsync("anna", TestAccounts.Password, a.Code(begun.Secret), TestAccounts.Ip, "agent")).Ok);
    }

    [Fact]
    public async Task An_invitation_runs_out_after_24_hours_and_a_new_link_replaces_the_old_one()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, admin) = await AdminAsync(db);
        var first = (await a.People.CreateAsync(admin, "anna", "member", TestAccounts.Ip)).Value;
        Assert.Equal(TimeSpan.FromHours(24), first.Invite.ExpiresAt - a.Clock.GetUtcNow());
        a.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        Assert.True((await a.People.CheckInviteAsync(first.Invite.Token, TestAccounts.Ip)).Ok);
        a.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False((await a.People.CheckInviteAsync(first.Invite.Token, TestAccounts.Ip)).Ok);
        Assert.False((await a.People.BeginInviteAsync(first.Invite.Token, TestAccounts.Password, TestAccounts.Ip)).Ok);

        var second = (await a.People.ReinviteAsync(admin, first.Person.Id, TestAccounts.Ip)).Value;
        var third = (await a.People.ReinviteAsync(admin, first.Person.Id, TestAccounts.Ip)).Value;
        Assert.False((await a.People.CheckInviteAsync(second.Token, TestAccounts.Ip)).Ok);       // the older link stopped working
        Assert.True((await a.People.CheckInviteAsync(third.Token, TestAccounts.Ip)).Ok);
    }

    [Fact]
    public async Task The_link_is_stored_only_as_a_hash_and_guessing_links_locks()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, admin) = await AdminAsync(db);
        var made = (await a.People.CreateAsync(admin, "anna", "member", TestAccounts.Ip)).Value;
        var stored = await db.ScalarAsync<string>("select token_hash from invites");
        Assert.NotEqual(made.Invite.Token, stored);
        Assert.Equal(SessionTokens.Hash(made.Invite.Token), stored);
        Assert.Equal(43, made.Invite.Token.Length);                       // 256 random bits

        Result<InviteInfo> last = default;
        for (var i = 0; i < 6; i++) last = await a.People.CheckInviteAsync("guess" + i, TestAccounts.Ip);
        Assert.Equal(ErrorKind.TooMany, last.Error!.Kind);
        // even the right link waits while the address is locked
        Assert.Equal(ErrorKind.TooMany, (await a.People.CheckInviteAsync(made.Invite.Token, TestAccounts.Ip)).Error!.Kind);
        Assert.True((await a.People.CheckInviteAsync(made.Invite.Token, "192.0.2.99")).Ok);
    }

    [Fact]
    public async Task The_last_admin_cannot_lose_the_role_be_blocked_or_deleted_and_nobody_acts_on_themselves()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        Assert.Equal("people.last_admin", (await a.People.SetRoleAsync(jul, jul.UserId, "member", TestAccounts.Ip)).Error!.Code);
        Assert.Equal("people.self", (await a.People.SetBlockedAsync(jul, jul.UserId, true, TestAccounts.Ip)).Error!.Code);
        Assert.Equal("people.self", (await a.People.DeleteAsync(TestAccounts.AsCaller(jul), jul.UserId, TestAccounts.Ip)).Error!.Code);

        var (made, token) = await JoinAsync(a, jul, "anna", "admin");
        var anna = await a.WhoAsync(token);
        Assert.True((await a.People.SetRoleAsync(anna, jul.UserId, "member", TestAccounts.Ip)).Ok);       // two admins: one may step down
        // anna is the last one now, whoever asks
        Assert.Equal("people.last_admin", (await a.People.SetRoleAsync(jul, made.Person.Id, "viewer", TestAccounts.Ip)).Error!.Code);
        Assert.Equal("people.last_admin", (await a.People.SetBlockedAsync(jul, made.Person.Id, true, TestAccounts.Ip)).Error!.Code);
        Assert.Equal("people.last_admin", (await a.People.DeleteAsync(TestAccounts.AsCaller(jul), made.Person.Id, TestAccounts.Ip)).Error!.Code);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where 'admin' = any(roles)"));
    }

    [Fact]
    public async Task Deleting_a_person_is_a_critical_step_that_asks_Really()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, _) = await AdminAsync(db);
        var info = new DeletePerson(a.People).Info;
        Assert.Equal("people.delete", info.StepUp);
        Assert.Equal(Danger.Critical, info.Danger);
        // the framework refuses a call without the press of its button before the service runs (the page then asks "Really?"), and the step needs no input of its own to be asked for
        Assert.Equal(StepUpRule.NeededCode, StepUpRule.Needed(info.StepUp!).Code);
    }

    [Fact]
    public async Task Two_admins_stepping_down_at_the_same_moment_leave_one()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        var (made, token) = await JoinAsync(a, jul, "anna", "admin");
        var anna = await a.WhoAsync(token);
        var results = await Task.WhenAll(a.People.SetRoleAsync(jul, anna.UserId, "member", TestAccounts.Ip), a.People.SetRoleAsync(anna, jul.UserId, "member", TestAccounts.Ip));
        Assert.Equal(1, results.Count(r => r.Ok));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where 'admin' = any(roles)"));
    }

    [Fact]
    public async Task Blocking_ends_every_session_and_stops_the_sign_in_until_the_person_is_unblocked()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        var (made, token) = await JoinAsync(a, jul, "anna", "member");
        Assert.NotNull(await a.Sessions.ResolveAsync(token, false));
        Assert.True((await a.People.SetBlockedAsync(jul, made.Person.Id, true, TestAccounts.Ip)).Ok);
        Assert.Null(await a.Sessions.ResolveAsync(token, false));
        Assert.False((await a.Service.LoginAsync("anna", Pw, "123456", TestAccounts.Ip, "agent")).Ok);
        Assert.Equal("blocked", await db.ScalarAsync<string>("select state from users where name = 'anna'"));
        Assert.True((await a.People.SetBlockedAsync(jul, made.Person.Id, false, TestAccounts.Ip)).Ok);
        Assert.Null(await a.Sessions.ResolveAsync(token, false));         // the old session does not come back
    }

    [Fact]
    public async Task A_role_change_applies_to_open_sessions_at_once_and_deleting_removes_the_person()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        var (made, token) = await JoinAsync(a, jul, "anna", "member");
        Assert.True((await a.People.SetRoleAsync(jul, made.Person.Id, "viewer", TestAccounts.Ip)).Ok);
        Assert.Equal(["viewer"], (await a.Sessions.ResolveAsync(token, false))!.Roles);
        Assert.Equal("people.role", (await a.People.SetRoleAsync(jul, made.Person.Id, "root", TestAccounts.Ip)).Error!.Field());
        Assert.True((await a.People.DeleteAsync(TestAccounts.AsCaller(jul), made.Person.Id, TestAccounts.Ip)).Ok);
        Assert.Null(await a.Sessions.ResolveAsync(token, false));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where name = 'anna'"));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where user_id = $1", made.Person.Id));
    }

    [Fact]
    public async Task Changes_to_people_are_written_to_their_history_without_secrets()
    {
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        var (made, _) = await JoinAsync(a, jul, "anna", "member");
        await a.People.SetRoleAsync(jul, made.Person.Id, "viewer", TestAccounts.Ip);
        await a.People.SetBlockedAsync(jul, made.Person.Id, true, TestAccounts.Ip);
        var events = (await a.People.HistoryAsync(made.Person.Id))!;
        Assert.Contains(events, e => e.Event == "person.created" && e.Detail!.Contains("by jul"));
        Assert.Contains(events, e => e.Event == "invite.used");
        Assert.Contains(events, e => e.Event == "person.role" && e.Detail!.Contains("member to viewer"));
        Assert.Contains(events, e => e.Event == "person.blocked");
        Assert.DoesNotContain(events, e => (e.Detail ?? "").Contains(made.Invite.Token) || (e.Detail ?? "").Contains(TestAccounts.Password));
    }

    [Fact]
    public async Task A_new_person_with_the_name_of_a_deleted_one_never_sees_or_claims_the_old_history()
    {
        // the history belongs to a person, not to a name (AUTH-10): sign-ins with their addresses and the calls of an AI stay with the one who made them
        await using var db = await TestDb.CreateAsync();
        var (_, a, jul) = await AdminAsync(db);
        var ct = TestContext.Current.CancellationToken;
        var (old, _) = await JoinAsync(a, jul, "anna", "member");
        await a.Audit.AddAsync("anna", "login.ok", "198.51.100.23", null, ct);              // the old anna signed in from her address
        long call;                                                                            // and her AI changed something she could undo
        await using (var write = await SqlTx.BeginAsync(db.Data, ct))
        {
            call = await a.Audit.AddToolCallAsync(write, "anna", "token", "laptop", "set_item_done", "ok", "198.51.100.23", "do_and_tell", Guid.NewGuid(), null, ct);
            await write.CommitAsync(ct);
        }
        var oldLines = await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'anna'");
        Assert.True(oldLines >= 4);                                                         // created, invited, used, signed in, the call

        Assert.True((await a.People.DeleteAsync(TestAccounts.AsCaller(jul), old.Person.Id, TestAccounts.Ip)).Ok);
        var (fresh, token) = await JoinAsync(a, jul, "anna", "member");
        var who = await a.WhoAsync(token);

        // her own history, and the administrator's view of her, hold only what happened to HER
        var own = await a.Service.HistoryAsync(who, 200, ct);
        Assert.DoesNotContain(own, e => e.Ip == "198.51.100.23" || e.Event is "login.ok" or "tool.call");
        Assert.Contains(own, e => e.Event == "invite.used");
        var seen = (await a.People.HistoryAsync(fresh.Person.Id, ct))!;
        Assert.DoesNotContain(seen, e => e.Ip == "198.51.100.23" || e.Event is "login.ok" or "tool.call");
        Assert.Contains(seen, e => e.Event == "invite.used");

        // and she cannot undo what the old anna's AI did
        await using var tx = await SqlTx.BeginAsync(db.Data, ct);
        Assert.False(await AiChangeStore.ClaimUndoAsync(tx, who.UserId, call, "set_item_done", Guid.NewGuid(), DateTimeOffset.UtcNow, ct));
        await tx.RollbackAsync();

        // the old lines are not lost: the administrators' full history keeps them
        Assert.Contains(await a.Audit.ListAsync(200, ct), e => e.Ip == "198.51.100.23" && e.Event == "login.ok");
    }

    [Fact]
    public async Task With_an_optional_second_factor_an_invitation_can_finish_without_a_code_and_with_a_required_one_the_code_stays_required()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db, secondFactorOptional: true);
        var (_, adminToken, _) = await a.SetUpAsync("jul");
        var admin = await a.WhoAsync(adminToken);
        var made = (await a.People.CreateAsync(admin, "Anna", "member", TestAccounts.Ip)).Value;
        var token = made.Invite.Token;

        Assert.Equal("password.short", (await a.People.BeginInviteAsync(token, "short", TestAccounts.Ip)).Error!.Fields!["password"]);
        Assert.Equal("invited", await db.ScalarAsync<string>("select state from users where name = 'anna'"));
        // "later" before a password was chosen: nothing to finish
        Assert.Equal("setup.order", (await a.People.FinishInviteAsync(token, null, TestAccounts.Ip, "agent", later: true)).Error!.Code);

        Assert.True((await a.People.BeginInviteAsync(token, TestAccounts.Password, TestAccounts.Ip)).Ok);
        var done = await a.People.FinishInviteAsync(token, null, TestAccounts.Ip, "agent", later: true);           // no code anywhere
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(["member"], (await a.WhoAsync(done.Value.Token)).Roles);
        var anna = (await a.Users.FindByNameAsync("anna"))!;
        Assert.True(anna.NoTotp && anna.TotpConfirmed);
        Assert.Equal("active", anna.State);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", anna.Id));       // the codes shown in step 1 go: no authenticator was set up for them
        Assert.NotNull((await a.Service.BeginLoginAsync("anna", TestAccounts.Password, TestAccounts.Ip)).Value.Done);   // and signs in by the password alone

        // used: the link is dead
        Assert.Equal("invite.invalid", (await a.People.FinishInviteAsync(token, null, TestAccounts.Ip, "agent", later: true)).Error!.Code);
        Assert.Equal("invite.invalid", (await a.People.CheckInviteAsync(token, TestAccounts.Ip)).Error!.Code);

        // a required second factor refuses "later": the link stays open, the person stays invited, and the code stays required
        await using var db2 = await TestDb.CreateAsync();
        var strict = new TestAccounts(db2);
        var (_, strictToken, _) = await strict.SetUpAsync("jul");
        var link = (await strict.People.CreateAsync(await strict.WhoAsync(strictToken), "Bob", "member", TestAccounts.Ip)).Value.Invite.Token;
        var begun = (await strict.People.BeginInviteAsync(link, TestAccounts.Password, TestAccounts.Ip)).Value;
        Assert.Equal("invite.order", (await strict.People.FinishInviteAsync(link, null, TestAccounts.Ip, "agent", later: true)).Error!.Code);
        Assert.Equal("invited", await db2.ScalarAsync<string>("select state from users where name = 'bob'"));
        Assert.Equal("totp.wrong", (await strict.People.FinishInviteAsync(link, "000000", TestAccounts.Ip, "agent")).Error!.Code);
        Assert.True((await strict.People.CheckInviteAsync(link, TestAccounts.Ip)).Ok);
        Assert.True((await strict.People.FinishInviteAsync(link, strict.Code(begun.Secret), TestAccounts.Ip, "agent")).Ok);
        Assert.False((await strict.Users.FindByNameAsync("bob"))!.NoTotp);
    }
}

internal static class ErrorExtensions
{
    /// <summary>The code of the first wrong field, or the code of the error.</summary>
    public static string Field(this Error e) => e.Fields?.Values.FirstOrDefault() ?? e.Code;
}
