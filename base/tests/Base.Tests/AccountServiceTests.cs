using Base.Accounts;

namespace Base.Tests;

/// <summary>First setup, sign-in and the account of a person, against a real database.</summary>
public class AccountServiceTests
{
    [Fact]
    public async Task The_first_account_needs_the_setup_code_from_the_log()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        Assert.True(await a.Service.SetupNeededAsync());

        var wrong = await a.Service.BeginSetupAsync("WRONG-CODE-0000", "jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal("setup.code", wrong.Error!.Code);
        Assert.Equal(403, wrong.Error.Status);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users"));

        await a.SetUpAsync();
        Assert.False(await a.Service.SetupNeededAsync());
        var again = await a.Service.BeginSetupAsync(a.SetupCode.Value, "eve", TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal("setup.done", again.Error!.Code);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users"));
    }

    [Fact]
    public async Task Setup_refuses_weak_input_and_guessing_the_code_locks()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        Assert.Equal("account.name", (await a.Service.BeginSetupAsync(a.SetupCode.Value, "no spaces", TestAccounts.Password, TestAccounts.Ip)).Error!.Code);
        var weak = await a.Service.BeginSetupAsync(a.SetupCode.Value, "jul", "short", TestAccounts.Ip);
        Assert.Equal("password.short", weak.Error!.Code);
        Assert.Equal("password.short", weak.Error.Fields!["password"]);

        for (var i = 0; i < 5; i++) await a.Service.BeginSetupAsync("nope", "jul", TestAccounts.Password, "192.0.2.99");
        var locked = await a.Service.BeginSetupAsync(a.SetupCode.Value, "jul", TestAccounts.Password, "192.0.2.99");
        Assert.Equal(429, locked.Error!.Status);
        Assert.True(locked.Error.RetryAfter > 0);
    }

