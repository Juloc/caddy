using Base.Accounts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Base.Tests;

/// <summary>IPersonChanged: an app is told when a person is blocked, unblocked, gets another role, changes the password or signs out everywhere.</summary>
public class PersonChangedTests
{
    private const string Pw = "purple orchid sunrise";

    private sealed class Recorder : IPersonChanged
    {
        public List<PersonChange> Seen { get; } = [];
        public Task ChangedAsync(PersonChange change, CancellationToken ct) { Seen.Add(change); return Task.CompletedTask; }
    }

    private sealed class Failing : IPersonChanged
    {
        public Task ChangedAsync(PersonChange change, CancellationToken ct) => throw new InvalidOperationException("the app's hook is broken");
    }

    private static async Task<(TestAccounts A, SessionIdentity Admin, string AdminToken, string Secret, Guid Anna, Recorder Rec)> StartAsync(TestDb db)
    {
        var a = new TestAccounts(db);
        var (secret, token, _) = await a.SetUpAsync("jul");
        var admin = await a.WhoAsync(token);
        var made = await a.People.CreateAsync(admin, "anna", "member", TestAccounts.Ip);
        var begun = await a.People.BeginInviteAsync(made.Value.Invite.Token, Pw, TestAccounts.Ip);
        a.NextStep();
        Assert.True((await a.People.FinishInviteAsync(made.Value.Invite.Token, a.Code(begun.Value.Secret), TestAccounts.Ip, "agent")).Ok);
        var rec = new Recorder();
        a.ChangeHooks.Add(rec);       // registered after the setup: only the changes below are seen
        return (a, admin, token, secret, made.Value.Person.Id, rec);
    }

    [Fact]
    public async Task Block_and_unblock_reach_the_hook_once_each_and_a_refusal_reaches_nothing()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, admin, _, _, anna, rec) = await StartAsync(db);

        Assert.False((await a.People.SetBlockedAsync(admin, admin.UserId, true, TestAccounts.Ip)).Ok);      // yourself: refused
        Assert.Empty(rec.Seen);

        Assert.True((await a.People.SetBlockedAsync(admin, anna, true, TestAccounts.Ip)).Ok);
        Assert.Equal([new PersonChange(anna, PersonChangeKind.Blocked)], rec.Seen);
        Assert.True((await a.People.SetBlockedAsync(admin, anna, false, TestAccounts.Ip)).Ok);
        Assert.Equal([new PersonChange(anna, PersonChangeKind.Blocked), new PersonChange(anna, PersonChangeKind.Unblocked)], rec.Seen);

        // the state it already has is no change
        Assert.True((await a.People.SetBlockedAsync(admin, anna, false, TestAccounts.Ip)).Ok);
        Assert.Equal(2, rec.Seen.Count);
        Assert.True((await a.People.SetBlockedAsync(admin, anna, true, TestAccounts.Ip)).Ok);
        Assert.True((await a.People.SetBlockedAsync(admin, anna, true, TestAccounts.Ip)).Ok);
        Assert.Equal(3, rec.Seen.Count);
    }

    [Fact]
    public async Task A_new_role_reaches_the_hook_with_the_old_and_the_new_one_and_the_same_role_or_a_refusal_does_not()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, admin, _, _, anna, rec) = await StartAsync(db);

        Assert.True((await a.People.SetRoleAsync(admin, anna, "viewer", TestAccounts.Ip)).Ok);
        Assert.Equal([new PersonChange(anna, PersonChangeKind.RoleChanged, "member", "viewer")], rec.Seen);

        Assert.True((await a.People.SetRoleAsync(admin, anna, "viewer", TestAccounts.Ip)).Ok);                // nothing changed
        Assert.False((await a.People.SetRoleAsync(admin, anna, "root", TestAccounts.Ip)).Ok);                 // unknown role
        Assert.False((await a.People.SetRoleAsync(admin, admin.UserId, "member", TestAccounts.Ip)).Ok);       // the last administrator
        Assert.Single(rec.Seen);
    }

    [Fact]
    public async Task A_changed_password_and_signing_out_everywhere_reach_the_hook_but_the_rehash_at_sign_in_does_not()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, admin, token, secret, _, rec) = await StartAsync(db);

        // a weaker hash, as an older version wrote it: the sign-in hashes the password again in silence
        using var argon = new Konscious.Security.Cryptography.Argon2id(System.Text.Encoding.UTF8.GetBytes(TestAccounts.Password)) { Salt = new byte[16], MemorySize = 1024, Iterations = 1, DegreeOfParallelism = 1 };
        var weak = $"argon2id$m=1024,t=1,p=1${Convert.ToBase64String(new byte[16])}${Convert.ToBase64String(argon.GetBytes(32))}";
        await db.ExecAsync("update users set password_hash = $2 where id = $1", admin.UserId, weak);
        a.NextStep();
        var login = await a.Service.LoginAsync("jul", TestAccounts.Password, a.Code(secret), TestAccounts.Ip, null);
        Assert.True(login.Ok, login.Error?.Code);
        Assert.NotEqual(weak, await db.ScalarAsync<string>("select password_hash from users where id = $1", admin.UserId));      // it was rehashed ...
        Assert.Empty(rec.Seen);                                                                                                     // ... and nobody was told

        var me = (await a.Sessions.ResolveAsync(token, rotate: false))!;
        Assert.False((await a.Service.ChangePasswordAsync(me, "not my password", "another good password", TestAccounts.Ip)).Ok);
        Assert.Empty(rec.Seen);                                                                                                     // a refusal tells nothing
        Assert.True((await a.Service.ChangePasswordAsync(me, TestAccounts.Password, "another good password", TestAccounts.Ip)).Ok);
        Assert.Equal([new PersonChange(admin.UserId, PersonChangeKind.PasswordChanged)], rec.Seen);

        await a.Service.LogoutOthersAsync(me, TestAccounts.Ip);
        Assert.Equal([new PersonChange(admin.UserId, PersonChangeKind.PasswordChanged), new PersonChange(admin.UserId, PersonChangeKind.SignedOutEverywhere)], rec.Seen);
    }

    [Fact]
    public async Task A_hook_that_throws_does_not_undo_the_block_and_the_others_still_run()
    {
        await using var db = await TestDb.CreateAsync();
        var (a, admin, _, _, anna, _) = await StartAsync(db);
        a.ChangeHooks.Insert(0, new Failing());
        var after = new Recorder();
        a.ChangeHooks.Add(after);

        var result = await a.People.SetBlockedAsync(admin, anna, true, TestAccounts.Ip);
        Assert.True(result.Ok);
        Assert.Equal("blocked", await db.ScalarAsync<string>("select state from users where id = $1", anna));
        Assert.Equal([new PersonChange(anna, PersonChangeKind.Blocked)], after.Seen);
    }

    private sealed class Probe(List<string> log, bool fail) : IPersonChanged
    {
        public Task ChangedAsync(PersonChange change, CancellationToken ct)
        {
            log.Add(ct.IsCancellationRequested ? "cancelled" : "ok");
            if (fail) throw new OperationCanceledException();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_dropped_client_neither_fails_the_hooks_nor_skips_later_ones()
    {
        var seen = new List<string>();
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        await PersonChangedHooks.NotifyAsync([new Probe(seen, fail: true), new Probe(seen, fail: false)], new PersonChange(Guid.NewGuid(), PersonChangeKind.Blocked), NullLogger.Instance, gone.Token);
        Assert.Equal(["ok", "ok"], seen);       // both ran, with a token that is not cancelled; a hook's own cancellation is only logged
    }
}
