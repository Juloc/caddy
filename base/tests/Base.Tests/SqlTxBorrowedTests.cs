using Base.Data;
using Npgsql;

namespace Base.Tests;

/// <summary>Decision 867: a view of somebody else's transaction hands out its connection and transaction; what runs on them commits or rolls back with that transaction. A view that owns its transaction does not.</summary>
public sealed class SqlTxBorrowedTests
{
    [Fact]
    public async Task WritesOnTheBorrowedConnectionCommitAndRollBackWithTheOwner()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        await db.ExecAsync("create table borrowed (v int)");

        foreach (var commit in new[] { false, true })
        {
            await using var conn = await db.Data.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var (c, t) = SqlTx.Over(conn, tx).Borrowed;
            Assert.Same(conn, c);
            Assert.Same(tx, t);
            await using (var cmd = new NpgsqlCommand("insert into borrowed values (1)", c, t)) await cmd.ExecuteNonQueryAsync(ct);
            if (commit) await tx.CommitAsync(ct); else await tx.RollbackAsync(ct);
        }

        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from borrowed"));
    }

    [Fact]
    public async Task AViewThatOwnsItsTransactionDoesNotHandItOut()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var own = await SqlTx.BeginAsync(db.Data, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => own.Borrowed);
    }
}
