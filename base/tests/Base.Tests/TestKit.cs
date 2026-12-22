using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// An own schema per test in the test database (BASE_TEST_DB; scripts/test.sh starts a throwaway PostgreSQL and sets it).
/// Without it the database tests are skipped on a developer's machine and fail in CI (CI=true, 0.5.1, TEST-01): a workflow without its
/// database must never pass by skipping what protects. The same guard reaches every app as templates/app/tests/TestDbGuard.cs.
/// </summary>
internal sealed class TestDb : IAsyncDisposable
{
    public static string? Admin => Environment.GetEnvironmentVariable("BASE_TEST_DB");

    /// <summary>Whether the tests run in CI: every CI sets CI=true (GitHub Actions does).</summary>
    public static bool InCi(string? ci) => string.Equals(ci, "true", StringComparison.OrdinalIgnoreCase) || ci == "1";

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    public NpgsqlDataSource Data { get; private set; } = null!;
    public string ConnectionString { get; private set; } = "";

    public static IReadOnlyList<MigrationSet> Sets => [AccountsModule.Migrations, BaseApp.Migrations, StartApp.StartAppHost.Migrations];

    /// <param name="migrate">false: an empty schema (for the tests of the migrator itself)</param>
    public static async Task<TestDb> CreateAsync(bool migrate = true)
    {
        if (string.IsNullOrEmpty(Admin) && InCi(Environment.GetEnvironmentVariable("CI")))
            Assert.Fail("BASE_TEST_DB is not set, and in CI a database test never skips (TEST-01).");
        Assert.SkipWhen(string.IsNullOrEmpty(Admin), "BASE_TEST_DB is not set (use scripts/test.sh)");
        var t = new TestDb();
        await using (var admin = NpgsqlDataSource.Create(Admin!))
            await admin.ExecAsync($"create schema {t._schema}", TestContext.Current.CancellationToken);
        // small, short-lived pools: many tests side by side must not use up the connections of the test database
        t.ConnectionString = new NpgsqlConnectionStringBuilder(Admin!) { SearchPath = t._schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        t.Data = NpgsqlDataSource.Create(t.ConnectionString);
        if (migrate) await new Migrator(t.Data, Sets).RunAsync(TestContext.Current.CancellationToken);
        return t;
    }

    public Task<int> ExecAsync(string sql, params object?[] args) => Data.ExecAsync(sql, TestContext.Current.CancellationToken, args);

    public async Task<T> ScalarAsync<T>(string sql, params object?[] args) => (await Data.ScalarAsync<T>(sql, TestContext.Current.CancellationToken, args))!;

    public async ValueTask DisposeAsync()
    {
        await Data.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(Admin!);
        await admin.ExecAsync($"drop schema {_schema} cascade", CancellationToken.None);
    }
}

/// <summary>The account service on a test database, with a clock the test moves.</summary>
internal sealed class TestAccounts
{
    public const string Password = "correct horse battery";
    public const string Ip = "192.0.2.7";

    public ManualTime Clock { get; } = new(DateTimeOffset.UtcNow);
    public UserStore Users { get; }
    public SessionStore Sessions { get; }
    public AuditStore Audit { get; }
    public LoginLimiter Limiter { get; }
    public SetupCode SetupCode { get; } = new("TEST-CODE-0000");
    public AccountService Service { get; }
    public InviteStore Invites { get; }
    public SignInStepStore SignInSteps { get; }
    public RememberedDeviceStore Devices { get; }
    public PeopleService People { get; }
    public PeopleImport Import { get; }
    public HubAccounts Hub { get; }
    /// <summary>The hooks of a person's change the services are given (a test adds its own).</summary>
    public List<IPersonChanged> ChangeHooks { get; } = [];
    public AppRoles Roles { get; } = new([new(Base.Accounts.Roles.Admin, new Localized("Administrator")), new("member", new Localized("Member")), new("viewer", new Localized("Viewer"))]);

    // one hasher for all tests: its warm-up (the dummy hash) is paid once
    private static readonly PasswordHasher Hasher = new();

    /// <param name="secondFactorOptional">The second factor is the person's choice (<c>BaseAppOptions.SecondFactor</c> is Optional, decision 789); the tests' default is Required, the rule of before 2.0.1.</param>
    public TestAccounts(TestDb db, bool secondFactorOptional = false)
    {
        _db = db;
        var accountOptions = new AccountOptions("Test App", SecondFactor: secondFactorOptional ? SecondFactorMode.Optional : SecondFactorMode.Required);
        Users = new UserStore(db.Data, new SecretBox(TestKeys.Key));
        Sessions = new SessionStore(db.Data);
        Audit = new AuditStore(db.Data, Clock);
        SignInSteps = new SignInStepStore(db.Data);
        Devices = new RememberedDeviceStore(db.Data);
        Limiter = new LoginLimiter(Clock);
        Service = new AccountService(Users, Sessions, Hasher, Limiter, SetupCode, new EmergencyAccess(Clock), Audit, SignInSteps, Devices, accountOptions, Clock, NullLogger<AccountService>.Instance, changed: ChangeHooks);
        Invites = new InviteStore(db.Data, Clock);
        People = new PeopleService(Users, Sessions, Devices, Invites, Hasher, Limiter, Audit, Roles, accountOptions, Clock, [], NullLogger<PeopleService>.Instance, changed: ChangeHooks);
        Import = new PeopleImport(Users, Roles, Audit, Clock, NullLogger<PeopleImport>.Instance);
        Hub = new HubAccounts(Users, Sessions, Audit, Roles, NullLogger<HubAccounts>.Instance);
    }

