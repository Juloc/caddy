using Base.Accounts;
using Base.Data;
using Base.Service;

namespace Base.Tests;

/// <summary>A second process of the same app reads the sessions of the base without rotating and without writing (SessionReader).</summary>
public class SessionReaderTests
{
    // the second process has a data source of its own: made like the web process's, from the same connection string (here with the schema of the test as its Search Path)
    private static SessionReader SecondProcess(TestDb db) => new(Database.Create(db.ConnectionString));

    private static Task<string> RowAsync(TestDb db) =>
        db.ScalarAsync<string>("select (row_to_json(s)::jsonb - 'last_seen')::text from sessions s");

    [Fact]
    public async Task A_fresh_token_resolves_and_only_last_seen_moves_and_only_after_the_throttle()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (_, token, _) = await a.SetUpAsync();
        await db.ExecAsync("update sessions set last_seen = now() - interval '2 days', rotated_at = now() - interval '13 hours'");
        var before = await db.ScalarAsync<string>("select (row_to_json(s)::jsonb - 'last_seen')::text from sessions s");

        var who = await SecondProcess(db).ResolveAsync(token, TestContext.Current.CancellationToken);
        Assert.NotNull(who);
        Assert.Equal("jul", who.UserName);
        Assert.True(who.Has(Roles.Admin));
        Assert.Null(who.NewToken);                                                  // it never rotates
        Assert.Equal(before, await db.ScalarAsync<string>("select (row_to_json(s)::jsonb - 'last_seen')::text from sessions s"));      // nothing but last_seen changed
        Assert.True(await db.ScalarAsync<bool>("select last_seen > now() - interval '1 minute' from sessions"));                       // idle for 2 days: kept fresh

        // inside the throttle it writes nothing
        await db.ExecAsync("update sessions set last_seen = now() - interval '2 minutes'");
        var seen = await db.ScalarAsync<string>("select last_seen::text from sessions");
        Assert.NotNull(await SecondProcess(db).ResolveAsync(token, TestContext.Current.CancellationToken));
        Assert.Equal(seen, await db.ScalarAsync<string>("select last_seen::text from sessions"));
        Assert.Null(await SecondProcess(db).ResolveAsync("unknown-token", TestContext.Current.CancellationToken));
        Assert.Null(await SecondProcess(db).ResolveAsync(new string('x', 500), TestContext.Current.CancellationToken));
        Assert.Null(await SecondProcess(db).ResolveAsync(SessionTokens.Hash(token), TestContext.Current.CancellationToken));      // the stored value opens nothing
    }

    [Fact]
    public async Task A_token_the_web_process_rotated_away_works_within_the_grace_and_not_after()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (_, token, _) = await a.SetUpAsync();
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours'");
        var rotated = (await a.Sessions.ResolveAsync(token, rotate: true))!.NewToken!;      // the web process renews the cookie
        var second = SecondProcess(db);
        var ct = TestContext.Current.CancellationToken;
        var before = await RowAsync(db);

        var viaOld = await second.ResolveAsync(token, ct);
        Assert.NotNull(viaOld);
        Assert.Null(viaOld.NewToken);
        Assert.Equal(SessionTokens.Hash(rotated), viaOld.Hash);                             // the same session, now under the new value
        Assert.Equal(viaOld.Id, (await second.ResolveAsync(rotated, ct))!.Id);
        Assert.Equal(before, await RowAsync(db));

        await db.ExecAsync("update sessions set prev_until = now() - interval '1 minute'");
        Assert.Null(await second.ResolveAsync(token, ct));                                  // the grace is over
        Assert.NotNull(await second.ResolveAsync(rotated, ct));
    }

    [Fact]
    public async Task A_session_used_only_through_the_reader_stays_valid_past_the_idle_window()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (_, token, _) = await a.SetUpAsync();
        var second = SecondProcess(db);
        var ct = TestContext.Current.CancellationToken;

        // used 29 days after the last sight, then another 29 days later: 58 days in all, valid only because the reader kept last_seen fresh
        await db.ExecAsync("update sessions set last_seen = now() - interval '29 days'");
        Assert.NotNull(await second.ResolveAsync(token, ct));
        await db.ExecAsync("update sessions set last_seen = last_seen - interval '29 days'");       // 29 days pass again
        Assert.True(await db.ScalarAsync<bool>("select last_seen > now() - interval '30 days' from sessions"));
        Assert.NotNull(await second.ResolveAsync(token, ct));
        // and the web process still sees it
        Assert.NotNull(await a.Sessions.ResolveAsync(token, rotate: false));
        // unused for more than the window it ends
        await db.ExecAsync("update sessions set last_seen = now() - interval '31 days'");
        Assert.Null(await second.ResolveAsync(token, ct));
    }

    [Fact]
    public async Task A_blocked_or_run_out_session_is_refused()
    {
        await using var db = await TestDb.CreateAsync();
        var a = new TestAccounts(db);
        var (_, token, _) = await a.SetUpAsync();
        var second = SecondProcess(db);
        var ct = TestContext.Current.CancellationToken;

        // a person who is blocked: the session row may still be there (a block made by hand), it opens nothing
        await db.ExecAsync("update users set state = 'blocked'");
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions"));
        Assert.Null(await second.ResolveAsync(token, ct));
        await db.ExecAsync("update users set state = 'active'");
        Assert.NotNull(await second.ResolveAsync(token, ct));

        await db.ExecAsync("update sessions set last_seen = now() - interval '31 days'");
        Assert.Null(await second.ResolveAsync(token, ct));
        await db.ExecAsync("update sessions set last_seen = now(), created_at = now() - interval '181 days'");
        Assert.Null(await second.ResolveAsync(token, ct));
    }

    [Fact]
    public void The_cookie_name_is_the_one_of_the_app()
    {
        // what the second process reads the cookie by: the same name the web process writes
        Assert.Equal("calendar_sid", Cookies.SessionName(new AppId("calendar"), https: false));
        Assert.Equal("__Host-calendar_sid", Cookies.SessionName(new AppId("calendar"), https: true));
    }
}
