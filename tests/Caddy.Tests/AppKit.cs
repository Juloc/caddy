// Made from the base (templates/app/tests/AppKit.cs): the app as a real server in memory on a test database, and a signed-in person.
using System.Net;
using Base.Accounts;
using Base.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Caddy.Tests;

/// <summary>
/// The app started in memory (its own migrations and the base's run at the start, in a schema of its own in the test database) and a person with a real session.
/// The database comes from BASE_TEST_DB (<c>base/tools/check.sh</c> and the CI workflow set it); without it a test is skipped on a developer's machine and fails in CI (TEST-01).
/// </summary>
internal sealed class AppKit : IAsyncDisposable
{
    /// <summary>The one name of the test database's setting. A test of its own that needs the database calls <see cref="Database"/> instead of reading a variable of its own.</summary>
    public const string DatabaseVariable = "BASE_TEST_DB";

    /// <summary>The connection string of the test database; skips the test without one on a developer's machine and fails it in CI (TEST-01).</summary>
    public static string Database() => TestDbGuard.Require(DatabaseVariable);

    /// <summary>
    /// The app's hosted services that are background work (the proxy loop, the log reader, the DDNS runner, the certificate and shield loops, the apps' applier...): <c>AppKit.StartAsync(background: false)</c> starts the app without them,
    /// so a test of a page or a service is not disturbed by work that nobody asked for. The base's own hosted services always run. Some are registered by a factory (<c>sp =&gt; sp.GetRequiredService&lt;T&gt;()</c>): those are found by the type the factory returns.
    /// </summary>
    internal static readonly Type[] BackgroundWork =
    [
        typeof(Caddy.Protection.ProtectionBackground), typeof(Caddy.Statistics.AccessLogReader), typeof(Caddy.Statistics.StatsMaintenance), typeof(Caddy.Dns.DdnsBackground), typeof(Caddy.Dns.DnsListBackground), typeof(Caddy.Dns.AcmeDnsTokenWriter),
        typeof(Caddy.Proxy.CertificateBackground), typeof(Caddy.Shield.ShieldApplier), typeof(Caddy.Shield.ShieldBackground), typeof(Caddy.Proxy.ProxyBackground), typeof(Caddy.Apps.AppApplier), typeof(Caddy.Apps.MaintenanceExpiry), typeof(Caddy.Live.MenuCountsBackground), typeof(Caddy.Notify.NotifyBackground),
    ];

    private static readonly string Key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
    private const string Ip = "192.0.2.7";

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    /// <summary>The data folder of this app: the statistics file (DuckDB) and the shield's files live in it, never in the folder the tests run from.</summary>
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "caddy-kit-" + Guid.NewGuid().ToString("N"));
    private NpgsqlDataSource _data = null!;
    public WebApplication App { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;

    /// <summary>The test database (the schema of this kit), for tests that put rows in or read what a page did.</summary>
    public NpgsqlDataSource Data => _data;

    public static async Task<AppKit> StartAsync(Action<IServiceCollection>? replace = null, bool background = true, Action<AppKit>? before = null, Action<WebApplicationBuilder>? configure = null)
    {
        var admin = Database();
        var kit = new AppKit();
        await using (var source = NpgsqlDataSource.Create(admin)) await using (var cmd = source.CreateCommand($"create schema {kit._schema}")) await cmd.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(admin) { SearchPath = kit._schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        kit._data = NpgsqlDataSource.Create(connection);
        kit.App = CaddyHost.Build([], b =>
        {
            b.Configuration["BASE_DB"] = connection;
            b.Configuration["BASE_SECRET_KEY"] = Key;
            b.Configuration["BASE_SETUP_CODE"] = "TEST-CODE-0000";
            b.Configuration["BASE_DATA"] = kit.DataDir;
            configure?.Invoke(b);
            b.WebHost.UseTestServer();
            // the test server knows no client address: every request comes from the same made-up one, as it would from one browser
            b.Services.AddTransient<IStartupFilter, ClientFilter>();
            // the DNS lists are filled only where a test asks for it (it calls the provider by itself)
            b.Host.UseServiceProviderFactory(new WithoutBackgroundWork(background ? [typeof(Caddy.Dns.DnsListBackground)] : BackgroundWork));
        }, replace: replace);
        before?.Invoke(kit);   // a test that needs a file in the data folder before the start (install.json)
        await CaddyHost.StartAsync(kit.App);
        kit.Client = kit.App.GetTestClient();
        return kit;
    }

    /// <summary>Takes the listed hosted services out of the registrations at the moment the container is made, after the app has registered everything.</summary>
    internal sealed class WithoutBackgroundWork(Type[] types) : IServiceProviderFactory<IServiceCollection>
    {
        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection services)
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService) && (d.ImplementationType is { } t ? types.Contains(t) : d.ImplementationFactory is { } f && types.Contains(f.Method.ReturnType))).ToList()) services.Remove(d);
            return new DefaultServiceProviderFactory().CreateServiceProvider(services);
        }
    }

    private sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse(Ip); return n(ctx); });
            next(app);
        };
    }

    /// <summary>A person with a made-up password hash that no password matches (nobody can sign in with it) and a session; returns the id and the cookie value.</summary>
    public async Task<(Guid Id, string Token)> AddPersonAsync(string name, string role)
    {
        var users = App.Services.GetRequiredService<UserStore>();
        var sessions = App.Services.GetRequiredService<SessionStore>();
        var user = await users.CreateAsync(name, "!no-password-matches-this", "made-up-secret", confirmed: true, [], [role], replacePending: false);
        return (user.Id, await sessions.CreateAsync(user.Id, Ip, "test agent"));
    }

    /// <summary>Runs one statement of a script of this test project (a file next to the test binary) with the person's id as $1.</summary>
    public async Task SeedAsync(string file, Guid person)
    {
        await using var cmd = _data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file)));
        cmd.Parameters.Add(new NpgsqlParameter { Value = person });
        await cmd.ExecuteNonQueryAsync();
    }

    public HttpRequestMessage Get(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(CaddyHost.AppIdValue), https: false) + "=" + token);
        return request;
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (App is not null) await App.DisposeAsync();
        await _data.DisposeAsync();
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
        await using var admin = NpgsqlDataSource.Create(Database());
        await using var cmd = admin.CreateCommand($"drop schema {_schema} cascade");
        await cmd.ExecuteNonQueryAsync();
    }
}