    /// <summary>The hash of a password as an ASP.NET Core Identity table holds it (made by the framework's own hasher, version 3), for the import of a person with an old password.</summary>
    public static string LegacyHash(string password) => new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(new object(), password);

    /// <summary>A real hash of a password (one hasher for all tests: its warm-up is paid once), for a person a test signs in or confirms with their password.</summary>
    public Task<string> HashAsync(string password) => Hasher.HashAsync(password);

    /// <summary>The person behind a session token, as the guard sees them.</summary>
    public async Task<SessionIdentity> WhoAsync(string token) => (await Sessions.ResolveAsync(token, rotate: false))!;

    /// <summary>The same person as a caller of a service (the hooks of a person's deletion are asked with one): who they are and the session, nothing of their settings.</summary>
    public static Base.Service.Caller AsCaller(SessionIdentity who) => new(who.UserId, who.Roles[0], who.UserName, "system", "auto", null, who.Id, "", who.ViaHub);

    public async Task<Base.Service.Caller> CallerAsync(string token) => AsCaller(await WhoAsync(token));

    public string Code(string secret, int stepOffset = 0) => Totp.Hotp(Base32.Decode(secret), Clock.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds + stepOffset);

    /// <summary>Runs the first setup and returns the authenticator secret and the session token.</summary>
    public async Task<(string Secret, string Token, string[] Recovery)> SetUpAsync(string user = "jul")
    {
        var begin = await Service.BeginSetupAsync(SetupCode.Value, user, Password, Ip);
        Assert.True(begin.Ok, begin.Error?.Code);
        var finish = await Service.FinishSetupAsync(SetupCode.Value, user, Code(begin.Value.Secret), Ip, "test agent");
        Assert.True(finish.Ok, finish.Error?.Code);
        return (begin.Value.Secret, finish.Value.Token, begin.Value.Recovery);
    }

    private readonly TestDb _db;

    /// <summary>A person who set no authenticator up (an app with an optional second factor made them so, decisions 769 and 789), made directly: confirmed, a placeholder key nobody knows, no recovery codes.</summary>
    public async Task NoAuthenticatorPersonAsync(string name, string role = "member")
    {
        var made = await Users.CreateAsync(name, await HashAsync(Password), Totp.NewSecret(), confirmed: true, [], [role], replacePending: false);
        await _db.ExecAsync("update users set no_totp = true where id = $1", made.Id);
    }

    /// <summary>Moves the clock to a fresh time step, so the next code is not the one already used.</summary>
    public void NextStep() => Clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
}

/// <summary>The made-up secret key and setup code the tests give an app (never real ones, SEC-06).</summary>
internal static class TestKeys
{
    public const string SetupCode = "TEST-CODE-0000";
    public static readonly string Key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
}

/// <summary>Finds the files of the repository from the folder the tests run in.</summary>
internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "base.slnx"))) return dir.FullName;
        throw new InvalidOperationException("base.slnx not found above " + AppContext.BaseDirectory);
    }

    public static string Path_(params string[] parts) => Path.Combine([Root, .. parts]);
    public static string Read(params string[] parts) => File.ReadAllText(Path_(parts));

    /// <summary>Every CSS file of the look that is a source (relative to src/Base.Ui): the files listed in kit.parts in their order, then each part with a file of its own (c/&lt;name&gt;.css), so a rule moved out of the list is still looked at by the guards.</summary>
    public static List<string> StyleSources()
    {
        var listed = Base.Ui.KitCss.ReadParts(Read("src", "Base.Ui", "Styles", "kit.parts"));
        var own = Directory.EnumerateFiles(Path_("src", "Base.Ui", "Components"), "*.css", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path_("src", "Base.Ui"), f).Replace('\\', '/')).Where(f => !listed.Contains(f)).Order(StringComparer.Ordinal);
        return [.. listed, .. own];
    }

    private static string? _kit;
    /// <summary>The text of kit.css as the server puts it together at its start (decision 862): the parts of Styles/kit.parts, in order, in the layer legacy. The one way a test reads kit.css.</summary>
    private static string? _all;
    /// <summary>kit.css and every part file served on its own (Button.css, RowTick.css, Dock.css, TopBar.css ...): all the CSS of the look, for a test that asks where a rule is written and not in which layer.</summary>
    public static string AllCss() => _all ??= KitCss() + "\n" + string.Concat(StyleSources().Where(f => f.StartsWith("Components/", StringComparison.Ordinal) && !Base.Ui.KitCss.ReadParts(Read("src", "Base.Ui", "Styles", "kit.parts")).Contains(f)).Select(f => Read(["src", "Base.Ui", .. f.Split('/')]) + "\n"));

    public static string KitCss() => _kit ??= Base.Ui.KitCss.Build(Base.Ui.KitCss.ReadParts(Read("src", "Base.Ui", "Styles", "kit.parts")), p => Read(["src", "Base.Ui", .. p.Split('/')]));
}

/// <summary>Every line the app logs, with its exception, for tests that look at what the log holds.</summary>
internal sealed class TestLogs : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();
    public IReadOnlyList<string> Lines => [.. _lines];
    public string All => string.Join("\n", _lines);
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
    public void Dispose() { }

    private sealed class Logger(TestLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var args = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(" ", pairs.Select(p => p.Key + "=" + p.Value)) : "";
            owner._lines.Enqueue($"{category}: {formatter(state, exception)} [{args}] {exception}");
        }
    }
}
