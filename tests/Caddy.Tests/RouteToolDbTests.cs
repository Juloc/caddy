using Base.Data;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The two bits of state the route tools keep in the database (docs/ROUTE-TOOLS.md): the gap between a token's applies, and which routes a tool staged. Against the real database.</summary>
public sealed class RouteToolDbTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    public RouteToolDbTests(TestDb t) => _t = t;

    [Fact]
    public async Task The_gap_is_kept_per_token_and_only_a_stamp_starts_it()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate tool_apply_stamp", default);
        var store = new RevisionStore(_t.Db);
        Assert.False(await store.AppliedRecentlyAsync("token-a", TimeSpan.FromSeconds(30), default));   // a refusal stamps nothing: still free
        await store.StampAppliedAsync("token-a", default);
        Assert.True(await store.AppliedRecentlyAsync("token-a", TimeSpan.FromSeconds(30), default));
        Assert.False(await store.AppliedRecentlyAsync("token-b", TimeSpan.FromSeconds(30), default));   // another token
        await _t.Db.ExecAsync("update tool_apply_stamp set at = now() - interval '31 seconds'", default);
        Assert.False(await store.AppliedRecentlyAsync("token-a", TimeSpan.FromSeconds(30), default));   // the gap has passed
    }

    [Fact]
    public async Task What_waits_during_the_update_gets_the_ai_as_its_author()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate tool_staged, pending_by", default);
        var mine = Guid.CreateVersion7();
        await _t.Db.ExecAsync("insert into tool_staged (route_id) values ($1)", default, mine.ToString());
        using var sql = new StreamReader(typeof(RevisionStore).Assembly.GetManifestResourceStream(typeof(RevisionStore).Assembly.GetManifestResourceNames().Single(n => n.EndsWith("038_pending_by.sql", StringComparison.Ordinal)))!);
        var seed = (await sql.ReadToEndAsync(TestContext.Current.CancellationToken)).Split('\n').Single(l => l.StartsWith("insert into pending_by", StringComparison.Ordinal));
        await _t.Db.ExecAsync(seed, default);
        Assert.Equal([(mine, "AI", true)], await _t.Db.QueryAsync("select route_id, actor, tool from pending_by", r => (r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), default));
    }

    [Fact]
    public async Task What_a_tool_staged_is_remembered_until_a_seal_or_a_discard_clears_it()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate tool_staged", default);
        var store = new RevisionStore(_t.Db);
        var mine = Guid.CreateVersion7();
        await _t.Db.ExecAsync("insert into tool_staged (route_id) values ($1)", default, mine.ToString());
        Assert.Contains(mine.ToString(), await store.StagedByToolsAsync(default));
        await store.ClearStagedAsync(default);
        Assert.Empty(await store.StagedByToolsAsync(default));

        // a seal (any apply: the draft is what runs now) clears it too
        await _t.Db.ExecAsync("insert into tool_staged (route_id) values ($1)", default, mine.ToString());
        var rev = await store.InsertAsync(new(null, "t", "", "apply", null, new Snapshot([], [], []), "{}", "d1", "applying", null, null), default);
        await store.SealAppliedAsync(rev.Id, "d1", default);
        Assert.Empty(await store.StagedByToolsAsync(default));
    }
}