    [Fact]
    public async Task Nothing_in_the_database_can_be_used_to_sign_in()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, recovery) = await a.SetUpAsync();

        Assert.StartsWith("argon2id$", await db.ScalarAsync<string>("select password_hash from users"));
        var storedSecret = await db.ScalarAsync<string>("select totp_secret from users");
        Assert.NotEqual(secret, storedSecret);
        Assert.DoesNotContain(secret, storedSecret);                                      // encrypted, the key is not in the database
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes where code_hash = any($1)", (object)recovery));
        Assert.Equal((long)RecoveryCodes.Count, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
    }

    [Fact]
    public async Task Sign_in_needs_password_and_second_factor_and_fails_the_same_way_for_every_reason()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();
        a.NextStep();

        var wrongPassword = await a.Service.LoginAsync("jul", "wrong password 123", a.Code(secret), TestAccounts.Ip, null);
        var wrongCode = await a.Service.LoginAsync("jul", TestAccounts.Password, "000000", TestAccounts.Ip, null);
        var noCode = await a.Service.LoginAsync("jul", TestAccounts.Password, null, TestAccounts.Ip, null);
        var unknown = await a.Service.LoginAsync("nobody", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, null);
        foreach (var r in new[] { wrongPassword, wrongCode, noCode, unknown })
        {
            Assert.Equal("auth.failed", r.Error!.Code);
            Assert.Equal(401, r.Error.Status);
            Assert.Equal(wrongPassword.Error!.Message, r.Error.Message);
        }

        var ok = await a.Service.LoginAsync(" JUL ", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, "agent");
        Assert.True(ok.Ok, ok.Error?.Code);
        Assert.Equal("jul", ok.Value.User);
        Assert.Contains(Roles.Admin, ok.Value.Roles);
    }

    [Fact]
    public async Task A_one_time_code_works_once_also_for_two_requests_at_once()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();

        // the code of the setup is spent
        Assert.Equal("auth.failed", (await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, null)).Error!.Code);

        a.NextStep();
        var code = a.Code(secret);
        var both = await Task.WhenAll(a.Service.LoginAsync("jul", TestAccounts.Password, code, "192.0.2.1", null), a.Service.LoginAsync("jul", TestAccounts.Password, code, "192.0.2.2", null));
        Assert.Single(both, r => r.Ok);
    }

    [Fact]
    public async Task A_recovery_code_signs_in_once()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (_, _, recovery) = await a.SetUpAsync();

        var first = await a.Service.LoginAsync("jul", TestAccounts.Password, recovery[0].ToLowerInvariant(), TestAccounts.Ip, null);
        Assert.True(first.Ok, first.Error?.Code);
        Assert.Equal(RecoveryCodes.Count - 1, first.Value.RecoveryLeft);
        var second = await a.Service.LoginAsync("jul", TestAccounts.Password, recovery[0], TestAccounts.Ip, null);
        Assert.Equal("auth.failed", second.Error!.Code);
    }

    [Fact]
    public async Task Wrong_attempts_lock_the_account_even_for_the_right_password()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, _, _) = await a.SetUpAsync();
        a.NextStep();

        for (var i = 0; i < 5; i++)
            Assert.Equal(401, (await a.Service.LoginAsync("jul", "wrong password 123", "000000", "192.0.2." + (20 + i), null)).Error!.Status);     // from changing addresses
        var locked = await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), "192.0.2.50", null);
        Assert.Equal(429, locked.Error!.Status);
        Assert.InRange(locked.Error.RetryAfter, 1, 30);

        a.Clock.Advance(TimeSpan.FromSeconds(31));
        var ok = await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), "192.0.2.50", null);
        Assert.True(ok.Ok, ok.Error?.Code);
    }

    [Fact]
    public async Task Changing_the_password_needs_the_current_one_and_signs_out_the_other_devices()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, token, _) = await a.SetUpAsync();
        a.NextStep();
        var other = await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, null);
        var me = (await a.Sessions.ResolveAsync(token, rotate: false))!;

        Assert.Equal("password.current", (await a.Service.ChangePasswordAsync(me, "not my password", "another good password", TestAccounts.Ip)).Error!.Code);
        Assert.Equal("password.short", (await a.Service.ChangePasswordAsync(me, TestAccounts.Password, "short", TestAccounts.Ip)).Error!.Code);
        Assert.Equal("password.same", (await a.Service.ChangePasswordAsync(me, TestAccounts.Password, TestAccounts.Password, TestAccounts.Ip)).Error!.Code);

        Assert.True((await a.Service.ChangePasswordAsync(me, TestAccounts.Password, "another good password", TestAccounts.Ip)).Ok);
        Assert.NotNull(await a.Sessions.ResolveAsync(token, rotate: false));                       // this device stays
        Assert.Null(await a.Sessions.ResolveAsync(other.Value.Token, rotate: false));              // the other one is out

        a.NextStep();
        Assert.Equal("auth.failed", (await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, null)).Error!.Code);
        a.NextStep();
        Assert.True((await a.Service.LoginAsync("jul", "another good password", a.Code(secret), TestAccounts.Ip, null)).Ok);
    }

    [Fact]
    public async Task A_new_authenticator_replaces_the_old_one_and_the_recovery_codes()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (oldSecret, token, oldRecovery) = await a.SetUpAsync();
        var me = (await a.Sessions.ResolveAsync(token, rotate: false))!;

        Assert.Equal("password.current", (await a.Service.BeginTotpChangeAsync(me, "not my password", TestAccounts.Ip)).Error!.Code);
        Assert.Equal("totp.expired", (await a.Service.FinishTotpChangeAsync(me, "123456", TestAccounts.Ip)).Error!.Code);

        var begin = await a.Service.BeginTotpChangeAsync(me, TestAccounts.Password, TestAccounts.Ip);
        Assert.True(begin.Ok);
        Assert.Contains("issuer=Test%20App", begin.Value.Uri);
        Assert.Equal("totp.wrong", (await a.Service.FinishTotpChangeAsync(me, "000000", TestAccounts.Ip)).Error!.Code);
        var finish = await a.Service.FinishTotpChangeAsync(me, a.Code(begin.Value.Secret), TestAccounts.Ip);
        Assert.True(finish.Ok, finish.Error?.Code);
        Assert.Equal(RecoveryCodes.Count, finish.Value.Length);

        a.NextStep();
        Assert.Equal("auth.failed", (await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(oldSecret), TestAccounts.Ip, null)).Error!.Code);
        Assert.Equal("auth.failed", (await a.Service.LoginAsync("jul", TestAccounts.Password, oldRecovery[0], TestAccounts.Ip, null)).Error!.Code);
        Assert.True((await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(begin.Value.Secret), TestAccounts.Ip, null)).Ok);

        // a requested key that nobody confirmed runs out
        var late = await a.Service.BeginTotpChangeAsync(me, TestAccounts.Password, TestAccounts.Ip);
        a.Clock.Advance(AccountService.TotpChangeLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("totp.expired", (await a.Service.FinishTotpChangeAsync(me, a.Code(late.Value.Secret), TestAccounts.Ip)).Error!.Code);
    }

    [Fact]
    public async Task What_happens_to_an_account_is_written_to_its_history_without_secrets()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (secret, token, _) = await a.SetUpAsync();
        var me = (await a.Sessions.ResolveAsync(token, rotate: false))!;
        await a.Service.LoginAsync("jul", "wrong password 123", "000000", TestAccounts.Ip, null);
        await a.Service.ChangePasswordAsync(me, TestAccounts.Password, "another good password", TestAccounts.Ip);
        await a.Service.LogoutAsync(me, TestAccounts.Ip);

        var events = (await a.Service.HistoryAsync(me)).Select(e => e.Event).ToArray();
        Assert.Equal(["logout", "password.changed", "login.failed", "setup.done"], events);
        var all = string.Join(' ', (await a.Audit.ListAsync(100)).Select(e => e.Event + e.Detail + e.Ip));
        Assert.DoesNotContain(secret, all);
        Assert.DoesNotContain("password 123", all);
        Assert.Null(await a.Sessions.ResolveAsync(token, rotate: false));
    }

    [Fact]
    public async Task A_hub_person_takes_the_plain_name_at_a_later_sign_in_once_a_local_account_of_that_name_is_gone()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;
        await a.NoAuthenticatorPersonAsync("x");
        Assert.True((await a.Hub.SignInAsync(new HubIdentity("sub-boss", "sid-0", "boss", "admin"), TestAccounts.Ip, "test agent", ct)).Ok);
        var first = await a.Hub.SignInAsync(new HubIdentity("sub-x", "sid-1", "x", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.Equal("x-2", first.Value.User);

        // (b) the local account is still there: the name stays, nothing is written
        Assert.True((await a.Hub.SignInAsync(new HubIdentity("sub-x", "sid-2", "x", "member"), TestAccounts.Ip, "test agent", ct)).Ok);
        Assert.Equal("x-2", (await a.Users.FindByHubSubAsync("sub-x", ct))!.Name);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'person.renamed'"));

        // (c) the local account is never renamed
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users where name = 'x' and hub_sub is null"));

        // (a) the local account is deleted: the next sign-in gives the plain name, one line says so
        await db.ExecAsync("delete from users where name = 'x' and hub_sub is null");
        var again = await a.Hub.SignInAsync(new HubIdentity("sub-x", "sid-3", "x", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(again.Ok);
        Assert.Equal("x", again.Value.User);
        Assert.Equal("x", (await a.Users.FindByHubSubAsync("sub-x", ct))!.Name);
        Assert.Equal("by the central sign-in, x-2 to x", await db.ScalarAsync<string>("select detail from account_audit where event = 'person.renamed' and user_name = 'x'"));
    }

    [Fact]
    public async Task A_local_account_is_never_renamed_by_the_rename_of_a_hub_person()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;
        await a.NoAuthenticatorPersonAsync("local-one");
        var local = (await a.Users.FindByNameAsync("local-one", ct))!;
        Assert.False(await a.Users.TryRenameHubPersonAsync(local.Id, "other", ct));
        Assert.Equal("local-one", (await a.Users.FindByNameAsync("local-one", ct))!.Name);
    }

    [Fact]
    public async Task The_hub_decides_the_role_also_of_the_last_administrator_and_open_sessions_get_it_at_once()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;
        var first = await a.Hub.SignInAsync(new HubIdentity("sub-anna", "sid-1", "anna", "admin"), TestAccounts.Ip, "test agent", ct);
        Assert.True(first.Ok);
        Assert.Equal(["admin"], (await a.WhoAsync(first.Value.Token)).Roles);

        // the only active administrator: the hub says member, and the hub decides (decision 384, owner of 7 December 2026): the role changes, the sign-in works
        var again = await a.Hub.SignInAsync(new HubIdentity("sub-anna", "sid-2", "anna", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(again.Ok);
        Assert.Equal(["member"], again.Value.Roles);
        Assert.Equal("member", (await a.Users.FindByHubSubAsync("sub-anna", ct))!.Role);
        Assert.Equal(0L, await a.Users.CountActiveAdminsAsync(ct));

        // the session that was open before has the new role at once
        Assert.Equal(["member"], (await a.WhoAsync(first.Value.Token)).Roles);

        // the history says so, and nothing says that a role was kept
        var detail = await db.ScalarAsync<string>("select detail from account_audit where event = 'person.role' and user_name = 'anna'");
        Assert.Equal("by the central sign-in, admin to member", detail);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'hub.role_kept'"));
    }

    [Fact]
    public async Task When_the_hub_took_admin_from_the_last_administrator_only_the_role_admin_comes_in_from_the_hub_until_one_exists()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;
        await a.Hub.SignInAsync(new HubIdentity("sub-anna", "sid-1", "anna", "admin"), TestAccounts.Ip, "test agent", ct);
        await a.Hub.SignInAsync(new HubIdentity("sub-anna", "sid-2", "anna", "member"), TestAccounts.Ip, "test agent", ct);      // the hub demotes the last administrator
        Assert.Equal(0L, await a.Users.CountActiveAdminsAsync(ct));

        // AUTH-09 holds again: another person without the role admin is refused and made nobody
        var refused = await a.Hub.SignInAsync(new HubIdentity("sub-bert", "sid-3", "bert", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.False(refused.Ok);
        Assert.Equal("hub.no_admin_yet", refused.Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users where hub_sub = 'sub-bert'"));

        // a person the hub gives the role admin is let in and is the administrator; then the others come in with their roles again
        var admin = await a.Hub.SignInAsync(new HubIdentity("sub-cora", "sid-4", "cora", "admin"), TestAccounts.Ip, "test agent", ct);
        Assert.True(admin.Ok);
        Assert.Equal(1L, await a.Users.CountActiveAdminsAsync(ct));
        var bert = await a.Hub.SignInAsync(new HubIdentity("sub-bert", "sid-5", "bert", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(bert.Ok);

        // the protection of AUTH-12 inside the app stays: the people page cannot take the role from the last administrator
        var cora = (await a.Users.FindByHubSubAsync("sub-cora", ct))!;
        Assert.False(await a.Users.TrySetRoleAsync(cora.Id, "member", ct));
    }

    [Fact]
    public async Task While_no_administrator_exists_a_central_sign_in_needs_the_role_admin_and_nobody_else_is_made_a_person()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;

        // a fresh app that the hub's installer linked: the hub gives the first person a role of the app, but not admin, so nothing is made
        foreach (var role in new[] { "member", "viewer" })
        {
            var refused = await a.Hub.SignInAsync(new HubIdentity("sub-mia", "sid-1", "mia", role), TestAccounts.Ip, "test agent", ct);
            Assert.False(refused.Ok);
            Assert.Equal("hub.no_admin_yet", refused.Error!.Code);
        }
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'hub.refused' and detail = 'no administrator yet'"));
        Assert.True(await a.Service.SetupNeededAsync(ct));                                                     // the app is still fresh: the setup code still works

        // the owner of the hub arrives with the role admin: the first person, and the administrator
        var first = await a.Hub.SignInAsync(new HubIdentity("sub-owner", "sid-2", "owner", "admin"), TestAccounts.Ip, "test agent", ct);
        Assert.True(first.Ok);
        Assert.Equal(["admin"], first.Value.Roles);
        Assert.Equal("admin", (await a.Users.FindByHubSubAsync("sub-owner", ct))!.Role);
        Assert.Equal(1L, await a.Users.CountActiveAdminsAsync(ct));
        Assert.False(await a.Service.SetupNeededAsync(ct));

        // from then on the people the owner gave a role come in with it
        var member = await a.Hub.SignInAsync(new HubIdentity("sub-mia", "sid-3", "mia", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(member.Ok);
        Assert.Equal(["member"], member.Value.Roles);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from users"));

        // and when the last administrator is gone again (blocked), the rule is the same as for a fresh app: no new person without the role admin
        await a.Users.SetStateAsync((await a.Users.FindByHubSubAsync("sub-owner", ct))!.Id, PersonState.Blocked, ct);
        var late = await a.Hub.SignInAsync(new HubIdentity("sub-ben", "sid-4", "ben", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.Equal("hub.no_admin_yet", late.Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users where hub_sub = 'sub-ben'"));
    }

    [Fact]
    public async Task An_active_administrator_who_signs_in_by_password_counts_so_a_central_sign_in_with_another_role_works_and_a_begun_setup_does_not_count()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var ct = TestContext.Current.CancellationToken;

        // a setup that was begun and not finished is no administrator: nobody can sign in with it, so a central person without the role admin is still refused
        Assert.True((await a.Service.BeginSetupAsync(a.SetupCode.Value, "jul", TestAccounts.Password, TestAccounts.Ip)).Ok);
        var early = await a.Hub.SignInAsync(new HubIdentity("sub-mia", "sid-1", "mia", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.Equal("hub.no_admin_yet", early.Error!.Code);

        // a finished setup is an active administrator of the app's own sign-in: the rule is about whether somebody administers, not about where they came from
        var (_, token, _) = await a.SetUpAsync();
        Assert.NotNull(token);
        Assert.Equal(1L, await a.Users.CountActiveAdminsAsync(ct));
        var member = await a.Hub.SignInAsync(new HubIdentity("sub-mia", "sid-2", "mia", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(member.Ok);
        Assert.Equal(["member"], member.Value.Roles);
    }

    [Fact]
    public async Task Setup_stays_closed_while_a_person_of_the_hub_is_the_only_account()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        Assert.True(await a.Service.SetupNeededAsync());

        // a begun setup (no confirmed authenticator yet) does not close it
        var begin = await a.Service.BeginSetupAsync(a.SetupCode.Value, "jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.True(begin.Ok);
        Assert.True(await a.Service.SetupNeededAsync());
        await db.ExecAsync("delete from users");

        // a person of the hub alone is an account that can sign in
        Assert.True((await a.Hub.SignInAsync(new HubIdentity("sub-anna", "sid-1", "anna", "admin"), TestAccounts.Ip, "test agent")).Ok);
        Assert.False(await a.Service.SetupNeededAsync());
        var refused = await a.Service.BeginSetupAsync(a.SetupCode.Value, "eve", TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal("setup.done", refused.Error!.Code);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users"));
    }

    // ---- BaseAppOptions.SecondFactor (AUTH-06, decisions 769 and 789) ----

    [Fact]
    public async Task With_an_optional_second_factor_a_right_password_alone_signs_any_person_without_an_authenticator_in_an_administrator_too_and_a_person_with_one_is_still_asked()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db, secondFactorOptional: true);
        var (secret, _, _) = await a.SetUpAsync();                                    // jul has an authenticator
        await a.NoAuthenticatorPersonAsync("ada", Roles.Admin);                         // an administrator too (decision 789)
        a.NextStep();

        var ada = await a.Service.BeginLoginAsync("ada", TestAccounts.Password, TestAccounts.Ip, userAgent: "agent");
        Assert.True(ada.Ok, ada.Error?.Code);
        Assert.Null(ada.Value.StepToken);
        Assert.NotNull(ada.Value.Done);                                               // a session at once
        Assert.Contains(Roles.Admin, ada.Value.Done!.Roles);
        Assert.Equal("ada", (await a.WhoAsync(ada.Value.Done!.Token)).UserName);
        Assert.Contains(await a.Audit.ListForUserAsync((await a.Users.FindByNameAsync("ada"))!.Id, 10), e => e.Event == "login.ok");

        var sessions = await db.ScalarAsync<long>("select count(*) from sessions");
        var jul = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.True(jul.Ok, jul.Error?.Code);
        Assert.Null(jul.Value.Done);                                                  // only the pending step, no session
        Assert.NotNull(jul.Value.StepToken);
        Assert.Equal(sessions, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.True((await a.Service.FinishLoginAsync(jul.Value.StepToken, a.Code(secret), TestAccounts.Ip, "agent")).Ok);
    }

    [Fact]
    public async Task With_a_required_second_factor_a_person_without_an_authenticator_cannot_sign_in_at_all()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);                                                 // the default: a second factor is always required
        await a.NoAuthenticatorPersonAsync("ada");

        var ada = await a.Service.BeginLoginAsync("ada", TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal("auth.failed", ada.Error!.Code);
        Assert.Equal(401, ada.Error.Status);
        Assert.Equal("auth.failed", (await a.Service.LoginAsync("ada", TestAccounts.Password, "000000", TestAccounts.Ip, null)).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
    }

    [Fact]
    public async Task With_an_optional_second_factor_a_wrong_password_answers_alike_and_counts_toward_the_lockout()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db, secondFactorOptional: true);
        await a.NoAuthenticatorPersonAsync("ada");

        var wrong = await a.Service.BeginLoginAsync("ada", "wrong password 123", TestAccounts.Ip);
        var unknown = await a.Service.BeginLoginAsync("nobody", TestAccounts.Password, TestAccounts.Ip);
        foreach (var r in new[] { wrong, unknown })
        {
            Assert.Equal("auth.failed", r.Error!.Code);
            Assert.Equal(401, r.Error.Status);
            Assert.Equal(wrong.Error!.Message, r.Error.Message);
        }

        for (var i = 0; i < 4; i++) Assert.Equal(401, (await a.Service.BeginLoginAsync("ada", "wrong password 123", "192.0.2." + (20 + i))).Error!.Status);     // from changing addresses
        var locked = await a.Service.BeginLoginAsync("ada", TestAccounts.Password, "192.0.2.50");
        Assert.Equal(429, locked.Error!.Status);                                      // even the right password waits
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
        a.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.True((await a.Service.BeginLoginAsync("ada", TestAccounts.Password, "192.0.2.50")).Value.Done is not null);
    }

    [Fact]
    public async Task With_an_optional_second_factor_the_authenticator_goes_with_the_current_password_and_comes_back_and_with_a_required_one_the_last_factor_stays()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db, secondFactorOptional: true);
        var (secret, token, _) = await a.SetUpAsync();
        var other = await a.Sessions.CreateAsync((await a.Users.FindByNameAsync("jul"))!.Id, TestAccounts.Ip, "other", confirmedAt: a.Clock.GetUtcNow());
        var who = await a.WhoAsync(token);

        // the current password is asked: a wrong one removes nothing
        Assert.Equal("password.current", (await a.Service.RemoveTotpAsync(who, "not the password", TestAccounts.Ip)).Error!.Code);
        Assert.False((await a.Users.FindByNameAsync("jul"))!.NoTotp);

        Assert.True((await a.Service.RemoveTotpAsync(who, TestAccounts.Password, TestAccounts.Ip)).Ok);
        var jul = (await a.Users.FindByNameAsync("jul"))!;
        Assert.True(jul.NoTotp);
        Assert.True(jul.TotpConfirmed);                                                                    // the person can still sign in
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
        Assert.Null(await a.Sessions.ResolveAsync(other, rotate: false));                                  // the other devices are signed out (AUTH-10)
        Assert.NotNull(await a.Sessions.ResolveAsync(token, rotate: false));
        Assert.Contains(await a.Audit.ListForUserAsync(jul.Id, 10), e => e.Event == "totp.removed");
        Assert.Equal("conflict", (await a.Service.RemoveTotpAsync(who, TestAccounts.Password, TestAccounts.Ip)).Error!.Kind.ToString().ToLowerInvariant());     // nothing left to remove
        Assert.NotNull((await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip)).Value.Done);          // password alone now

        // adding one again: the person is asked for the code again
        var begun = await a.Service.BeginTotpChangeAsync(who, TestAccounts.Password, TestAccounts.Ip);
        a.NextStep();
        Assert.True((await a.Service.FinishTotpChangeAsync(who, a.Code(begun.Value.Secret), TestAccounts.Ip)).Ok);
        Assert.False((await a.Users.FindByNameAsync("jul"))!.NoTotp);
        var again = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.Null(again.Value.Done);
        Assert.NotNull(again.Value.StepToken);

        // an app without the option never lets the last factor go
        await using var db2 = await TestDb.CreateAsync();
        var strict = new TestAccounts(db2);
        var (_, strictToken, _) = await strict.SetUpAsync();
        var refused = await strict.Service.RemoveTotpAsync(await strict.WhoAsync(strictToken), TestAccounts.Password, TestAccounts.Ip);
        Assert.Equal("totp.required", refused.Error!.Code);
        Assert.False((await strict.Users.FindByNameAsync("jul"))!.NoTotp);
        Assert.Equal((long)RecoveryCodes.Count, await db2.ScalarAsync<long>("select count(*) from recovery_codes"));
    }

    [Fact]
    public async Task Making_the_second_factor_required_ends_the_sessions_of_people_without_an_authenticator_and_does_not_count_them_as_admins()
    {
        await using var db = await TestDb.CreateAsync();
        var on = new TestAccounts(db, secondFactorOptional: true);
        var (_, token, _) = await on.SetUpAsync();                                    // the only administrator ...
        Assert.True((await on.Service.RemoveTotpAsync(await on.WhoAsync(token), TestAccounts.Password, TestAccounts.Ip)).Ok);     // ... has no authenticator
        await on.NoAuthenticatorPersonAsync("ada");
        token = (await on.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip, userAgent: "agent")).Value.Done!.Token;
        Assert.Equal(1L, await on.Users.CountActiveAdminsAsync());
        Assert.False(await on.Service.SetupNeededAsync());

        // the app starts again with the option OFF
        Assert.Equal(2, await on.Users.ApplySecondFactorAsync(false));
        var off = new TestAccounts(db);
        Assert.Null(await off.Sessions.ResolveAsync(token, rotate: false));            // the open session ended
        Assert.Equal(0L, await off.Users.CountActiveAdminsAsync());                   // no administrator who can sign in (AUTH-12)
        Assert.False(await off.Users.AnyCanSignInAsync());
        Assert.True(await off.Service.SetupNeededAsync());                            // so the first setup (AUTH-09, and the emergency access, AUTH-16) opens
        Assert.Equal("auth.failed", (await off.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip)).Error!.Code);

        // a new administrator is made by the setup code and the people without an authenticator are NOT replaced as unfinished tries
        var begin = await off.Service.BeginSetupAsync(off.SetupCode.Value, "root", TestAccounts.Password, TestAccounts.Ip);
        Assert.True(begin.Ok, begin.Error?.Code);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from users where no_totp"));

        // with the option ON again they come back (a new session is made by the password, the old one does not revive)
        Assert.Equal(2, await off.Users.ApplySecondFactorAsync(true));
        Assert.Null(await on.Sessions.ResolveAsync(token, rotate: false));
        Assert.NotNull((await on.Service.BeginLoginAsync("ada", TestAccounts.Password, TestAccounts.Ip)).Value.Done);
    }

    [Fact]
    public async Task Making_the_second_factor_required_leaves_a_person_with_a_passkey_able_to_sign_in_and_the_password_alone_opens_nothing_for_them()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db, secondFactorOptional: true);
        await a.NoAuthenticatorPersonAsync("ada");
        await a.NoAuthenticatorPersonAsync("bob");
        var ada = (await a.Users.FindByNameAsync("ada"))!;
        await db.ExecAsync("insert into passkeys (id, user_id, credential_id, public_key, sign_count, name, backup_eligible, backed_up, created_at) values ($1, $2, $3, $4, 0, 'Phone', false, false, now())",
            Guid.NewGuid(), ada.Id, new byte[16], new byte[] { 4, 5, 6 });

        Assert.Equal(1, await a.Users.ApplySecondFactorAsync(false));                 // only bob: ada has a passkey
        Assert.True((await a.Users.FindByNameAsync("ada"))!.CanSignInLocally);
        Assert.False((await a.Users.FindByNameAsync("bob"))!.CanSignInLocally);
        var required = new TestAccounts(db);
        Assert.Equal("auth.failed", (await required.Service.BeginLoginAsync("ada", TestAccounts.Password, TestAccounts.Ip)).Error!.Code);       // a password alone opens nothing when it is Required
    }
}
