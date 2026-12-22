using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using StartApp;

namespace Base.Tests;

/// <summary>
/// <c>BaseAppOptions.Schema</c> (decision 746): an app whose database already holds tables of its own keeps the tables of the base in a schema of its own.
/// Each test makes a throwaway database (the test database's own schema per test would be the very Search Path the option sets), with a table <c>users</c> in
/// <c>public</c> as an existing app would have, and removes it again.
/// </summary>
public class OwnSchemaTests
{
    private sealed class Throwaway : IAsyncDisposable
    {
        private readonly string _name = "t_" + Guid.NewGuid().ToString("N");
        public string ConnectionString { get; private set; } = "";
        /// <summary>A source with no Search Path of its own (the schema "public"), to look at and to set up the legacy table.</summary>
        public NpgsqlDataSource Plain { get; private set; } = null!;

        public static async Task<Throwaway> CreateAsync()
        {
            if (string.IsNullOrEmpty(TestDb.Admin) && TestDb.InCi(Environment.GetEnvironmentVariable("CI")))
                Assert.Fail("BASE_TEST_DB is not set, and in CI a database test never skips (TEST-01).");
            Assert.SkipWhen(string.IsNullOrEmpty(TestDb.Admin), "BASE_TEST_DB is not set (use scripts/test.sh)");
            var t = new Throwaway();
            await using (var admin = NpgsqlDataSource.Create(TestDb.Admin!))
                await admin.ExecAsync($"create database {t._name}", TestContext.Current.CancellationToken);
            t.ConnectionString = new NpgsqlConnectionStringBuilder(TestDb.Admin!) { Database = t._name, MaxPoolSize = 10, ConnectionIdleLifetime = 15 }.ConnectionString;
            t.Plain = NpgsqlDataSource.Create(t.ConnectionString);
            return t;
        }

        /// <summary>The table an app of its own had before it moved onto the base: it has a name the base uses too.</summary>
        public async Task AddLegacyUsersAsync()
        {
            await Plain.ExecAsync("create table public.users (legacy_id int primary key, legacy_name text not null)", TestContext.Current.CancellationToken);
            await Plain.ExecAsync("insert into public.users values (1, 'kept')", TestContext.Current.CancellationToken);
        }

        public Task<string[]> TablesOfAsync(string schema) =>
            Plain.QueryAsync("select table_name::text from information_schema.tables where table_schema = $1 order by 1", r => r.GetString(0), TestContext.Current.CancellationToken, schema).ContinueWith(t => t.Result.ToArray(), TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await Plain.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
            await using var admin = NpgsqlDataSource.Create(TestDb.Admin!);
            await admin.ExecAsync($"drop database if exists {_name} with (force)", CancellationToken.None);
        }
    }

    private static MigrationSet[] Sets => [.. TestDb.Sets];

    [Fact]
    public async Task Without_a_schema_the_tables_are_in_public_as_before()
    {
        await using var db = await Throwaway.CreateAsync();
        await using var data = Database.Create(db.ConnectionString);
        var applied = await new Migrator(data, Sets).RunAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(applied);
        var inPublic = await db.TablesOfAsync("public");
        Assert.Contains("schema_migrations", inPublic);
        Assert.Contains("users", inPublic);
        Assert.Contains("sessions", inPublic);
    }

