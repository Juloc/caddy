using Base.Data;
using Npgsql;

namespace Base.Tests;

public class MigratorTests
{
    private static MigrationSet Set(string name, params (string File, string Sql)[] scripts) =>
        MigrationSet.From(name, [.. scripts.Select(s => new Migration($"{name}/{s.File}", s.Sql))]);

    [Fact]
    public async Task Scripts_run_in_the_order_of_their_numbers_and_only_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var set = Set("demo", ("002_more", "alter table t add column b int"), ("001_first", "create table t (a int)"));

        var first = await new Migrator(db.Data, [set]).RunAsync();
        Assert.Equal(["demo/001_first", "demo/002_more"], first);

        var second = await new Migrator(db.Data, [set]).RunAsync();
        Assert.Empty(second);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
    }

    [Fact]
    public async Task A_new_script_is_added_later_and_sets_run_in_the_order_given()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await new Migrator(db.Data, [Set("one", ("001_a", "create table a (x int)"))]).RunAsync();
        var applied = await new Migrator(db.Data, [Set("one", ("001_a", "create table a (x int)"), ("002_b", "create table b (x int)")), Set("two", ("001_c", "create table c (y int)"))]).RunAsync();
        Assert.Equal(["one/002_b", "two/001_c"], applied);
    }

    [Fact]
    public async Task A_changed_applied_script_stops_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a int)"))]).RunAsync();
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a bigint)"))]).RunAsync());
        Assert.Contains("demo/001_first", e.Message);
        // line endings of the checkout do not count as a change
        Assert.Equal(new Migration("x/001_a", "a\r\nb").Checksum, new Migration("x/001_a", "a\nb").Checksum);
    }

    [Fact]
    public async Task A_failing_script_leaves_nothing_behind()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var set = Set("demo", ("001_ok", "create table ok (a int)"), ("002_broken", "create table half (a int); select no_such_function()"));
        await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => new Migrator(db.Data, [set]).RunAsync());
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
        Assert.False(await db.ScalarAsync<bool>("select exists (select 1 from information_schema.tables where table_schema = current_schema() and table_name = 'half')"));
    }

    [Fact]
    public void A_number_used_twice_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => Set("demo", ("001_a", "select 1"), ("001_b", "select 1")));
    }

    [Fact]
    public async Task Two_servers_starting_together_apply_each_script_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var set = Set("demo", ("001_first", "create table t (a int)"), ("002_second", "insert into t values (1)"));
        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => new Migrator(db.Data, [set]).RunAsync()));
        Assert.Equal(2, runs.Sum(r => r.Count));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from t"));
    }

    [Fact]
    public void The_scripts_of_the_base_and_the_start_app_are_named_and_numbered_properly()
    {
        var sets = TestDb.Sets;
        Assert.Equal(["accounts", "web", "startapp"], sets.Select(s => s.Name));
        Assert.All(sets, s => Assert.NotEmpty(s.Scripts));
        Assert.All(sets.SelectMany(s => s.Scripts), m => Assert.Matches("^[a-z]+/[0-9]{3}_[a-z0-9_]+$", m.Id));
    }

    [Fact]
    public async Task The_table_of_the_migrator_has_a_default_name_and_can_be_set()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var set = Set("demo", ("001_first", "create table t (a int)"));
        await new Migrator(db.Data, [set]).RunAsync();
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
        Assert.Equal("schema_migrations", Migrator.DefaultTable);
    }

    [Fact]
    public async Task A_custom_table_works_beside_a_foreign_schema_migrations_that_stays_untouched()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await db.ExecAsync("create table schema_migrations (version bigint primary key, name text)");
        await db.ExecAsync("insert into schema_migrations values (7, 'foreign')");

        var set = Set("demo", ("001_first", "create table t (a int)"), ("002_more", "alter table t add column b int"));
        Assert.Equal(["demo/001_first", "demo/002_more"], await new Migrator(db.Data, [set], "base_migrations").RunAsync());
        Assert.Empty(await new Migrator(db.Data, [set], "base_migrations").RunAsync());
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from base_migrations"));
        // a changed script is still caught in the custom table
        await Assert.ThrowsAsync<InvalidOperationException>(() => new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a bigint)"))], "base_migrations").RunAsync());

        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
        Assert.Equal("foreign", await db.ScalarAsync<string>("select name from schema_migrations where version = 7"));
    }

    [Fact]
    public async Task BeforeMigrations_runs_once_with_the_pending_ids_and_not_when_nothing_is_pending()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var calls = new List<string[]>();
        Task Before(IReadOnlyList<string> ids, CancellationToken _) { calls.Add([.. ids]); return Task.CompletedTask; }
        var one = Set("demo", ("001_first", "create table t (a int)"));
        await new Migrator(db.Data, [one], beforeMigrations: Before).RunAsync();
        Assert.Equal([["demo/001_first"]], calls);

        // up to date: not called
        await new Migrator(db.Data, [one], beforeMigrations: Before).RunAsync();
        Assert.Single(calls);

        // two new scripts: once, with both ids in the order they run
        var more = Set("demo", ("001_first", "create table t (a int)"), ("002_b", "alter table t add column b int"), ("003_c", "alter table t add column c int"));
        await new Migrator(db.Data, [more], beforeMigrations: Before).RunAsync();
        Assert.Equal(2, calls.Count);
        Assert.Equal(["demo/002_b", "demo/003_c"], calls[1]);
    }

    [Fact]
    public async Task BeforeMigrations_sees_the_database_before_the_first_script_and_an_exception_leaves_the_history_untouched()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a int)"))]).RunAsync();
        var two = Set("demo", ("001_first", "create table t (a int)"), ("002_b", "alter table t add column b int"));
        long seen = -1;
        var stop = new InvalidOperationException("the backup failed");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => new Migrator(db.Data, [two], beforeMigrations: (_, ct) =>
        {
            seen = db.ScalarAsync<long>("select count(*) from schema_migrations").GetAwaiter().GetResult();
            throw stop;
        }).RunAsync());
        Assert.Same(stop, e.InnerException);
        Assert.Equal(1, seen);      // nothing of the new scripts was applied when the step ran
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
        Assert.False(await db.ScalarAsync<bool>("select exists (select 1 from information_schema.columns where table_schema = current_schema() and table_name = 't' and column_name = 'b')"));

        // the advisory lock was let go: the next start works
        Assert.Equal(["demo/002_b"], await new Migrator(db.Data, [two]).RunAsync());
    }

    [Fact]
    public async Task A_network_error_in_BeforeMigrations_runs_the_step_once_and_fails_the_start_without_the_retry()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var calls = 0;
        var migrator = new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a int)"))], beforeMigrations: (_, _) => { calls++; throw new NpgsqlException("the backup server is gone"); });
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Database.MigrateWithRetryAsync(migrator, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, TestContext.Current.CancellationToken));
        Assert.IsType<NpgsqlException>(e.InnerException);
        Assert.Equal(1, calls);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
    }

    [Fact]
    public async Task BeforeMigrations_is_not_called_for_a_changed_script_and_not_by_the_restore_variants()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var calls = 0;
        Task Before(IReadOnlyList<string> ids, CancellationToken _) { calls++; return Task.CompletedTask; }
        await new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a int)"))]).RunAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new Migrator(db.Data, [Set("demo", ("001_first", "create table t (a bigint)"), ("002_b", "select 1"))], beforeMigrations: Before).RunAsync());
        Assert.Equal(0, calls);

        // the restore variants run in the caller's transaction and do not call it
        await using var restore = await TestDb.CreateAsync(migrate: false);
        var set = Set("demo", ("001_first", "create table t (a int)"), ("002_b", "alter table t add column b int"));
        await using var conn = await restore.Data.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var tx = await conn.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var migrator = new Migrator(restore.Data, [set], beforeMigrations: Before);
        await migrator.RunUpToAsync(conn, tx, Dump(set, "demo/001_first"), TestContext.Current.CancellationToken);
        await migrator.RunRemainingAsync(conn, tx, TestContext.Current.CancellationToken);
        await tx.RollbackAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a;drop table t")]
    [InlineData("a-b")]
    [InlineData("a.b")]
    [InlineData("\"a\"")]
    [InlineData("1abc")]
    [InlineData("ä")]
    [InlineData("a\n")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_table_name_that_is_not_a_plain_identifier_is_refused(string name)
    {
        Assert.Throws<ArgumentException>(() => new Migrator(null!, [], name));
    }

    [Fact]
    public void A_plain_table_name_is_accepted()
    {
        _ = new Migrator(null!, [], "My_table_2");
    }

    // Restoring a dump of an older version (decision 606): migrate up to the dump, copy the rows, then run the rest, in one transaction.
    private static readonly (string, string)[] Old = [("001_first", "create table t (a int)")];

    private static MigrationSet WithDataStep(params (string File, string Sql)[] more) =>
        Set("demo", [.. Old, ("002_double", "alter table t add column b int; update t set b = a * 10"), .. more]);

    // the dump's migrations table as the restore reads it: id to checksum, here taken from the set itself
    private static Dictionary<string, string> Dump(MigrationSet set, params string[] ids) =>
        set.Scripts.Where(m => ids.Contains(m.Id)).ToDictionary(m => m.Id, m => m.Checksum);

    [Fact]
    public async Task A_restore_runs_the_data_steps_of_the_newer_scripts_on_the_restored_rows()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        var migrator = new Migrator(db.Data, [WithDataStep()]);
        await using var conn = await db.Data.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        Assert.Equal(["demo/001_first"], await migrator.RunUpToAsync(conn, tx, Dump(WithDataStep(), "demo/001_first"), ct));
        await conn.ExecAsync(tx, "insert into t (a) values (1), (2)", ct);
        Assert.Equal(["demo/002_double"], await migrator.RunRemainingAsync(conn, tx, ct));
        await tx.CommitAsync(ct);

        Assert.Equal(30L, await db.ScalarAsync<long>("select sum(b) from t"));
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from schema_migrations"));
        Assert.Empty(await migrator.RunAsync(ct)); // nothing is left for the normal start
    }

    [Fact]
    public async Task A_dump_made_under_an_edited_script_and_a_target_that_already_holds_later_scripts_are_refused()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        var migrator = new Migrator(db.Data, [WithDataStep()]);

        // another checksum for a known id: the dump was made under another text of that script
        await using (var conn = await db.Data.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.RunUpToAsync(conn, tx, new Dictionary<string, string> { ["demo/001_first"] = "0000" }, ct));
            Assert.Contains("demo/001_first", e.Message);
        }
        // a target that was migrated to the newest schema (the app ran) is refused: the rows would skip the data step of 002
        await migrator.RunAsync(ct);
        await using (var conn = await db.Data.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.RunUpToAsync(conn, tx, Dump(WithDataStep(), "demo/001_first"), ct));
            Assert.Contains("demo/002_double", e.Message);
        }
    }

    [Fact]
    public async Task A_dump_that_names_a_migration_this_version_does_not_know_is_refused_before_anything_runs()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        var migrator = new Migrator(db.Data, [WithDataStep()]);
        await using var conn = await db.Data.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.RunUpToAsync(conn, tx, new Dictionary<string, string> { ["demo/001_first"] = WithDataStep().Scripts[0].Checksum, ["demo/009_from_the_future"] = "x" }, ct));
        Assert.Contains("demo/009_from_the_future", e.Message);
        await tx.RollbackAsync(ct);
        Assert.False(await db.ScalarAsync<bool>("select exists (select 1 from information_schema.tables where table_schema = current_schema() and table_name = 't')"));
    }

    [Fact]
    public async Task A_failure_in_the_remaining_scripts_rolls_the_whole_restore_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        var migrator = new Migrator(db.Data, [WithDataStep(("003_broken", "select no_such_function()"))]);
        await using (var conn = await db.Data.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await migrator.RunUpToAsync(conn, tx, Dump(WithDataStep(), "demo/001_first"), ct);
            await conn.ExecAsync(tx, "insert into t (a) values (1)", ct);
            await Assert.ThrowsAnyAsync<PostgresException>(() => migrator.RunRemainingAsync(conn, tx, ct));
            await tx.RollbackAsync(ct);
        }
        Assert.False(await db.ScalarAsync<bool>("select exists (select 1 from information_schema.tables where table_schema = current_schema() and table_name in ('t', 'schema_migrations'))"));
    }

    [Fact]
    public async Task A_restore_waits_for_a_normal_start_that_holds_the_lock()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        var migrator = new Migrator(db.Data, [WithDataStep()]);
        // a second session holds the session lock RunAsync takes
        await using var holder = await db.Data.OpenConnectionAsync(ct);
        await holder.ExecAsync(null, "select pg_advisory_lock($1)", ct, 0x42415345_4D494752L);
        await using var conn = await db.Data.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var waiting = migrator.RunUpToAsync(conn, tx, Dump(WithDataStep(), "demo/001_first"), ct);
        await Task.Delay(300, ct);
        Assert.False(waiting.IsCompleted);
        await holder.ExecAsync(null, "select pg_advisory_unlock($1)", ct, 0x42415345_4D494752L);
        Assert.Equal(["demo/001_first"], await waiting);
        await tx.RollbackAsync(ct);
    }
}
