using Base.Accounts;
using Base.Data;
using Base.Web;
using Npgsql;

namespace Caddy.Tests;

/// <summary>A real PostgreSQL for the tests that protect (TEST-01): one schema per test class, all migrations of the base and the app, dropped afterwards. Skipped without BASE_TEST_DB.</summary>
public sealed class TestDb : IAsyncLifetime
{
    private readonly string? _connection = Environment.GetEnvironmentVariable("BASE_TEST_DB");
    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    public NpgsqlDataSource Db { get; private set; } = null!;
    public bool Available => _connection is not null;

    public async ValueTask InitializeAsync()
    {
        if (_connection is null) return;
        await using (var admin = NpgsqlDataSource.Create(_connection)) await admin.ExecAsync($"create schema {_schema}", default);
        var b = new NpgsqlConnectionStringBuilder(_connection) { SearchPath = _schema, Pooling = true, MaxPoolSize = 10 };
        Db = NpgsqlDataSource.Create(b.ConnectionString);
        await new Migrator(Db, [AccountsModule.Migrations, BaseApp.Migrations, MigrationSet.FromAssembly(typeof(Program).Assembly, "app")]).RunAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is null) return;
        await Db.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(_connection);
        await admin.ExecAsync($"drop schema {_schema} cascade", default);
    }

    public void SkipIfMissing() => Assert.SkipUnless(Available, "no test database (BASE_TEST_DB); run base/tools/check.sh, which starts a throwaway PostgreSQL");
}