    [Fact]
    public async Task With_a_schema_the_tables_and_the_history_live_in_it_and_a_table_of_public_is_left_alone()
    {
        await using var db = await Throwaway.CreateAsync();
        await db.AddLegacyUsersAsync();
        await using var data = Database.Create(db.ConnectionString, schema: "app_base");
        var applied = await new Migrator(data, Sets, schema: "app_base").RunAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(applied);
        var own = await db.TablesOfAsync("app_base");
        Assert.Contains("schema_migrations", own);
        Assert.Contains("users", own);
        Assert.Contains("sessions", own);
        Assert.Equal(applied.Count, await data.ScalarAsync<long>("select count(*) from schema_migrations", TestContext.Current.CancellationToken));

        // public holds the app's own table, unchanged, and nothing of the base
        Assert.Equal(["users"], await db.TablesOfAsync("public"));
        var legacy = await db.Plain.QueryAsync("select legacy_id, legacy_name from public.users", r => (r.GetInt32(0), r.GetString(1)), TestContext.Current.CancellationToken);
        Assert.Equal([(1, "kept")], legacy);
        var columns = await db.Plain.QueryAsync("select column_name::text from information_schema.columns where table_schema = 'public' and table_name = 'users' order by 1", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(["legacy_id", "legacy_name"], columns);

        // the base does not see it: "users" without a schema is the base's, and the app has to say public.users
        Assert.Equal("app_base", await data.ScalarAsync<string>("select current_schema()::text", TestContext.Current.CancellationToken));
        Assert.Equal(0L, await data.ScalarAsync<long>("select count(*) from users", TestContext.Current.CancellationToken));
        Assert.Equal(1L, await data.ScalarAsync<long>("select count(*) from public.users", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_read_source_has_the_same_schema_and_cannot_write()
    {
        await using var db = await Throwaway.CreateAsync();
        await using var pair = Database.CreatePair(db.ConnectionString, schema: "app_base");
        await new Migrator(pair.Write, Sets, schema: "app_base").RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("app_base", await pair.Read.ScalarAsync<string>("select current_schema()::text", TestContext.Current.CancellationToken));
        Assert.Equal(0L, await pair.Read.ScalarAsync<long>("select count(*) from users", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PostgresException>(() => pair.Read.ExecAsync("delete from users", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_second_start_is_idempotent()
    {
        await using var db = await Throwaway.CreateAsync();
        await db.AddLegacyUsersAsync();
        await using var data = Database.Create(db.ConnectionString, schema: "app_base");
        var first = await new Migrator(data, Sets, schema: "app_base").RunAsync(TestContext.Current.CancellationToken);
        var second = await new Migrator(data, Sets, schema: "app_base").RunAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(first);
        Assert.Empty(second);
        Assert.Equal(1L, await db.Plain.ScalarAsync<long>("select count(*) from pg_namespace where nspname = 'app_base'", TestContext.Current.CancellationToken));
        Assert.Equal(first.Count, await data.ScalarAsync<long>("select count(*) from schema_migrations", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_existing_schema_is_used_without_the_right_to_create_one()
    {
        await using var db = await Throwaway.CreateAsync();
        await db.Plain.ExecAsync("create schema app_base", TestContext.Current.CancellationToken);
        await using var data = Database.Create(db.ConnectionString, schema: "app_base");
        var applied = await new Migrator(data, Sets, schema: "app_base").RunAsync(TestContext.Current.CancellationToken);
        Assert.NotEmpty(applied);
        Assert.Contains("schema_migrations", await db.TablesOfAsync("app_base"));
    }

    [Theory]
    [InlineData("Public")]
    [InlineData("public")]
    [InlineData("a-b")]
    [InlineData("x;drop")]
    [InlineData("App_Base")]
    [InlineData("1abc")]
    [InlineData("")]
    [InlineData("pg_catalog")]
    [InlineData("information_schema")]
    [InlineData("a b")]
    [InlineData("a\"b")]
    public void A_name_that_is_not_a_plain_identifier_is_refused(string name)
    {
        Assert.Throws<InvalidOperationException>(() => Database.CheckSchema(name));
        Assert.Throws<InvalidOperationException>(() => Database.Check("Host=127.0.0.1;Database=x", name));
        Assert.Throws<InvalidOperationException>(() => Database.Create("Host=127.0.0.1;Database=x", schema: name));
        Assert.Throws<InvalidOperationException>(() => Database.CreatePair("Host=127.0.0.1;Database=x", schema: name));
        Assert.Throws<InvalidOperationException>(() => new Migrator(NpgsqlDataSource.Create("Host=127.0.0.1;Database=x"), [], schema: name));
    }

    [Fact]
    public void A_name_of_64_characters_is_refused_and_one_of_63_passes()
    {
        Assert.Throws<InvalidOperationException>(() => Database.CheckSchema(new string('a', 64)));
        Assert.Equal(new string('a', 63), Database.CheckSchema(new string('a', 63)));
        Assert.Equal("_x9", Database.CheckSchema("_x9"));
    }

    [Fact]
    public void A_connection_string_with_another_search_path_is_refused_and_the_same_one_passes()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Database.Check("Host=127.0.0.1;Database=x;Search Path=other", "app_base"));
        Assert.Contains("Search Path", e.Message);
        Assert.Throws<InvalidOperationException>(() => Database.CreatePair("Host=127.0.0.1;Database=x;Search Path=public", schema: "app_base"));
        Database.Check("Host=127.0.0.1;Database=x;Search Path=app_base", "app_base");
        Database.Check("Host=127.0.0.1;Database=x;Search Path=anything", null);       // no own schema: nothing changes for an app that sets its own Search Path
    }

    [Theory]
    [InlineData("public")]
    [InlineData("x;drop")]
    public void The_start_of_an_app_stops_on_a_wrong_schema(string name)
    {
        Assert.Throws<InvalidOperationException>(() => StartAppHost.Build([], b => b.Configuration["BASE_DB"] = "Host=127.0.0.1;Database=x", o => o with { Schema = name }));
    }

    [Fact]
    public void The_start_of_an_app_stops_when_the_connection_string_names_another_search_path()
    {
        Assert.Throws<InvalidOperationException>(() => StartAppHost.Build([], b => b.Configuration["BASE_DB"] = "Host=127.0.0.1;Database=x;Search Path=other", o => o with { Schema = "app_base" }));
    }

    [Fact]
    public async Task An_app_starts_twice_with_a_schema_beside_the_tables_of_its_own()
    {
        await using var db = await Throwaway.CreateAsync();
        await db.AddLegacyUsersAsync();
        for (var run = 1; run <= 2; run++)
        {
            var app = StartAppHost.Build([], b =>
            {
                b.Configuration["BASE_DB"] = db.ConnectionString;
                b.Configuration["BASE_SECRET_KEY"] = TestKeys.Key;
                b.Configuration["BASE_SETUP_CODE"] = TestKeys.SetupCode;
                b.WebHost.UseTestServer();
            }, o => o with { Schema = "app_base" });
            try
            {
                await StartAppHost.StartAsync(app);
                var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);
                Assert.True((int)response.StatusCode < 500, $"run {run}: {response.StatusCode}");
            }
            finally { await app.DisposeAsync(); }
        }
        var own = await db.TablesOfAsync("app_base");
        Assert.Contains("schema_migrations", own);
        Assert.Contains("users", own);
        Assert.Contains("sk_items", own);          // the app's own scripts run in the same schema
        Assert.Equal(["users"], await db.TablesOfAsync("public"));
    }
}
