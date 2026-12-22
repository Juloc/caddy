using Base.Accounts;

namespace Base.Tests;

/// <summary>
/// People who come over from another system with their old ASP.NET Core Identity password hash (decision 757, AUTH-01, AUTH-06, AUTH-08): the import, the check of the old hash by the framework, its replacement by Argon2id at the first sign-in
/// and the setup of the second factor in that same sign-in, with no session before the first code. Against a real database, throwaway values only.
/// </summary>
public class LegacyImportTests
{
    private const string Old = "old password from the other system";

    private static async Task<(TestAccounts A, Guid Id)> ImportedAsync(TestDb db, string name = "ada", string role = "member", bool blocked = false, bool secondFactorOptional = false)
    {
        var a = new TestAccounts(db, secondFactorOptional);
        var made = await a.Import.ImportAsync(name, TestAccounts.LegacyHash(Old), role, blocked);
        Assert.True(made.Ok, made.Error?.Code);
        return (a, made.Value);
    }

    /// <summary>A person who is set up the normal way (password, authenticator confirmed), made directly: the first setup is closed once an imported person exists.</summary>
    private static async Task<string> ConfirmedAsync(TestAccounts a, string name)
    {
        var secret = Totp.NewSecret();
        await a.Users.CreateAsync(name, await a.HashAsync(TestAccounts.Password), secret, confirmed: true, [], ["member"], replacePending: false);
        return secret;
    }

    private static async Task<SetupStart> BeginAsync(TestAccounts a, string name = "ada", string password = Old)
    {
        var begun = await a.Service.BeginLoginAsync(name, password, TestAccounts.Ip);
        Assert.True(begun.Ok, begun.Error?.Code);
        Assert.Null(begun.Value.Done);
        Assert.NotNull(begun.Value.StepToken);
        return begun.Value.Setup!;
    }

    private static async Task<string> StepOfAsync(TestAccounts a, string name = "ada", string password = Old)
    {
        var begun = await a.Service.BeginLoginAsync(name, password, TestAccounts.Ip);
        Assert.True(begun.Ok, begun.Error?.Code);
        return begun.Value.StepToken!;
    }

    // ---- the import ----

    [Fact]
    public async Task The_import_maps_name_role_and_blocked_and_keeps_the_old_hash_with_its_prefix()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var legacy = TestAccounts.LegacyHash(Old);

        var active = await a.Import.ImportAsync(" Ada.Lovelace ", legacy, "viewer", blocked: false);
        var blocked = await a.Import.ImportAsync("bob", legacy, "admin", blocked: true);
        Assert.True(active.Ok, active.Error?.Code);
        Assert.True(blocked.Ok, blocked.Error?.Code);

