using Base.Data;

namespace Base.Tests;

/// <summary>A function that only reads takes an <see cref="ISqlRead"/> and works with the reads of a request and inside the transaction of a write (decision 584), against a real PostgreSQL.</summary>
public class SqlReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A read of an app: one statement, then two together in a batch; it knows nothing of what carries it.</summary>
    private static async Task<(List<long> Numbers, List<string> Words, long Count)> ReadAsync(ISqlRead sql)
    {
        var numbers = await sql.QueryAsync("select n from generate_series(1, $1) n order by n", static r => r.GetInt64(0), Ct, 3);
        var batch = sql.Batch();
        var words = batch.Add("select w from unnest(array['b', 'a']) w order by w", static r => r.GetString(0));
        var count = batch.Add("select count(*) from generate_series(1, $1)", static r => r.GetInt64(0), 5);
        await batch.RunAsync(Ct);
        return (numbers, words.Items, count.Items[0]);
    }

    [Fact]
    public async Task One_read_function_works_with_the_scope_of_a_request_and_with_a_transaction()
    {
        await using var db = await TestDb.CreateAsync();

        await using var scope = new SqlScope(db.Data);
        var fromScope = await ReadAsync(scope);
        Assert.Equal([1L, 2, 3], fromScope.Numbers);
        Assert.Equal(["a", "b"], fromScope.Words);
        Assert.Equal(5L, fromScope.Count);
        Assert.Equal((2, 3), (scope.Trips, scope.Statements));            // the counting of the scope still sees both ways of asking

        await using var tx = await SqlTx.BeginAsync(db.Data, Ct);
        var fromTx = await ReadAsync(tx);
        Assert.Equal(fromScope.Numbers, fromTx.Numbers);
        Assert.Equal(fromScope.Words, fromTx.Words);
        Assert.Equal(fromScope.Count, fromTx.Count);
        Assert.Equal((2, 3), (tx.Trips, tx.Statements));
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task Through_the_interface_a_transaction_reads_its_own_writes_and_a_scope_does_not_see_them()
    {
        await using var db = await TestDb.CreateAsync();
        await using var tx = await SqlTx.BeginAsync(db.Data, Ct);
        await tx.ExecAsync("create temp table read_probe (x int) on commit drop", Ct);
        await tx.ExecAsync("insert into read_probe values (7)", Ct);
        ISqlRead read = tx;
        Assert.Equal([7], await read.QueryAsync("select x from read_probe", static r => r.GetInt32(0), Ct));
        var batch = read.Batch();
        var rows = batch.Add("select x + 1 from read_probe", static r => r.GetInt32(0));
        await batch.RunAsync(Ct);
        Assert.Equal([8], rows.Items);

        ISqlRead other = new SqlScope(db.Data);                                          // another connection: the temporary table is the transaction's alone
        await Assert.ThrowsAnyAsync<Exception>(async () => await other.QueryAsync("select x from read_probe", static r => r.GetInt32(0), Ct));
        await ((SqlScope)other).DisposeAsync();
        await tx.RollbackAsync();
    }
}
