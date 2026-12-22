using Base.Accounts;
using Base.Data;
using Base.Core;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// The tables of the outside accounts (decision 367) against a real PostgreSQL: the state only as a hash, a flow used once and for ten minutes, sealed values bound to their person, one account per person and one person per account, the queue of tokens
/// to revoke (kept until the provider answered, a trigger for a deleted person). The pure waits are checked without a database.
/// </summary>
public class OutsideStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig : IAsyncDisposable
    {
        public required TestDb Db;
        public required ManualTime Clock;
        public required OutsideStore Store;
        public required SecretBox Box;
        public required UserStore Users;
        public required Guid Anna, Ben;

        public static async Task<Rig> CreateAsync()
        {
            var db = await TestDb.CreateAsync();
            var clock = new ManualTime(DateTimeOffset.UtcNow);
            var box = new SecretBox(TestKeys.Key);
            var users = new UserStore(db.Data, box);
            var anna = await users.CreateAsync("anna", "!no-password-matches-this", "made-up-secret", confirmed: true, [], ["admin"], replacePending: false, Ct);
            var ben = await users.CreateAsync("ben", "!no-password-matches-this", "made-up-secret", confirmed: true, [], ["member"], replacePending: false, Ct);
            var store = new OutsideStore(db.Data, box, clock);
            await store.SetClientAsync("google", "client-id.example", "client-secret-value", Ct);                  // a connection is kept only while its provider has a client (decision 581)
            await store.SetClientAsync("other", "standin-other", "other-secret-value", Ct);                         // a stand-in's id, so a test of "a real client" counts only the one it sets
            return new Rig { Db = db, Clock = clock, Box = box, Users = users, Store = store, Anna = anna.Id, Ben = ben.Id };
        }

        public Task<T> Scalar<T>(string sql, params object?[] args) => Db.ScalarAsync<T>(sql, args);

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    // ---- pure ----

    [Fact]
    public void A_revoke_waits_a_minute_and_doubles_up_to_an_hour()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), OutsideRules.Backoff(1));
        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 60], Enumerable.Range(1, 9).Select(n => (int)OutsideRules.Backoff(n).TotalMinutes));
        Assert.Equal(TimeSpan.FromHours(1), OutsideRules.Backoff(10_000));
        Assert.Equal(TimeSpan.FromDays(7), OutsideRules.RevokeKeep);
    }

    [Fact]
    public void The_granted_scopes_must_be_exactly_the_asked_ones()
    {
        Assert.True(OutsideRules.ScopesMatch("a b", ["b", "a"]));
        Assert.True(OutsideRules.ScopesMatch("a", ["a"]));
        Assert.False(OutsideRules.ScopesMatch("a b", ["a"]));          // more than asked
        Assert.False(OutsideRules.ScopesMatch("a", ["a", "b"]));       // less than asked
        Assert.False(OutsideRules.ScopesMatch("", ["a"]));             // none said: refused, fail closed
    }

    [Fact]
    public void A_session_hash_and_a_state_hash_do_not_give_the_value_back_and_differ_per_session()
    {
        var one = Guid.NewGuid();
        Assert.NotEqual(OutsideRules.SessionHash(one), OutsideRules.SessionHash(Guid.NewGuid()));
        Assert.Equal(OutsideRules.SessionHash(one), OutsideRules.SessionHash(one));
        Assert.DoesNotContain(one.ToString("D"), OutsideRules.SessionHash(one));
        Assert.Equal(64, OutsideRules.StateHash("state").Length);
    }

    // ---- the flow ----

    [Fact]
    public async Task A_state_is_stored_only_as_a_hash_the_verifier_and_the_code_sealed_and_a_flow_works_once()
    {
        await using var r = await Rig.CreateAsync();
        var state = ConnectRules.NewState();
        var verifier = ConnectRules.NewVerifier();
        var session = OutsideRules.SessionHash(Guid.NewGuid());
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash(state), r.Anna, session, verifier, "http://localhost/outside/google/callback", Ct);
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_flows where state_hash = $1", state));       // never the state itself
        Assert.DoesNotContain(verifier, await r.Scalar<string>("select verifier_sealed from outside_flows"));
        // a code arrives once; a second look (a replay) finds no open flow without a code
        Assert.True(await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash(state), "the-code-0001", Ct));
        Assert.False(await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash(state), "the-code-0002", Ct));
        Assert.DoesNotContain("the-code-0001", await r.Scalar<string>("select code_sealed from outside_flows"));
        // another provider's callback does not take it
        var other = ConnectRules.NewState();
        await r.Store.SaveFlowAsync("other", OutsideRules.StateHash(other), r.Ben, session, verifier, "http://localhost/outside/other/callback", Ct);
        Assert.False(await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash(other), "x", Ct));
        // the finish: only the session that began it, only the person it belongs to, and only once
        Assert.Null(await r.Store.TakeFinishableFlowAsync(r.Anna, "google", OutsideRules.SessionHash(Guid.NewGuid()), Ct));
        Assert.Null(await r.Store.TakeFinishableFlowAsync(r.Ben, "google", session, Ct));
        var flow = await r.Store.TakeFinishableFlowAsync(r.Anna, "google", session, Ct);
        Assert.Equal(("the-code-0001", verifier), (flow!.Code, flow.Verifier));
        Assert.Null(await r.Store.TakeFinishableFlowAsync(r.Anna, "google", session, Ct));
    }

    [Fact]
    public async Task A_flow_runs_out_after_ten_minutes_and_a_new_one_of_the_same_person_replaces_the_old()
    {
        await using var r = await Rig.CreateAsync();
        var session = OutsideRules.SessionHash(Guid.NewGuid());
        var state = ConnectRules.NewState();
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash(state), r.Anna, session, "v", "http://localhost/cb", Ct);
        r.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True(await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash(state), "c", Ct));
        r.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await r.Store.TakeFinishableFlowAsync(r.Anna, "google", session, Ct));         // eleven minutes: gone
        var late = ConnectRules.NewState();
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash(late), r.Anna, session, "v", "http://localhost/cb", Ct);
        r.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False(await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash(late), "c", Ct));
        // one open flow per person and provider
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash("first"), r.Anna, session, "v", "http://localhost/cb", Ct);
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash("second"), r.Anna, session, "v", "http://localhost/cb", Ct);
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_flows"));
    }

    // ---- sealed values ----

    [Fact]
    public async Task Sealed_values_open_for_their_person_only_and_the_client_secret_for_its_provider()
    {
        await using var r = await Rig.CreateAsync();
        await r.Store.SaveAsync(r.Anna, "google", "anna@example.com", "refresh-token-value", "access-token-value", r.Clock.GetUtcNow().AddHours(1), "scope-a", Ct);
        var refresh = await r.Scalar<string>("select refresh_sealed from outside_accounts");
        var access = await r.Scalar<string>("select access_sealed from outside_accounts");
        Assert.DoesNotContain("refresh-token-value", refresh);
        Assert.DoesNotContain("access-token-value", access);
        Assert.Equal("refresh-token-value", r.Box.Decrypt(Convert.FromBase64String(refresh), OutsideStore.Owner("refresh", "google", r.Anna)));
        Assert.Null(r.Box.Decrypt(Convert.FromBase64String(refresh), OutsideStore.Owner("refresh", "google", r.Ben)));       // copied into another person's row: it does not open
        Assert.Null(r.Box.Decrypt(Convert.FromBase64String(refresh), OutsideStore.Owner("access", "google", r.Anna)));        // moved to another column of the same row: it does not open
        Assert.Null(r.Box.Decrypt(Convert.FromBase64String(refresh), OutsideStore.Owner("refresh", "other", r.Anna)));        // moved to another provider's row: it does not open
        Assert.Null(r.Box.Decrypt(Convert.FromBase64String(refresh), r.Anna));                                                // and not under the bare id of the person, as it was bound before decision 367 was finished
        // the same value in Ben's row reads as a lost token, never as Anna's
        await r.Db.ExecAsync("insert into outside_accounts (user_id, provider, account_label, refresh_sealed, access_sealed) values ($1, 'google', 'ben@example.com', $2, $3)", r.Ben, refresh, access);
        var ben = await r.Store.GetAsync(r.Ben, "google", Ct);
        Assert.Null(ben!.RefreshToken);
        Assert.False(ben.Usable);
        Assert.Equal("refresh-token-value", (await r.Store.GetAsync(r.Anna, "google", Ct))!.RefreshToken);
        // the client secret is bound to its provider
        await r.Store.SetClientAsync("google", "client-id.example", "client-secret-value", Ct);
        var secret = await r.Scalar<string>("select secret_sealed from outside_clients where provider = 'google'");
        Assert.DoesNotContain("client-secret-value", secret);
        Assert.Null(r.Box.Decrypt(Convert.FromBase64String(secret), OutsideStore.Owner("client", "other", null)));
        Assert.Equal("client-secret-value", (await r.Store.GetClientAsync("google", Ct))!.ClientSecret);
        Assert.True(await r.Store.HasRealClientAsync(Ct));
        await r.Store.SetClientAsync("google", "standin-client", "x", Ct);
        Assert.False(await r.Store.HasRealClientAsync(Ct));
    }

    // ---- one account per person, one person per account ----

    [Fact]
    public async Task One_account_per_person_per_provider_and_one_person_per_account()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "Account-One", "refresh-one", "access-one", until, "s", Ct);
        // the same label (any case) for another person is refused by the table, and the holder is found
        Assert.Equal(r.Anna, await r.Store.HolderOfAsync("google", "account-one", Ct));
        var e = await Assert.ThrowsAsync<PostgresException>(() => r.Store.SaveAsync(r.Ben, "google", "ACCOUNT-ONE", "refresh-x", "access-x", until, "s", Ct));
        Assert.Equal("23505", e.SqlState);
        await r.Store.SaveAsync(r.Ben, "other", "Account-One", "refresh-b", "access-b", until, "s", Ct);     // another provider: another namespace
        // the same account again keeps the refresh token when the answer brought none, and nothing is queued
        await r.Store.SaveAsync(r.Anna, "google", "account-one", null, "access-two", until, "s", Ct);
        Assert.Equal("refresh-one", (await r.Store.GetAsync(r.Anna, "google", Ct))!.RefreshToken);
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
        // another account for the same person replaces the row and queues the old grant in the same statement
        await r.Store.SaveAsync(r.Anna, "google", "account-two", "refresh-two", "access-three", until, "s", Ct);
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_accounts where provider = 'google'"));
        var due = await r.Store.DueRevokesAsync(10, Ct);
        Assert.Equal(["refresh-one"], due.Select(d => d.Token));
        Assert.Equal("refresh-two", (await r.Store.GetAsync(r.Anna, "google", Ct))!.RefreshToken);
    }

    // ---- the queue ----

    [Fact]
    public async Task Forgetting_a_connection_queues_the_token_first_and_deletes_the_rows_in_one_statement()
    {
        await using var r = await Rig.CreateAsync();
        await r.Store.SaveAsync(r.Anna, "google", "a@example.com", "refresh-one", "access-one", r.Clock.GetUtcNow().AddHours(1), "s", Ct);
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash("s"), r.Anna, "h", "v", "http://localhost/cb", Ct);
        Assert.True(await r.Store.ForgetAsync(r.Anna, "google", Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_accounts"));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_flows"));
        Assert.Equal(["refresh-one"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        Assert.DoesNotContain("refresh-one", await r.Scalar<string>("select token_sealed from outside_revoke_queue"));      // sealed in the queue too
        Assert.False(await r.Store.ForgetAsync(r.Anna, "google", Ct));                                                 // nothing left, nothing queued twice
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
    }

    [Fact]
    public async Task Removing_a_client_deletes_it_with_the_flows_and_connections_of_that_provider_and_queues_their_tokens()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SetClientAsync("google", "client-id.example", "client-secret-value", Ct);
        await r.Store.SetClientAsync("other", "other-id.example", "other-secret-value", Ct);
        await r.Store.SaveAsync(r.Anna, "google", "a@example.com", "refresh-anna", "access-anna", until, "s", Ct);
        await r.Store.SaveAsync(r.Ben, "google", "b@example.com", null, "access-ben", until, "s", Ct);
        await r.Store.SaveAsync(r.Anna, "other", "a@other.example", "refresh-other", "access-other", until, "s", Ct);
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash("g"), r.Ben, "h", "v", "http://localhost/cb", Ct);
        await r.Store.SaveFlowAsync("other", OutsideRules.StateHash("o"), r.Ben, "h", "v", "http://localhost/cb", Ct);

        Assert.True(await r.Store.RemoveClientAsync("google", Ct));

        Assert.Null(await r.Store.GetClientAsync("google", Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_accounts where provider = 'google'"));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_flows where provider = 'google'"));
        // the tokens are queued sealed (a refresh token, else the access token), so the provider is still told to end the grants
        r.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["access-ben", "refresh-anna"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token).Order());
        Assert.DoesNotContain("refresh-anna", string.Concat(await r.Db.Data.QueryAsync("select token_sealed from outside_revoke_queue", rd => rd.GetString(0), Ct)));
        // another provider is untouched
        Assert.Equal("other-secret-value", (await r.Store.GetClientAsync("other", Ct))!.ClientSecret);
        Assert.Equal("refresh-other", (await r.Store.GetAsync(r.Anna, "other", Ct))!.RefreshToken);
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_flows"));
        // nothing left: false, and nothing queued twice
        Assert.False(await r.Store.RemoveClientAsync("google", Ct));
        Assert.Equal(2, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
    }

    [Fact]
    public async Task A_connect_whose_client_was_removed_meanwhile_saves_nothing_and_queues_the_new_token()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        Assert.True(await r.Store.SaveAsync(r.Anna, "google", "a@example.com", "refresh-one", "access-one", until, "s", Ct));       // with the client: kept
        Assert.True(await r.Store.RemoveClientAsync("google", Ct));
        r.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["refresh-one"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        await r.Store.RevokeDoneAsync((await r.Store.DueRevokesAsync(10, Ct)).Single().Id, Ct);

        // the same save, after the removal: nothing is saved (a new account, and the same person's other account), the token is queued, in the statement itself
        Assert.False(await r.Store.SaveAsync(r.Ben, "google", "b@example.com", "refresh-ben", "access-ben", until, "s", Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_accounts where provider = 'google'"));
        Assert.Equal(["refresh-ben"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        Assert.DoesNotContain("refresh-ben", await r.Scalar<string>("select token_sealed from outside_revoke_queue"));            // sealed in the queue too
        // without a refresh token the access token is what is queued; the other provider is unaffected
        Assert.False(await r.Store.SaveAsync(r.Anna, "google", "a@example.com", null, "access-anna", until, "s", Ct));
        Assert.Contains("access-anna", (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        Assert.True(await r.Store.SaveAsync(r.Anna, "other", "a@other.example", "refresh-other", "access-other", until, "s", Ct));
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_accounts"));
        // inside a transaction the same: false, and the queue row commits with it
        await using (var tx = await SqlTx.BeginAsync(r.Db.Data, Ct))
        {
            Assert.False(await r.Store.SaveAsync(tx, r.Ben, "google", "b@example.com", "refresh-tx", "access-tx", until, "s", Ct));
            await tx.CommitAsync(Ct);
        }
        Assert.Contains("refresh-tx", (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
    }

    [Fact]
    public async Task A_refresh_whose_client_was_removed_meanwhile_keeps_nothing_and_queues_what_the_provider_made()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "a@example.com", "refresh-one", "access-one", until, "s", Ct);
        var row = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        // with the client the refresh is kept and nothing is queued
        Assert.True(await r.Store.SaveAccessAsync(r.Anna, "google", row.Generation, "access-two", until, "rotated-refresh", Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
        // the client goes while the provider is asked: the row goes with it (its own token is queued), and the late answer is queued too
        Assert.True(await r.Store.RemoveClientAsync("google", Ct));
        Assert.False(await r.Store.SaveAccessAsync(r.Anna, "google", row.Generation, "access-three", until, "rotated-two", Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_accounts"));
        r.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["rotated-refresh", "rotated-two"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token).Order());
        // no rotated refresh token: the access token is queued
        Assert.False(await r.Store.SaveAccessAsync(r.Anna, "google", row.Generation, "access-four", until, null, Ct));
        Assert.Contains("access-four", (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        // a stale refresh with the client present queues nothing
        await r.Store.SetClientAsync("google", "client-id.example", "client-secret-value", Ct);
        var before = await r.Scalar<long>("select count(*) from outside_revoke_queue");
        Assert.False(await r.Store.SaveAccessAsync(r.Anna, "google", row.Generation, "access-five", until, "rotated-five", Ct));
        Assert.Equal(before, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
    }

    [Fact]
    public async Task Deleting_a_person_queues_their_token_by_trigger_and_the_value_still_opens_for_the_worker()
    {
        await using var r = await Rig.CreateAsync();
        await r.Store.SaveAsync(r.Ben, "google", "b@example.com", "refresh-ben", "access-ben", r.Clock.GetUtcNow().AddHours(1), "s", Ct);
        Assert.Equal(1, await r.Users.DeleteAsync(r.Ben, Ct));
        Assert.Equal(0, await r.Scalar<long>("select count(*) from outside_accounts"));
        r.Clock.Advance(TimeSpan.FromSeconds(5));                                                  // the trigger stamps the database's own time
        var due = await r.Store.DueRevokesAsync(10, Ct);
        Assert.Equal(("google", "refresh-ben", r.Ben), (due.Single().Provider, due.Single().Token, due.Single().UserId));
    }

    [Fact]
    public async Task A_revoke_that_was_not_answered_stays_and_backs_off_a_done_one_leaves_and_a_week_old_one_is_dropped()
    {
        await using var r = await Rig.CreateAsync();
        await r.Store.QueueRevokeAsync(r.Anna, "google", "token-one", ct: Ct);
        var row = (await r.Store.DueRevokesAsync(10, Ct)).Single();
        await r.Store.RevokeFailedAsync(row.Id, row.Attempts, Ct);
        Assert.Empty(await r.Store.DueRevokesAsync(10, Ct));                                     // backed off: not due yet
        r.Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        var again = (await r.Store.DueRevokesAsync(10, Ct)).Single();
        Assert.Equal(1, again.Attempts);
        await r.Store.RevokeFailedAsync(again.Id, again.Attempts, Ct);
        r.Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.Empty(await r.Store.DueRevokesAsync(10, Ct));                                     // the second wait is two minutes
        r.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = (await r.Store.DueRevokesAsync(10, Ct)).Single();
        await r.Store.RevokeDoneAsync(third.Id, Ct);
        Assert.Empty(await r.Store.DueRevokesAsync(10, Ct));
        // the last resort: a row older than a week goes, a younger one stays
        await r.Store.QueueRevokeAsync(r.Anna, "google", "token-two", ct: Ct);
        r.Clock.Advance(TimeSpan.FromDays(6));
        await r.Store.QueueRevokeAsync(r.Anna, "google", "token-three", ct: Ct);
        r.Clock.Advance(TimeSpan.FromDays(2));
        await r.Store.PurgeRevokeQueueAsync(Ct);
        Assert.Equal(["token-three"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
    }

    // ---- the review fixes (decision 367) ----

    [Fact]
    public async Task A_revoke_that_a_live_connection_has_overtaken_is_dropped_because_a_provider_revokes_by_grant()
    {
        await using var r = await Rig.CreateAsync();
        await r.Store.SaveAsync(r.Anna, "google", "Account-One", "refresh-live", "access-live", r.Clock.GetUtcNow().AddHours(1), "s", Ct);
        // the same account (any case), whoever queued it: the grant that is alive now would die with it
        await r.Store.QueueRevokeAsync(r.Ben, "google", "an-older-grant-of-the-same-account", "ACCOUNT-ONE", Ct);
        // a token that IS a live token of the same person (a token is made per grant per person), whatever the label says
        await r.Store.QueueRevokeAsync(r.Anna, "google", "refresh-live", ct: Ct);
        await r.Store.QueueRevokeAsync(r.Anna, "google", "access-live", "another-account", Ct);
        // an unrelated token of another account, and the same account label at ANOTHER provider, stay
        await r.Store.QueueRevokeAsync(r.Ben, "google", "token-of-another-account", "another-account", Ct);
        await r.Store.QueueRevokeAsync(r.Ben, "other", "token-at-another-provider", "Account-One", Ct);
        Assert.Equal(["token-of-another-account", "token-at-another-provider"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        Assert.Equal(2, await r.Scalar<long>("select count(*) from outside_revoke_queue"));                  // the overtaken rows are gone, not waiting
    }

    [Fact]
    public async Task Saving_a_connect_drops_the_revoke_that_waits_for_the_same_account_and_keeps_other_rows()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-one", "access-one", until, "s", Ct);
        Assert.True(await r.Store.ForgetAsync(r.Anna, "google", Ct));                                       // disconnected while the provider is down: the revoke waits
        await r.Store.QueueRevokeAsync(r.Ben, "google", "another", "other-account", Ct);
        Assert.Equal(2, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
        await r.Store.SaveAsync(r.Anna, "google", "ACC", "refresh-two", "access-two", until, "s", Ct);      // connected again
        Assert.Equal(["another"], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => d.Token));
        // the person who held an account is deleted (the trigger queues it), another person connects the same account
        await r.Store.SaveAsync(r.Ben, "google", "acc-b", "refresh-b", "access-b", until, "s", Ct);
        await r.Users.DeleteAsync(r.Ben, Ct);
        Assert.Equal(2, await r.Scalar<long>("select count(*) from outside_revoke_queue"));
        var cy = await r.Users.CreateAsync("cy", "!no-password-matches-this", "made-up-secret", confirmed: true, [], ["member"], replacePending: false, Ct);
        await r.Store.SaveAsync(cy.Id, "google", "acc-b", "refresh-c", "access-c", until, "s", Ct);
        Assert.Equal(1, await r.Scalar<long>("select count(*) from outside_revoke_queue"));                  // only the unrelated row of the other account is left
    }

    [Fact]
    public async Task A_refresh_that_began_before_a_reconnect_changes_nothing_after_it()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-one", "access-one", until, "s", Ct);
        var first = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-two", "access-two", until, "s", Ct);       // the person connected again while the refresh was out
        var second = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        Assert.True(second.Generation > first.Generation);                                                    // from a sequence: new at every connect, never repeated
        // the stale refresh may neither overwrite the new tokens nor mark the new connection as lost
        Assert.False(await r.Store.SaveAccessAsync(r.Anna, "google", first.Generation, "stale-access", until, "stale-rotated-refresh", Ct));
        Assert.False(await r.Store.SetStateAsync(r.Anna, "google", first.Generation, OutsideState.NeedsReconnect, "invalid_grant", Ct));
        await r.Store.RejectAccessAsync(r.Anna, "google", first.Generation, Ct);
        var now = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        Assert.Equal(("refresh-two", "access-two", OutsideState.Connected, null), (now.RefreshToken, now.AccessToken, now.State, now.RejectedAt));
        // the current one may
        Assert.True(await r.Store.SaveAccessAsync(r.Anna, "google", second.Generation, "access-three", until, "rotated-refresh", Ct));
        var rotated = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        Assert.Equal(("rotated-refresh", "access-three"), (rotated.RefreshToken, rotated.AccessToken));
        Assert.True(await r.Store.SetStateAsync(r.Anna, "google", second.Generation, OutsideState.NeedsReconnect, "invalid_grant", Ct));
    }

    [Fact]
    public async Task A_refresh_that_began_before_a_disconnect_and_a_connect_changes_nothing_after_them()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-one", "access-one", until, "s", Ct);
        var first = (await r.Store.GetAsync(r.Anna, "google", Ct))!;                                          // the refresh begins here
        Assert.True(await r.Store.ForgetAsync(r.Anna, "google", Ct));                                          // the row is deleted
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-two", "access-two", until, "s", Ct);        // and made again: a counter per row would be at the same number
        var second = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.False(await r.Store.SaveAccessAsync(r.Anna, "google", first.Generation, "stale-access", until, "stale-rotated-refresh", Ct));
        Assert.False(await r.Store.SetStateAsync(r.Anna, "google", first.Generation, OutsideState.NeedsReconnect, "invalid_grant", Ct));
        await r.Store.RejectAccessAsync(r.Anna, "google", first.Generation, Ct);
        var now = (await r.Store.GetAsync(r.Anna, "google", Ct))!;
        Assert.Equal(("refresh-two", "access-two", OutsideState.Connected, null), (now.RefreshToken, now.AccessToken, now.State, now.RejectedAt));
    }

    [Fact]
    public async Task A_queued_token_that_is_a_live_token_of_the_same_person_is_dropped_and_one_of_another_person_is_kept()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-one", "access-one", until, "s", Ct);
        await r.Store.QueueRevokeAsync(r.Anna, "google", "refresh-one", null, Ct);                               // no label: only the token itself says it is live
        await r.Store.QueueRevokeAsync(r.Anna, "google", "access-one", null, Ct);
        await r.Store.QueueRevokeAsync(r.Ben, "google", "refresh-one", null, Ct);                                // the same text for another person is not Anna's token
        await r.Store.QueueRevokeAsync(r.Anna, "google", "old-token", null, Ct);
        Assert.Equal([(r.Ben, "refresh-one"), (r.Anna, "old-token")], (await r.Store.DueRevokesAsync(10, Ct)).Select(d => (d.UserId, d.Token)));
        Assert.Equal(2, await r.Scalar<long>("select count(*) from outside_revoke_queue"));                      // the two live ones left the queue
    }

    [Fact]
    public async Task Every_sealed_value_is_bound_to_its_provider_its_purpose_and_its_person_also_in_the_queue_and_the_flow()
    {
        await using var r = await Rig.CreateAsync();
        var until = r.Clock.GetUtcNow().AddHours(1);
        var owners = new[] { OutsideStore.Owner("refresh", "google", r.Anna), OutsideStore.Owner("access", "google", r.Anna), OutsideStore.Owner("verifier", "google", r.Anna), OutsideStore.Owner("code", "google", r.Anna),
            OutsideStore.Owner("revoke", "google", r.Anna), OutsideStore.Owner("refresh", "other", r.Anna), OutsideStore.Owner("refresh", "google", r.Ben), OutsideStore.Owner("client", "google", null) };
        Assert.Equal(owners.Length, owners.Distinct().Count());
        await r.Store.SaveAsync(r.Anna, "google", "acc", "refresh-one", "access-one", until, "s", Ct);
        await r.Store.SaveFlowAsync("google", OutsideRules.StateHash("st"), r.Ben, "h", "the-verifier-value", "http://localhost/cb", Ct);
        await r.Store.SetFlowCodeAsync("google", OutsideRules.StateHash("st"), "the-code-value", Ct);
        string? Open(string sealedValue, Guid owner) => r.Box.Decrypt(Convert.FromBase64String(sealedValue), owner);
        var verifier = await r.Scalar<string>("select verifier_sealed from outside_flows");
        var code = await r.Scalar<string>("select code_sealed from outside_flows");
        Assert.Equal("the-verifier-value", Open(verifier, OutsideStore.Owner("verifier", "google", r.Ben)));
        Assert.Null(Open(verifier, OutsideStore.Owner("code", "google", r.Ben)));                           // the verifier is not the code
        Assert.Equal("the-code-value", Open(code, OutsideStore.Owner("code", "google", r.Ben)));
        Assert.Null(Open(code, OutsideStore.Owner("code", "other", r.Ben)));
        // a token copied into the queue by a disconnect keeps its own purpose; one the server queues is sealed as a revoke
        await r.Store.ForgetAsync(r.Anna, "google", Ct);
        await r.Store.QueueRevokeAsync(r.Ben, "google", "queued-token", ct: Ct);
        var rows = await Base.Data.Db.QueryAsync(r.Db.Data, "select purpose, token_sealed, user_id from outside_revoke_queue order by id", x => (Purpose: x.GetString(0), Sealed: x.GetString(1), User: x.GetGuid(2)), Ct);
        Assert.Equal(["refresh", "revoke"], rows.Select(x => x.Purpose));
        Assert.Equal("refresh-one", Open(rows[0].Sealed, OutsideStore.Owner("refresh", "google", rows[0].User)));
        Assert.Null(Open(rows[0].Sealed, OutsideStore.Owner("revoke", "google", rows[0].User)));
        Assert.Equal("queued-token", Open(rows[1].Sealed, OutsideStore.Owner("revoke", "google", rows[1].User)));
        Assert.Null(Open(rows[1].Sealed, OutsideStore.Owner("refresh", "google", rows[1].User)));
    }
}
