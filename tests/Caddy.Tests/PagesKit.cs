// The app as a real server in memory on a test database, with a fake provider and a fake address finder, and people with real sessions: what the page tests of the domains and the DNS tab need beyond AppKit (a provider that behaves like the real one,
// the token of a person's forms, a post as the page's own form sends it).
using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Caddy.Tests;

internal sealed record Who(Guid Id, string Token, string FormToken);

internal sealed partial class PagesKit : IAsyncDisposable
{
    private static readonly string Key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
    private const string Ip = "192.0.2.7";
    public const string Origin = "http://localhost";

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    /// <summary>The data folder of this host (the statistics file): its own, so two hosts of two test classes never create the same DuckDB file at once.</summary>
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "caddy-pageskit-" + Guid.NewGuid().ToString("N"));
    public NpgsqlDataSource Data { get; private set; } = null!;
    public WebApplication App { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;
    public FakeDns Dns { get; } = new();
    public FakeFinder Finder { get; } = new();
    public ProxyStore Store => App.Services.GetRequiredService<ProxyStore>();

    public static async Task<PagesKit> StartAsync(bool background = false)
    {
        var admin = AppKit.Database();
        var kit = new PagesKit();
        await using (var source = NpgsqlDataSource.Create(admin)) await using (var cmd = source.CreateCommand($"create schema {kit._schema}")) await cmd.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(admin) { SearchPath = kit._schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        kit.Data = NpgsqlDataSource.Create(connection);
        kit.App = CaddyHost.Build([], b =>
        {
            b.Configuration["BASE_DB"] = connection;
            b.Configuration["BASE_SECRET_KEY"] = Key;
            b.Configuration["BASE_DATA"] = kit.DataDir;
            b.Configuration["BASE_SETUP_CODE"] = "TEST-CODE-0000";
            b.WebHost.UseTestServer();
            b.Services.AddTransient<IStartupFilter, ClientFilter>();
            b.Services.AddSingleton<IDnsClient>(kit.Dns);          // the app keeps these two (TryAdd): no provider and no address service is ever called
            b.Services.AddSingleton<IAddressFinder>(kit.Finder);
            b.Host.UseServiceProviderFactory(new AppKit.WithoutBackgroundWork(background ? [typeof(Caddy.Dns.DnsListBackground)] : AppKit.BackgroundWork));   // the DNS lists are filled only where a test asks
        });
        await CaddyHost.StartAsync(kit.App);
        kit.Client = kit.App.GetTestClient();
        return kit;
    }

    private sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse(Ip); return n(ctx); });
            next(app);
        };
    }

    /// <summary>A person with a made-up password hash that no password matches and a real session. A role the app does not know has no permission at all (the "other role" of the tests).</summary>
    public async Task<Who> AddPersonAsync(string name, string role)
    {
        var user = await App.Services.GetRequiredService<UserStore>().CreateAsync(name, "!no-password-matches-this", "made-up-secret", confirmed: true, [], [role], replacePending: false);
        var token = await App.Services.GetRequiredService<SessionStore>().CreateAsync(user.Id, Ip, "test agent");
        await Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"en\"'::jsonb)", default, user.Id);   // the pages of the tests speak English
        var form = await Data.ScalarAsync<string>("select form_token from sessions where user_id = $1", default, user.Id);
        return new Who(user.Id, token, form!);
    }

    /// <summary>A provider with keys, a domain that uses it (DNS proof) and the fake zone behind it: the start of every DNS test.</summary>
    public async Task<(Guid Provider, Guid Domain)> AddDomainAsync(string name = "example.com", string plan = "single")
    {
        var providerId = (await Store.CreateProviderAsync("Main " + Guid.NewGuid().ToString("N")[..6], "12345", "", "key", "pass")).Value.Id;
        var domain = (await Store.CreateDomainAsync(new DomainData(Guid.Empty, name, plan, true, "dns", providerId, true))).Value;
        return (providerId, domain.Id);
    }

    public HttpRequestMessage Get(string url, Who who)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(CaddyHost.AppIdValue), https: false) + "=" + who.Token);
        return request;
    }

    public Task<HttpResponseMessage> GetAsync(string url, Who who) => Client.SendAsync(Get(url, who));

    public async Task<string> PageAsync(string url, Who who) => await (await GetAsync(url, who)).Content.ReadAsStringAsync();

    /// <summary>A form post as the page's own form sends it: the person's cookie, the app's origin and the token of their session. Pass a null token or origin to leave it out.</summary>
    public HttpRequestMessage Post(string url, Who who, IEnumerable<KeyValuePair<string, string>> fields, string? token = "default", string? origin = Origin)
    {
        var pairs = fields.ToList();
        var form = token == "default" ? who.FormToken : token;
        if (form is not null) pairs.Add(new("_token", form));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(pairs) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(CaddyHost.AppIdValue), https: false) + "=" + who.Token);
        if (origin is not null) request.Headers.Add("Origin", origin);
        return request;
    }

    public Task<HttpResponseMessage> SendAsync(string url, Who who, params (string Name, string Value)[] fields) =>
        Client.SendAsync(Post(url, who, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))));

    public static async Task<string> Text(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    public Task<T> ScalarAsync<T>(string sql, params object?[] args) => Data.ScalarAsync<T>(sql, default, args)!;
    public Task<int> ExecAsync(string sql, params object?[] args) => Data.ExecAsync(sql, default, args);

    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    public static partial Regex TokenField();

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (App is not null) await App.DisposeAsync();
        await Data.DisposeAsync();
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
        await using var admin = NpgsqlDataSource.Create(AppKit.Database());
        await using var cmd = admin.CreateCommand($"drop schema {_schema} cascade");
        await cmd.ExecuteNonQueryAsync();
    }
}
