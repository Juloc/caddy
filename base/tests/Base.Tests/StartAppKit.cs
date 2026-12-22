using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.TestHost;
using StartApp;

namespace Base.Tests;

/// <summary>A person made for a test, with the cookie value and the form token of their session.</summary>
internal sealed record TestPerson(Guid Id, string Token, string FormToken);

/// <summary>
/// The skeleton of 1.0 as a real server in memory on a test database: its migrations (the accounts', the web module's, its own) and the real people and
/// sessions of the accounts (<see cref="TestAccounts"/>). A person has a made-up password hash that no password matches, so nobody can sign in with it.
/// </summary>
internal sealed partial class StartAppKit(TestDb db) : IAsyncDisposable
{
    public TestDb Db => db;

    public const string Cookie = "startapp_sid";
    public const string SecureCookie = "__Host-startapp_sid";
    public const string StepCookie = "startapp_step";
    public const string SecureStepCookie = "__Secure-startapp_step";
    public const string DeviceCookie = "startapp_device";
    public const string SecureDeviceCookie = "__Secure-startapp_device";

    public WebApplication App { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;
    public TestAccounts Accounts { get; } = new(db);
    public string Origin { get; private set; } = "http://localhost";

    /// <summary>Makes this server answer as another address (two apps in one test: each has its own origin, with a port, so the cookie and the origin check follow it). Plain http only for this machine.</summary>
    public void UseOrigin(string origin)
    {
        Origin = origin;
        Client.Dispose();                                   // a client cannot change its address once it sent a request
        Client = App.GetTestClient();
        Client.BaseAddress = new Uri(origin);
    }

    /// <summary>Collects what the app writes to its log (the door tests look at what it holds).</summary>
    public TestLogs Logs { get; } = new();

    public static async Task<StartAppKit> StartAsync(TestDb db, bool https = false, Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null, Action<WebApplicationBuilder>? configure = null, string? webRoot = null, Action<WebApplication>? map = null, DateTimeOffset? now = null)
    {
        var kit = new StartAppKit(db);
        // a test that plays at a set moment sets the clock before the app starts: the workers that run once at the start read the clock then (the summary of the quiet hours
        // read the real now, after 07:00, and later claimed a notice a test had just held until 07:00 of its night)
        if (now is { } at) kit.Accounts.Clock.Advance(at - kit.Accounts.Clock.GetUtcNow());
        kit.App = StartAppHost.Build(webRoot is null ? [] : ["--webroot", webRoot], b =>
        {
            b.Configuration["BASE_DB"] = db.ConnectionString;
            b.Configuration["BASE_SECRET_KEY"] = TestKeys.Key;
            b.Configuration["BASE_SETUP_CODE"] = TestKeys.SetupCode;
            b.WebHost.UseTestServer();
            b.Logging.AddProvider(kit.Logs);
            b.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
            // the app's clock is the one of the accounts of the test: a test moves it to the next time step for the next code
            b.Services.AddSingleton<TimeProvider>(kit.Accounts.Clock);
            // the test server knows no client address: every request comes from the same made-up one, as it would from one browser
            b.Services.AddTransient<IStartupFilter, ClientFilter>();
            configure?.Invoke(b);
        }, o => (options ?? (x => x))(o with { SecondFactor = Base.Accounts.SecondFactorMode.Required, Setup = null }));      // the sample declares a guided setup (decision 792) that would lead every administrator's first visit of "/" away; the tests of it set their own steps          // the tests' default is the rule of before 2.0.1; a test of the optional second factor sets it back
        map?.Invoke(kit.App);                                  // the app's own routes of a test, mapped after the base's
        await StartAppHost.StartAsync(kit.App);
        kit.Client = kit.App.GetTestClient();
        if (https)
        {
            kit.Origin = "https://localhost";
            kit.Client.BaseAddress = new Uri(kit.Origin);
        }
        return kit;
    }

    private sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse(TestAccounts.Ip); return n(ctx); });
            next(app);
        };
    }

    public async Task<TestPerson> AddPersonAsync(string name, string role, string? language = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await Accounts.Users.CreateAsync(name, "!no-password-matches-this", "made-up-secret", confirmed: true, [], [role], replacePending: false, ct);
        var token = await Accounts.Sessions.CreateAsync(user.Id, TestAccounts.Ip, "test agent", ct);
        if (language is not null) await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', $2::jsonb)", user.Id, "\"" + language + "\"");
        return new TestPerson(user.Id, token, await db.ScalarAsync<string>("select form_token from sessions where user_id = $1", user.Id));
    }

    public async Task SeedItemsAsync(Guid user, int count) =>
        await db.ExecAsync(
            "insert into sk_items (id, user_id, title, note, done, created_at) select gen_random_uuid(), $1, 'Item <' || g || '> & more', 'Note <' || g || '>', g % 3 = 0, now() - g * interval '1 minute' from generate_series(1, $2) g",
            user, count);

    public HttpRequestMessage Get(string url, string? token = null, string? cookieName = null, string? extraCookie = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        var cookie = string.Join("; ", new[] { token is null ? null : (cookieName ?? Cookie) + "=" + token, extraCookie }.Where(c => c is not null));
        if (cookie.Length > 0) req.Headers.Add("Cookie", cookie);
        return req;
    }

    /// <summary>A form post as the page's own form sends it. Pass null to leave out the Origin or the token; <paramref name="extra"/> adds headers.</summary>
    public HttpRequestMessage Post(string url, TestPerson? who, string? formToken, IEnumerable<KeyValuePair<string, string>> fields, string? origin = "default",
        string? cookieName = null, params (string Name, string Value)[] extra)
    {
        var pairs = fields.ToList();
        if (formToken is not null) pairs.Add(new("_token", formToken));
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(pairs) };
        if (who is not null) req.Headers.Add("Cookie", (cookieName ?? Cookie) + "=" + who.Token);
        if (origin is not null) req.Headers.Add("Origin", origin == "default" ? Origin : origin);
        foreach (var (name, value) in extra) req.Headers.Add(name, value);
        return req;
    }

    public static KeyValuePair<string, string>[] Item(string title, string note = "") => [new("title", title), new("note", note)];

    /// <summary>The value of the cookie a response sets (null when it does not set it) and its whole header text.</summary>
    public static (string? Value, string? Header) SetCookie(HttpResponseMessage r, string name)
    {
        if (!r.Headers.TryGetValues("Set-Cookie", out var all)) return (null, null);
        var header = all.FirstOrDefault(h => h.StartsWith(name + "=", StringComparison.Ordinal));
        return header is null ? (null, null) : (header.Split(';')[0][(name.Length + 1)..], header);
    }

    public static string Counts(HttpResponseMessage r) => r.Headers.GetValues("X-Base-Counts").Single();

    [GeneratedRegex(@"calls=(\d+), trips=(\d+), statements=(\d+), bytes=(\d+), wtrips=(\d+), wstatements=(\d+)")]
    private static partial Regex CountsPattern();

    /// <summary>calls, read trips, read statements, write trips, write statements of a response.</summary>
    public static string Numbers(HttpResponseMessage r)
    {
        var m = CountsPattern().Match(Counts(r));
        Assert.True(m.Success, "X-Base-Counts is malformed: " + Counts(r));
        return $"calls={m.Groups[1]}, trips={m.Groups[2]}, statements={m.Groups[3]}, wtrips={m.Groups[5]}, wstatements={m.Groups[6]}";
    }

    [GeneratedRegex(@"fconns=(\d+)")]
    private static partial Regex ForeignPattern();

    /// <summary>
    /// The rule of the budget test about the database work an Execute service does (PERF-02): a page that reaches the database through connections the framework did not open
    /// (<c>fconns</c> in <c>X-Base-Counts</c>) must declare a <c>[Budget]</c> with its reason (<c>declared=1</c> in <c>X-Base-Budget</c>). Returns what is wrong, or null.
    /// </summary>
    public static string? ForeignWork(HttpResponseMessage r)
    {
        var m = ForeignPattern().Match(Counts(r));
        Assert.True(m.Success, "X-Base-Counts has no fconns: " + Counts(r));
        var foreign = int.Parse(m.Groups[1].Value);
        var declared = r.Headers.GetValues("X-Base-Budget").Single().Contains("declared=1", StringComparison.Ordinal);
        return foreign > 0 && !declared ? $"{foreign} connection(s) of its own (an Execute service reaches the database) and no [Budget] that says why" : null;
    }

    public static async Task<string> Html(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.DisposeAsync();
    }
}