        var ada = (await a.Users.FindByIdAsync(active.Value))!;
        Assert.Equal("ada.lovelace", ada.Name);                                  // the base's own name check
        Assert.Equal(["viewer"], ada.Roles);
        Assert.Equal(PersonState.Active, ada.State);
        Assert.True(ada.Imported);
        Assert.False(ada.TotpConfirmed);
        Assert.Equal(LegacyHashes.AspNetIdentity + legacy, ada.PasswordHash);
        var bob = (await a.Users.FindByIdAsync(blocked.Value))!;
        Assert.Equal(PersonState.Blocked, bob.State);
        Assert.Equal(["admin"], bob.Roles);
        Assert.True(bob.Imported);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
    }

    [Fact]
    public async Task A_name_that_is_taken_a_bad_name_an_unknown_role_and_a_bad_hash_are_refused_and_nothing_is_changed()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db);
        var legacy = TestAccounts.LegacyHash(Old);

        var clash = await a.Import.ImportAsync("ADA", legacy, "member", false);
        Assert.Equal("people.name_taken", clash.Error!.Code);
        Assert.Equal("people.name_taken", clash.Error.Fields!["name"]);
        Assert.Equal("people.name_taken", (await a.Import.ImportAsync("ada ", legacy, "member", true)).Error!.Code);     // no silent rename: still one person
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from users"));
        Assert.Equal("ada", (await a.Users.FindByIdAsync(id))!.Name);

        // a person who is made by an invitation holds the name too
        await a.Users.CreateInvitedAsync("carl", "member");
        Assert.Equal("people.name_taken", (await a.Import.ImportAsync("carl", legacy, "member", false)).Error!.Code);

        Assert.Equal("account.name", (await a.Import.ImportAsync("no spaces", legacy, "member", false)).Error!.Code);
        Assert.Equal("account.name", (await a.Import.ImportAsync(null, legacy, "member", false)).Error!.Code);
        Assert.Equal("people.role", (await a.Import.ImportAsync("dora", legacy, "emperor", false)).Error!.Code);
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", null, "member", false)).Error!.Code);
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", "not base64 at all!", "member", false)).Error!.Code);
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", Convert.ToBase64String(new byte[61]), "member", false)).Error!.Code);              // not version 3 (marker byte)
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", await a.HashAsync(Old), "member", false)).Error!.Code);                             // an Argon2id hash of ours is no legacy hash
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", LegacyHashes.AspNetIdentity + legacy, "member", false)).Error!.Code);              // the prefix is ours to write
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from users"));                                                                         // ada and carl
    }

    // ---- the first sign-in ----

    [Fact]
    public async Task A_legacy_hash_verifies_once_and_is_argon2id_afterwards_and_no_session_exists_before_the_code()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, _) = await ImportedAsync(db);
        Assert.StartsWith(LegacyHashes.AspNetIdentity, await db.ScalarAsync<string>("select password_hash from users"));

        var setup = await BeginAsync(a);
        var after = await db.ScalarAsync<string>("select password_hash from users");
        Assert.StartsWith("argon2id$", after);
        Assert.Equal((true, false), await new PasswordHasher().VerifyAsync(Old, after));                  // the same password, now as Argon2id
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));                    // no session before the second factor
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sign_in_steps where purpose = 'setup'"));
        Assert.Equal(RecoveryCodes.Count, setup.Recovery.Length);
        Assert.False((await a.Users.FindByNameAsync("ada"))!.TotpConfirmed);

        // the old hash is gone for good: a second sign-in is not a "legacy" one any more (the person is still in setup, so it begins the setup again)
        Assert.DoesNotContain(LegacyHashes.AspNetIdentity, await db.ScalarAsync<string>("select string_agg(password_hash, ',') from users"));
    }

    [Fact]
    public async Task The_setup_continues_into_a_confirmed_code_then_a_session_and_the_person_is_a_normal_one()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db, role: "viewer");
        var setup = await BeginAsync(a);

        a.Clock.Advance(SignInStepStore.SetupLifetime + TimeSpan.FromMinutes(1));                           // the first try was abandoned and its step ran out
        var begun = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);                          // a second begin: new key, the old one is dead
        var second = begun.Value.Setup!;
        Assert.NotEqual(setup.Secret, second.Secret);
        var token = begun.Value.StepToken!;

        // a wrong code: no session, the flag stays
        var wrong = await a.Service.FinishImportSetupAsync(token, "000000", TestAccounts.Ip, "agent");
        Assert.Equal("totp.wrong", wrong.Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.True((await a.Users.FindByIdAsync(id))!.Imported);
        // the dead key's code is wrong too
        Assert.Equal("totp.wrong", (await a.Service.FinishImportSetupAsync(token, a.Code(setup.Secret), TestAccounts.Ip, "agent")).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));

        var done = await a.Service.FinishImportSetupAsync(token, a.Code(second.Secret), TestAccounts.Ip, "agent");
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal("ada", done.Value.User);
        Assert.Equal(["viewer"], done.Value.Roles);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.NotNull(await a.Sessions.ResolveAsync(done.Value.Token, rotate: false));
        var ada = (await a.Users.FindByIdAsync(id))!;
        Assert.False(ada.Imported);
        Assert.True(ada.TotpConfirmed);
        Assert.True(ada.CanSignInLocally);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.Equal((long)RecoveryCodes.Count, await db.ScalarAsync<long>("select count(*) from recovery_codes"));

        // from now on a normal sign-in: password, then the code of the authenticator; the old way is not there
        a.NextStep();
        var normal = await a.Service.LoginAsync("ada", Old, a.Code(second.Secret), TestAccounts.Ip, "agent");
        Assert.True(normal.Ok, normal.Error?.Code);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users where imported"));
    }

    [Fact]
    public async Task A_restart_with_the_right_old_password_shows_the_same_key_changes_nothing_and_is_counted()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db);
        var first = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        var secret = first.Value.Setup!.Secret;
        var codes = await db.ScalarAsync<string>("select string_agg(code_hash, ',' order by code_hash) from recovery_codes");
        var sealedKey = await db.ScalarAsync<string>("select totp_secret from users");

        // somebody with the old password starts again from another address while the step is open: the same key, no codes, nothing overwritten
        var again = await a.Service.BeginLoginAsync("ada", Old, "192.0.2.77");
        Assert.True(again.Ok, again.Error?.Code);
        Assert.Equal(secret, again.Value.Setup!.Secret);
        Assert.Empty(again.Value.Setup.Recovery);
        Assert.NotEqual(first.Value.StepToken, again.Value.StepToken);
        Assert.Equal(codes, await db.ScalarAsync<string>("select string_agg(code_hash, ',' order by code_hash) from recovery_codes"));
        Assert.Equal(sealedKey, await db.ScalarAsync<string>("select totp_secret from users"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select totp_last_step from users"));
        // the person in the middle of the setup is not locked out: their step and their key still work
        var done = await a.Service.FinishImportSetupAsync(first.Value.StepToken, a.Code(secret), TestAccounts.Ip, "agent");
        Assert.True(done.Ok, done.Error?.Code);
        Assert.False((await a.Users.FindByIdAsync(id))!.Imported);

        // every start counts: after five, the sixth is refused with a wait, the key and the codes are still untouched
        await using var db2 = await TestDb.CreateAsync();
        var (b, _) = await ImportedAsync(db2, "bea");
        for (var i = 0; i < 5; i++) Assert.True((await b.Service.BeginLoginAsync("bea", Old, "192.0.2.8" + i)).Ok);
        var refused = await b.Service.BeginLoginAsync("bea", Old, "192.0.2.90");
        Assert.Equal(429, refused.Error!.Status);
        Assert.True(refused.Error.RetryAfter > 0);
        Assert.Equal(5L, await db2.ScalarAsync<long>("select count(*) from sign_in_steps where purpose = 'setup'"));
        // a wrong password is the usual failure and tells nothing of this
        Assert.Equal("auth.failed", (await b.Service.BeginLoginAsync("bea", "wrong password 123", "192.0.2.91")).Error!.Code);
    }

    [Fact]
    public async Task A_restart_after_the_step_ran_out_gives_a_new_key_and_new_codes()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, _) = await ImportedAsync(db);
        var first = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        a.Clock.Advance(SignInStepStore.SetupLifetime + TimeSpan.FromMinutes(1));
        var again = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        Assert.NotEqual(first.Value.Setup!.Secret, again.Value.Setup!.Secret);
        Assert.Equal(RecoveryCodes.Count, again.Value.Setup.Recovery.Length);
    }

    // ---- an import that is not finished expires ----

    [Fact]
    public async Task An_import_works_inside_its_window_and_is_refused_like_a_wrong_password_after_it_and_the_person_is_listed_for_an_invitation()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db);
        a.Clock.Advance(TimeSpan.FromDays(29));
        Assert.NotNull((await BeginAsync(a)).Secret);                                                       // inside the window it works

        a.Clock.Advance(TimeSpan.FromDays(2));
        var wrong = await a.Service.BeginLoginAsync("ada", "wrong password 123", TestAccounts.Ip);
        var late = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        Assert.False(late.Ok);
        Assert.Equal(wrong.Error!.Code, late.Error!.Code);
        Assert.Equal(wrong.Error.Message, late.Error.Message);
        Assert.Equal(wrong.Error.Status, late.Error.Status);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
        // the person is still there, invited, with the old hash gone: an administrator sends an invitation
        var person = (await a.People.ListAsync()).Single(p => p.Id == id);
        Assert.Equal(PersonState.Invited, person.State);
        Assert.Equal("", await db.ScalarAsync<string>("select password_hash from users"));
        var admin = new SessionIdentity(Guid.NewGuid(), "root", [Roles.Admin], "", null, Guid.NewGuid());
        var invitation = await a.People.ReinviteAsync(admin, id, TestAccounts.Ip);
        Assert.True(invitation.Ok, invitation.Error?.Code);
        Assert.True(await a.Service.SetupNeededAsync());                                                    // no account can sign in any more: the first setup (or the emergency access) is the way back
    }

    [Fact]
    public async Task A_setup_that_is_open_when_the_window_ends_cannot_be_finished_and_the_sweep_makes_the_person_an_invited_one()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db);
        var (b, bid) = (a, await a.Import.ImportAsync("bea", TestAccounts.LegacyHash(Old), "member", blocked: true));
        var begun = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        a.Clock.Advance(TimeSpan.FromDays(31));
        Assert.Equal("auth.step_gone", (await a.Service.FinishImportSetupAsync(begun.Value.StepToken, a.Code(begun.Value.Setup!.Secret), TestAccounts.Ip, "agent")).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));

        Assert.Equal(1, await a.Users.ExpireImportsAsync(a.Clock.GetUtcNow() - TimeSpan.FromDays(30)));    // the hourly sweep: the active one, not the blocked one
        Assert.Equal(PersonState.Invited, (await a.Users.FindByIdAsync(id))!.State);
        Assert.Equal(PersonState.Blocked, (await b.Users.FindByIdAsync(bid.Value))!.State);
    }

    [Fact]
    public async Task Only_a_version_3_hash_with_a_known_PRF_and_a_sane_iteration_count_is_imported()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        string With(Action<byte[]> change) { var b = Convert.FromBase64String(TestAccounts.LegacyHash(Old)); change(b); return Convert.ToBase64String(b); }
        static void Put(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

        Assert.NotNull(LegacyHashes.Store(TestAccounts.LegacyHash(Old)));
        Assert.NotNull(LegacyHashes.Store(With(b => { Put(b, 1, 1); Put(b, 5, 10000); })));                 // HMAC-SHA256, the older default
        Assert.NotNull(LegacyHashes.Store(With(b => Put(b, 5, 1_000_000))));                                // the limit itself
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 5, 1_000_001))));
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 5, uint.MaxValue))));
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 5, 0))));
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 1, 0))));                                           // HMAC-SHA1
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 1, 3))));                                           // unknown PRF
        Assert.Null(LegacyHashes.Store(With(b => Put(b, 9, 4))));                                           // a salt of 4 bytes
        Assert.Equal("import.hash", (await a.Import.ImportAsync("dora", With(b => Put(b, 5, 5_000_000)), "member", false)).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users"));
    }

    [Fact]
    public async Task A_wrong_old_password_fails_with_the_same_answer_as_any_wrong_password_and_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, _) = await ImportedAsync(db);
        await ConfirmedAsync(a, "jul");
        var before = await db.ScalarAsync<string>("select password_hash from users where name = 'ada'");

        var legacyWrong = await a.Service.BeginLoginAsync("ada", "wrong password 123", TestAccounts.Ip);
        var normalWrong = await a.Service.BeginLoginAsync("jul", "wrong password 123", TestAccounts.Ip);
        var unknown = await a.Service.BeginLoginAsync("nobody", "wrong password 123", TestAccounts.Ip);
        foreach (var r in new[] { legacyWrong, normalWrong, unknown })
        {
            Assert.False(r.Ok);
            Assert.Equal("auth.failed", r.Error!.Code);
            Assert.Equal(401, r.Error.Status);
            Assert.Equal(normalWrong.Error!.Message, r.Error.Message);
        }
        Assert.Equal(before, await db.ScalarAsync<string>("select password_hash from users where name = 'ada'"));      // still the old hash: only a right password moves it
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
    }

    [Fact]
    public async Task A_blocked_import_cannot_sign_in_and_keeps_its_old_hash_until_it_is_let_in()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db, blocked: true);

        var refused = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        Assert.Equal("auth.failed", refused.Error!.Code);
        Assert.StartsWith(LegacyHashes.AspNetIdentity, await db.ScalarAsync<string>("select password_hash from users"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
        Assert.True(await a.Service.SetupNeededAsync());                                                   // a blocked person is no account that can sign in (AUTH-09)

        await a.Users.SetStateAsync(id, PersonState.Active);                                              // an administrator lets the person in: the same flow as any imported person
        Assert.False(await a.Service.SetupNeededAsync());
        Assert.NotNull((await BeginAsync(a)).Secret);
    }

    [Fact]
    public async Task The_step_token_works_once_for_its_purpose_and_ends_with_its_tries_or_its_time()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, _) = await ImportedAsync(db);

        // single use
        var begun = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        var token = begun.Value.StepToken!;
        Assert.True((await a.Service.FinishImportSetupAsync(token, a.Code(begun.Value.Setup!.Secret), TestAccounts.Ip, "agent")).Ok);
        a.NextStep();
        Assert.Equal("auth.step_gone", (await a.Service.FinishImportSetupAsync(token, a.Code(begun.Value.Setup.Secret), TestAccounts.Ip, "agent")).Error!.Code);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions"));

        // expiry: after its time the right code does nothing
        var (b, id) = await ImportedAsync(await TestDb.CreateAsync(), "bea");
        var late = await b.Service.BeginLoginAsync("bea", Old, TestAccounts.Ip);
        b.Clock.Advance(SignInStepStore.SetupLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("auth.step_gone", (await b.Service.FinishImportSetupAsync(late.Value.StepToken, b.Code(late.Value.Setup!.Secret), TestAccounts.Ip, "agent")).Error!.Code);
        Assert.True((await b.Users.FindByIdAsync(id))!.Imported);

        // five wrong codes end the step: the sixth, even the right one, finds nothing
        var (c, cid) = await ImportedAsync(await TestDb.CreateAsync(), "cleo");
        var tries = await c.Service.BeginLoginAsync("cleo", Old, TestAccounts.Ip);
        for (var i = 0; i < SignInStepStore.MaxTries; i++) await c.Service.FinishImportSetupAsync(tries.Value.StepToken, "000000", TestAccounts.Ip, "agent");
        Assert.False(await c.Service.SignInSetupOpenAsync(tries.Value.StepToken, TestAccounts.Ip));
        Assert.True((await c.Users.FindByIdAsync(cid))!.Imported);
    }

    [Fact]
    public async Task A_step_of_one_purpose_is_no_step_of_the_other_and_another_address_cannot_use_it()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, _) = await ImportedAsync(db);
        var secret = await ConfirmedAsync(a, "jul");

        var begun = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip);
        var setupToken = begun.Value.StepToken!;
        // the setup token is no token of the second step of a confirmed person, and a code token is no token of the setup
        Assert.Equal("auth.step_gone", (await a.Service.FinishLoginAsync(setupToken, a.Code(begun.Value.Setup!.Secret), TestAccounts.Ip, "agent")).Error!.Code);
        var codeStep = await a.Service.BeginLoginAsync("jul", TestAccounts.Password, TestAccounts.Ip);
        Assert.Null(codeStep.Value.Setup);
        Assert.Equal("auth.step_gone", (await a.Service.FinishImportSetupAsync(codeStep.Value.StepToken, a.Code(secret), TestAccounts.Ip, "agent")).Error!.Code);
        Assert.Equal("auth.step_gone", (await a.Service.FinishImportSetupAsync(setupToken, a.Code(begun.Value.Setup.Secret), "192.0.2.99", "agent")).Error!.Code);
        Assert.False(await a.Service.SignInSetupOpenAsync(codeStep.Value.StepToken, TestAccounts.Ip));
        Assert.True(await a.Service.SignInSetupOpenAsync(setupToken, TestAccounts.Ip));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
    }

    [Fact]
    public async Task A_hash_without_the_prefix_is_never_treated_as_legacy()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db);
        var raw = TestAccounts.LegacyHash(Old);
        var hasher = new PasswordHasher();

        // the hasher refuses a legacy hash that does not carry the prefix, and the normal check does not read one that does
        Assert.Equal((false, false), await hasher.VerifyLegacyAsync(Old, raw));
        Assert.Equal((false, false), await hasher.VerifyAsync(Old, LegacyHashes.AspNetIdentity + raw));
        Assert.Equal((true, true), await hasher.VerifyLegacyAsync(Old, LegacyHashes.AspNetIdentity + raw));
        Assert.Equal((false, false), await hasher.VerifyLegacyAsync("wrong", LegacyHashes.AspNetIdentity + raw));
        Assert.Equal((false, false), await hasher.VerifyLegacyAsync(Old, LegacyHashes.AspNetIdentity + "!!not base64!!"));

        // an imported person whose stored hash lost the prefix cannot sign in with the old password
        await db.ExecAsync("update users set password_hash = $2 where id = $1", id, raw);
        Assert.Equal("auth.failed", (await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip)).Error!.Code);
        // and a person who is not imported is never read as legacy, whatever stands in the column
        await db.ExecAsync("update users set password_hash = $2, imported = false where id = $1", id, LegacyHashes.AspNetIdentity + raw);
        Assert.Equal("auth.failed", (await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip)).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sign_in_steps"));
    }

    // ---- an imported person is no leftover of the first setup ----

    [Fact]
    public async Task An_imported_person_is_listed_closes_the_first_setup_and_is_not_replaced_by_it()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db, "root", "admin");
        Assert.False(await a.Service.SetupNeededAsync());                                                  // an account exists: the sign-in page does not lead to the setup
        Assert.Contains(await a.People.ListAsync(), p => p.Id == id);

        // a try of the first setup deletes unconfirmed leftovers: not an imported person
        await a.Users.CreateAsync("tmp", "x", "s", confirmed: false, [], [Roles.Admin], replacePending: true);
        Assert.True((await a.Users.FindByIdAsync(id))!.Imported);
        Assert.Equal(0L, await a.Users.CountActiveAdminsAsync());                                          // AUTH-12: not an administrator who can sign in until the second factor stands
    }

    [Fact]
    public async Task With_an_optional_second_factor_the_first_right_old_password_makes_the_session_without_an_authenticator()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, id) = await ImportedAsync(db, secondFactorOptional: true);

        Assert.Equal("auth.failed", (await a.Service.BeginLoginAsync("ada", "wrong password 123", TestAccounts.Ip)).Error!.Code);     // a wrong one: alike, and nothing changes
        Assert.True((await a.Users.FindByIdAsync(id))!.Imported);

        var begun = await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip, userAgent: "agent");
        Assert.True(begun.Ok, begun.Error?.Code);
        Assert.Null(begun.Value.Setup);                                                                    // no authenticator is forced
        Assert.Null(begun.Value.StepToken);
        Assert.Equal("member", (await a.WhoAsync(begun.Value.Done!.Token)).Roles[0]);
        var person = (await a.Users.FindByIdAsync(id))!;
        Assert.False(person.Imported);                                                                     // a normal person now
        Assert.True(person.TotpConfirmed);
        Assert.True(person.NoTotp);
        Assert.StartsWith("argon2id$", person.PasswordHash);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from recovery_codes"));
        Assert.True((await a.Service.BeginLoginAsync("ada", Old, TestAccounts.Ip)).Value.Done is not null);   // and the next sign-in is the normal one
    }
}
