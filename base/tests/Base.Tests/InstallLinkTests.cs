using System.Net;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The pure checks of install.json (decision 370): no file, no database, no network.</summary>
public class InstallRulesTests
{
    private const string Code = "jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";
    private const string Scheme = "https://";
    private const string At = "@";            // written apart so that no address-like text stands in the file (SEC-06)

    private static string File(string hub = "https://hub.example", string origin = "https://app.example", string code = Code) =>
        $$"""{"hub":"{{hub}}","origin":"{{origin}}","code":"{{code}}"}""";

    [Fact]
    public void The_file_is_exactly_hub_origin_and_code_with_two_lowercase_https_origins_that_differ_and_a_code_of_the_shape_the_hub_makes()
    {
        var ok = InstallRules.Read(File());
        Assert.Equal(new InstallFile("https://hub.example", "https://app.example", Code), ok.File);
        Assert.True(InstallRules.Read(File("https://hub.example:8443", "https://app.example:9443")).File is not null);       // a port that is not the default one is part of an origin

        string?[] bad =
        [
            File("http://hub.example"), File(origin: "http://app.example"),                                    // not https
            File("https://hub.example/"), File("https://hub.example/path"), File("https://hub.example?x=1"), File("https://hub.example#f"),     // a path, a query, a fragment
            File("HTTPS://hub.example"), File("https://Hub.example"), File(origin: "https://APP.example"),     // not lowercase
            File("https://hub.example", "https://hub.example"),                                                // the hub is the app
            File(Scheme + "user" + At + "hub.example"), File("https://hub.example:443"), File("https://hub.example" + ".."[..1]), File(Scheme + "ex\u00e4mple.example"), File(""),
            File(code: "jos_inst_"), File(code: "jos_inst_short"), File(code: "xxx_inst_" + new string('a', 43)), File(code: "jos_inst_" + new string('a', 300)), File(code: "jos_inst_ab cd" + new string('a', 40)), File(code: "jos_conn_" + new string('a', 43)),
            "", "not json", "[]", "null", "\"jos_inst_\"", "{}",
            $$"""{"hub":"https://hub.example","origin":"https://app.example"}""",                                                          // one missing
            $$"""{"hub":"https://hub.example","origin":"https://app.example","code":"{{Code}}","extra":"x"}""",                              // one more
            $$"""{"hub":"https://hub.example","origin":"https://app.example","code":"{{Code}}","code":"{{Code}}"}""",                        // one twice
            $$"""{"hub":"https://hub.example","origin":"https://app.example","code":1}""",
            $$"""{"hub":["https://hub.example"],"origin":"https://app.example","code":"{{Code}}"}""",
        ];
        foreach (var text in bad)
        {
            var read = InstallRules.Read(text!);
            Assert.Null(read.File);
            Assert.NotNull(read.Why);
            Assert.DoesNotContain(Code, read.Why);                // the reason is a fixed word, never a value of the file
        }
    }

    [Fact]
    public void The_optional_inner_address_of_the_hub_is_exactly_the_form_a_connection_stores_and_never_the_public_one()
    {
        string Inner(string inner) => $$"""{"hub":"https://hub.example","origin":"https://app.example","code":"{{Code}}","hubInner":"{{inner}}"}""";
        foreach (var good in new[] { "http://127.0.0.1:8080", "http://" + "10.0.0." + "1:8080", "http://" + "hub", "http://" + "hub-inner:8080", "http://" + "192.168." + "0.0", "http://" + "172.16." + "0.0:9", "http://localhost:8099", "https://hub-inner.example:8443" })
            Assert.Equal(good, InstallRules.Read(Inner(good)).File!.HubInner);
        Assert.Null(InstallRules.Read(File()).File!.HubInner);
        foreach (var bad in new[]
        {
            "http://hub.example", "http://" + "198.51.100." + "5", "http://127.0.0.1:8080/", "http://127.0.0.1:8080/api", "http://127.0.0.1:8080?x=1", "http://127.0.0.1#f", "http://" + "HUB-inner", "ftp://127.0.0.1", "127.0.0.1", "", "http://" + "user" + At + "127.0.0.1",
            "https://hub.example", "https://app.example",              // the public address of the hub, and the app's own
            "http://" + "169.254." + "169.254", "http://" + "hub inner", "http://" + "hub-inn\u00ebr", "http://" + new string('a', 200),
        })
        {
            var read = InstallRules.Read(Inner(bad));
            Assert.Null(read.File);
            Assert.Equal("hubInner is not an inner address of the hub", read.Why);
        }
        Assert.Null(InstallRules.Read($$"""{"hub":"https://hub.example","origin":"https://app.example","code":"{{Code}}","hubInner":1}""").File);
        Assert.Null(InstallRules.Read($$"""{"hub":"https://hub.example","origin":"https://app.example","code":"{{Code}}","hubInner":"http://127.0.0.1","hubInner":"http://127.0.0.1"}""").File);
        Assert.Null(InstallRules.Read($$"""{"hub":"https://hub.example","hubInner":"http://127.0.0.1","code":"{{Code}}"}""").File);              // the origin is still needed
    }
}

/// <summary>
/// The install link at the first start (decision 370, the hub's contract 5.2) against the small hub of the tests (<see cref="TestHub"/>, grant <c>install</c>): the file is read once and deleted at once, whatever follows; it is used only for a fresh app and
/// only when exactly right; the answer is used only when it is the hub that was named; what it made is stored sealed in one transaction; the code is never in a log, the history or a table; and the first person who signs in as <c>admin</c> becomes the
/// administrator. Throwaway values only.
/// </summary>
public class InstallLinkTests
{
    private const string AppOrigin = "https://app.example", HubOrigin = "https://hub.example";

    /// <summary>The way to the hub: the real client with the hub's public name sent to the small hub of the tests in memory-near (loopback) form, recording what is sent.</summary>
    private sealed class Route(TestHub hub) : DelegatingHandler(new HttpClientHandler { UseProxy = false })
    {
        public bool Unreachable;

        /// <summary>The origin the call must go to: the hub's public one, or the inner address of the installer (decision 406).</summary>
        public string Expect = HubOrigin;

        /// <summary>Runs once, before the next call goes out: what a person or another process does while the exchange is on its way.</summary>
        public Func<Task>? Before;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Before is { } before) { Before = null; await before(); }
            if (Unreachable) throw new HttpRequestException("no route to the hub");
            Assert.Equal(Expect, request.RequestUri!.GetLeftPart(UriPartial.Authority));                  // the call goes to the hub that install.json named
            request.RequestUri = new Uri(hub.Url + request.RequestUri.PathAndQuery);
            return await base.SendAsync(request, ct);
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required TestHub Hub;
        public required Route Route;
        public required StartAppKit Kit;
        public required string Dir;

        public string FilePath => Path.Combine(Dir, "install.json");

        public static string FileText(TestHub hub, string? hubOrigin = null, string? origin = null, string? code = null, string? inner = null) =>
            $$"""{"hub":"{{hubOrigin ?? HubOrigin}}","origin":"{{origin ?? AppOrigin}}","code":"{{code ?? hub.InstallCode}}"{{(inner is null ? "" : $$""","hubInner":"{{inner}}" """)}}}""";

        /// <summary>An app that is up (no file at its start). <paramref name="before"/> may put what the app already has into its database first.</summary>
        public static async Task<World> CreateAsync(Func<TestDb, Task>? before = null)
        {
            var db = await TestDb.CreateAsync(migrate: before is not null);
            if (before is not null) await before(db);
            var hub = await TestHub.StartAsync();
            var route = new Route(hub);
            var dir = Path.Combine(AppContext.BaseDirectory, "install-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var kit = await StartAppKit.StartAsync(db, configure: b =>
            {
                b.Configuration["BASE_DATA"] = dir;
                b.Services.AddSingleton(new ConnectClient(route));
            });
            return new World { Db = db, Hub = hub, Route = route, Kit = kit, Dir = dir };
        }

        public T Get<T>() where T : notnull => Kit.App.Services.GetRequiredService<T>();

        /// <summary>What the installer does: writes the file; then the start runs the link.</summary>
        public async Task RunAsync(string text)
        {
            await File.WriteAllTextAsync(FilePath, text, TestContext.Current.CancellationToken);
            await Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        }

        public Task<long> CountAsync(string sql) => Db.ScalarAsync<long>(sql);
        public Task<long> ConnectionsAsync() => CountAsync("select count(*) from app_connections");
        public Task<long> HubSettingsAsync() => CountAsync("select count(*) from instance_settings where key like 'hub.%' or key like 'ai.%'");
        public Task<long> PeopleAsync() => CountAsync("select count(*) from users");

        /// <summary>Nothing of a link is there: no person, no connection, no hub or AI setting.</summary>
        public async Task AssertFreshAsync()
        {
            Assert.Equal(0, await PeopleAsync());
            Assert.Equal(0, await ConnectionsAsync());
            Assert.Equal(0, await HubSettingsAsync());
        }

        /// <summary>What the app wrote to its log, its history, its tables: the code (and the keys) stand in none of them.</summary>
        public async Task AssertNoSecretAnywhereAsync(params string[] secrets)
        {
            var everything = Kit.Logs.All + "\n" + string.Join('\n', await Db.Data.QueryAsync("select event || ' ' || user_name || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken))
                + "\n" + string.Join('\n', await Db.Data.QueryAsync("select key || ' ' || value::text from instance_settings", r => r.GetString(0), TestContext.Current.CancellationToken))
                + "\n" + string.Join('\n', await Db.Data.QueryAsync("select coalesce(key_hash, '') || ' ' || coalesce(key_sealed, '') || ' ' || coalesce(name, '') from app_connections", r => r.GetString(0), TestContext.Current.CancellationToken));
            foreach (var secret in new[] { Hub.InstallCode }.Concat(secrets)) Assert.DoesNotContain(secret, everything);
        }

        public async ValueTask DisposeAsync()
        {
            await Kit.DisposeAsync();
            await Hub.DisposeAsync();
            await Db.DisposeAsync();
            try { Directory.Delete(Dir, true); } catch (IOException) { /* a leftover of a test folder in the build output */ }
        }
    }

    // ---- the way it works ----

    [Fact]
    public async Task With_an_inner_address_the_exchange_and_the_later_calls_go_there_and_everything_people_see_stays_the_public_hub()
    {
        await using var w = await World.CreateAsync();
        w.Route.Expect = "http://127.0.0.1:8080";                          // the public address is never called: the handler fails on any other
        await w.RunAsync(World.FileText(w.Hub, inner: "http://127.0.0.1:8080"));
        var (body, authorization) = Assert.Single(w.Hub.InstallRequests);
        Assert.Equal($$"""{"grant":"install","code":"{{w.Hub.InstallCode}}","origin":"{{AppOrigin}}"}""", body);          // the same body: the inner address is not in it
        Assert.Null(authorization);
        var row = await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal((HubOrigin, HubOrigin, HubOrigin), (row.Origin, row.BaseUrl, row.SigninIssuer));                   // the public hub: what is compared, shown and gone to
        var hubKey = await w.Get<HubKeyStore>().GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal((HubOrigin, "http://127.0.0.1:8080", "http://127.0.0.1:8080"), (hubKey.Url, hubKey.InnerUrl, hubKey.CallUrl));       // this server calls the hub by the inner address
        Assert.Equal(TestHub.InstallKey, hubKey.Key);
        var sign = await w.Get<HubSettingsStore>().GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HubOrigin, sign.Url);                                                                           // the sign-in goes to the public address
        Assert.Equal(HubOrigin, w.Get<HubSettingsStore>().ActiveOrigin);
        Assert.False(File.Exists(w.FilePath));
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret);
    }

    [Fact]
    public async Task An_inner_address_that_does_not_answer_leaves_a_fresh_app_and_the_public_address_is_not_tried_instead()
    {
        await using var w = await World.CreateAsync();
        w.Route.Unreachable = true;
        await w.RunAsync(World.FileText(w.Hub, inner: "http://127.0.0.1:8080"));
        Assert.Empty(w.Hub.InstallRequests);
        await w.AssertFreshAsync();
    }

    [Fact]
    public async Task A_file_with_an_inner_address_that_is_not_one_is_refused_before_anything_is_sent()
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub, inner: "http://hub.example"));          // a public name over plain http
        Assert.Empty(w.Hub.InstallRequests);
        await w.AssertFreshAsync();
        Assert.False(File.Exists(w.FilePath));
    }

    [Fact]
    public async Task A_fresh_app_links_itself_at_start_from_the_file_stores_the_key_and_the_client_sealed_and_deletes_the_file()
    {
        await using var w = await World.CreateAsync();
        await File.WriteAllTextAsync(w.FilePath, World.FileText(w.Hub), TestContext.Current.CancellationToken);
        await w.Kit.DisposeAsync();
        // the real way: the file is there when the app starts (StartBaseAsync runs the link after the migration)
        var kit = await StartAppKit.StartAsync(w.Db, configure: b => { b.Configuration["BASE_DATA"] = w.Dir; b.Services.AddSingleton(new ConnectClient(w.Route)); });
        w.Kit = kit;

        Assert.False(File.Exists(w.FilePath));
        // exactly what the contract says is sent: the grant, the code, the origin; no marker, no Bearer, no verifier
        var (body, authorization) = Assert.Single(w.Hub.InstallRequests);
        Assert.Equal($$"""{"grant":"install","code":"{{w.Hub.InstallCode}}","origin":"{{AppOrigin}}"}""", body);
        Assert.Null(authorization);

        // the connection: one row of the hub, with the key's hash only, the rights and the client of the sign-in
        var row = await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(HubOrigin, row.Origin);
        Assert.Equal(HubOrigin, row.BaseUrl);
        Assert.Equal(["signin", "ai", "tools"], row.Scopes);
        Assert.Equal(HubOrigin, row.SigninIssuer);
        Assert.Equal("installed-app", row.SigninClientId);
        Assert.Equal("https://ai.example", row.AiBase);
        Assert.Equal(ConnectRules.Hash(TestHub.InstallKey), row.KeyHash);
        Assert.Equal(ConnectRules.Hash(TestHub.InstallAiKey), row.AiKeyHash);
        Assert.Null(await w.Db.ScalarAsync<Guid?>("select linked_by from app_connections"));                 // nobody linked it: the installer did

        // the hub's key, the sign-in client and the AI's key are where a connect puts them, and can be used
        var keys = w.Get<HubKeyStore>();
        var hubKey = await keys.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal((HubOrigin, TestHub.InstallKey), (hubKey.Url, hubKey.Key));
        var ai = await keys.GetAiAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("https://ai.example", TestHub.InstallAiKey), (ai.Url, ai.Key));
        var sign = await w.Get<HubSettingsStore>().GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal((HubOrigin, "installed-app", TestHub.InstallSecret, true), (sign.Url, sign.ClientId, sign.Secret, sign.Enabled));
        Assert.Equal(HubOrigin, w.Get<HubSettingsStore>().ActiveOrigin);                                       // the sign-in button is on at once

        // ... but in the table they are sealed: no key and no secret in plain text, and the code nowhere (log, history, tables)
        var stored = string.Join('\n', await w.Db.Data.QueryAsync("select key || ' ' || value::text from instance_settings where key like 'hub.%' or key like 'ai.%'", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Contains("hub.app_key", stored);
        Assert.Contains("hub.secret", stored);
        foreach (var plain in new[] { TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret }) Assert.DoesNotContain(plain, stored);
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret);

        // one line in the history, with the hub and the rights, and one in the log
        var history = await w.Db.Data.QueryAsync("select user_name || ' | ' || event || ' | ' || coalesce(detail, '') from account_audit where event = 'connect.install'", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(["install | connect.install | https://hub.example scopes=signin,ai,tools signin ai=ai.example"], history);
        Assert.Contains("Linked to https://hub.example by the install link", w.Kit.Logs.All);
        Assert.Equal(0, await w.PeopleAsync());                                                                  // no person yet; the hub's administrator is the way in, the setup is closed (decision 463)
        Assert.False(await w.Get<AccountService>().SetupNeededAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_origin_of_the_file_is_the_default_address_of_the_app_for_passkeys_and_a_link_that_is_refused_sets_none()
    {
        await using var w = await World.CreateAsync();
        await File.WriteAllTextAsync(w.FilePath, World.FileText(w.Hub), TestContext.Current.CancellationToken);
        await w.Kit.DisposeAsync();
        w.Kit = await StartAppKit.StartAsync(w.Db, configure: b => { b.Configuration["BASE_DATA"] = w.Dir; b.Services.AddSingleton(new ConnectClient(w.Route)); });

        // stored in the same transaction as the link: the origin of the installer is the value of the setting, which the owner can change later (AUTH-17)
        Assert.Equal("\"" + AppOrigin + "\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));
        using var begin = new HttpRequestMessage(HttpMethod.Post, "/api/passkey/login/begin") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        begin.Headers.Add("Origin", w.Kit.Origin); begin.Headers.Add("X-Base", "1");
        var options = await w.Kit.Client.SendAsync(begin, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);                                                 // passkeys work at once, for the name of the file's origin
        Assert.Contains("\"rpId\":\"app.example\"", await options.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // a file that is refused (a hub that does not know the code) leaves no address either
        await using var v = await World.CreateAsync();
        await File.WriteAllTextAsync(v.FilePath, World.FileText(v.Hub, code: "jos_inst_" + new string('z', 43)), TestContext.Current.CancellationToken);
        await v.Kit.DisposeAsync();
        v.Kit = await StartAppKit.StartAsync(v.Db, configure: b => { b.Configuration["BASE_DATA"] = v.Dir; b.Services.AddSingleton(new ConnectClient(v.Route)); });
        Assert.Equal(0L, await v.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'site.address'"));
        await v.AssertFreshAsync();
    }

    [Fact]
    public async Task The_first_person_who_signs_in_through_the_installed_hub_as_admin_becomes_its_administrator()
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());

        var hubAccounts = w.Get<HubAccounts>();
        // the role comes from the hub: 'admin' is the owner at the hub
        var first = await hubAccounts.SignInAsync(new HubIdentity("sub-owner", "sid-1", "owner", "admin"), TestAccounts.Ip, "test agent", TestContext.Current.CancellationToken);
        Assert.True(first.Ok);
        Assert.Equal(["admin"], first.Value.Roles);
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub = 'sub-owner' and state = 'active' and 'admin' = any(roles)"));
        Assert.Equal(1, await w.Get<UserStore>().CountActiveAdminsAsync(TestContext.Current.CancellationToken));
        Assert.False(await w.Get<AccountService>().SetupNeededAsync(TestContext.Current.CancellationToken));      // the setup is closed now (AUTH-09)
    }

    // ---- a linked app without accounts needs no setup (AUTH-09, decision 463) ----

    private static HttpRequestMessage Page(StartAppKit kit, HttpMethod method, string url, params (string, string)[] fields)
    {
        var req = new HttpRequestMessage(method, url);
        if (method == HttpMethod.Post) { req.Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))); req.Headers.Add("Origin", kit.Origin); }
        req.Headers.Add("Accept-Language", "en");
        return req;
    }

    [Fact]
    public async Task A_linked_app_without_accounts_has_no_setup_not_by_page_and_not_by_a_direct_post_with_the_right_code()
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());

        var page = await w.Kit.Client.SendAsync(Page(w.Kit, HttpMethod.Get, "/setup"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, page.StatusCode);
        Assert.Equal("/sign-in", page.Headers.Location!.OriginalString);                                         // the page is not offered

        var post = await w.Kit.Client.SendAsync(Page(w.Kit, HttpMethod.Post, "/setup", ("step", "account"), ("code", TestKeys.SetupCode), ("user", "intruder"), ("password", TestAccounts.Password)), TestContext.Current.CancellationToken);
        var html = await post.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("aria-label=\"Step 2 of 2\"", html);
        Assert.DoesNotContain("name=\"password\"", html);
        Assert.Equal(0, await w.PeopleAsync());                                                                  // the right code made nobody

        // the same through the service of the logic, the way the 0.x door calls it
        var begun = await w.Get<AccountService>().BeginSetupAsync(TestKeys.SetupCode, "intruder", TestAccounts.Password, TestAccounts.Ip, TestContext.Current.CancellationToken);
        Assert.False(begun.Ok);
        Assert.Equal(0, await w.PeopleAsync());
    }

    [Fact]
    public async Task The_sign_in_of_a_linked_app_without_accounts_is_the_hub_button_alone_and_starts_by_script_unless_a_flow_failed()
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub));

        var fresh = await w.Kit.Client.SendAsync(Page(w.Kit, HttpMethod.Get, "/sign-in?next=%2Fabout"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        var html = await fresh.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("action=\"" + HubPaths.Begin + "\"", html);
        Assert.DoesNotContain("type=\"password\"", html);
        Assert.Contains("<b-autostart>", html);
        Assert.Contains("c/AutoStart.js", html);
        Assert.Contains("name=\"next\" value=\"/about\"", html);                                                 // next travels on
        // an installed app opens the flow in a window of its own (decision 749): the form stands inside <b-hubwindow>, whose script takes over only in an installed app
        Assert.Matches("""<b-autostart><b-hubwindow><form [^>]*action="/api/auth/hub/begin""", html);
        Assert.Contains("c/HubWindow.js", html);

        var failed = await w.Kit.Client.SendAsync(Page(w.Kit, HttpMethod.Get, "/sign-in?hub_error=hub.failed"), TestContext.Current.CancellationToken);
        var again = await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("<b-autostart>", again);                                                           // no loop: the person presses
        Assert.DoesNotContain("AutoStart.js", again);
        Assert.DoesNotContain("type=\"password\"", again);
    }

    // ---- the file is deleted whatever follows ----

    public static TheoryData<string> Refused => new()
    {
        "not json", "[]", """{"hub":"https://hub.example"}""",
        """{"hub":"https://hub.example","origin":"https://app.example","code":"jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG","more":"x"}""",
        """{"hub":"http://hub.example","origin":"https://app.example","code":"jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG"}""",
        """{"hub":"https://hub.example/path","origin":"https://app.example","code":"jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG"}""",
        """{"hub":"https://HUB.example","origin":"https://app.example","code":"jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG"}""",
        """{"hub":"https://hub.example","origin":"https://hub.example","code":"jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG"}""",
        """{"hub":"https://hub.example","origin":"https://app.example","code":"jos_conn_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG"}""",
        """{"hub":"https://hub.example","origin":"https://app.example","code":"jos_inst_x"}""",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_file_that_is_not_exactly_right_is_deleted_calls_nobody_and_leaves_the_app_fresh(string text)
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(text);
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);                      // nothing was sent anywhere: bad origins, a bad code and a bad shape stop before the call
        await w.AssertFreshAsync();
        Assert.Contains("install.json is refused", w.Kit.Logs.All);
        await w.AssertNoSecretAnywhereAsync();
        Assert.True(await w.Get<AccountService>().SetupNeededAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_file_that_is_too_big_is_deleted_without_being_read()
    {
        await using var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub) + new string(' ', 5000));
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);
        await w.AssertFreshAsync();
    }

    [Fact]
    public async Task A_hub_that_refuses_the_code_or_cannot_be_reached_leaves_a_fresh_app_a_warning_without_the_code_and_the_file_deleted()
    {
        await using var w = await World.CreateAsync();
        // the code of the file is not the one the hub made (or it was used already)
        await w.RunAsync(World.FileText(w.Hub, code: "jos_inst_Zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz"));
        Assert.False(File.Exists(w.FilePath));
        Assert.Single(w.Hub.InstallRequests);
        await w.AssertFreshAsync();
        Assert.Contains("was not accepted by https://hub.example (invalid_grant)", w.Kit.Logs.All);
        Assert.DoesNotContain("may hold a link", w.Kit.Logs.All);                  // a clear refusal made no link at the hub
        await w.AssertNoSecretAnywhereAsync("jos_inst_Zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz");

        // the hub is not there at all
        w.Route.Unreachable = true;
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        await w.AssertFreshAsync();
        Assert.Contains("(unreachable)", w.Kit.Logs.All);
        Assert.Contains("The hub https://hub.example may hold a link for https://app.example: unlink it there, or reinstall with replace.", w.Kit.Logs.All);      // no answer in time: the hub may have made one
        await w.AssertNoSecretAnywhereAsync();
    }

    [Fact]
    public async Task The_exchange_is_bound_by_a_time_limit_so_the_start_never_hangs()
    {
        // a hub that never answers: the call ends by its own limit with the word "unreachable"
        using var client = new ConnectClient(new Hang());
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = await client.InstallAsync(HubOrigin, "jos_inst_Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG", AppOrigin, TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.Equal("connect.unreachable", result.Error!.Code);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(15), InstallRules.Limit);
    }

    private sealed class Hang : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(); }
    }

    // ---- only a fresh app ----

    [Fact]
    public async Task An_app_with_an_account_that_cannot_sign_in_yet_is_linked_for_the_first_time_and_the_person_stays()
    {
        await using var w = await World.CreateAsync(db => Task.CompletedTask);       // migrated, then a person
        await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values (gen_random_uuid(), 'owner', 'x', 'x', false, array['admin'])");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        Assert.Single(w.Hub.InstallRequests);
        Assert.Equal(1, await w.ConnectionsAsync());                                  // linked (decision 779); even an account that cannot sign in yet is a person who stays
        Assert.Equal(1, await w.PeopleAsync());
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'connect.install'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from account_audit where event = 'install.firstlink'"));
    }

    [Fact]
    public async Task An_app_that_has_a_hub_setting_or_a_connection_ignores_the_file_deletes_it_and_does_not_call_the_hub()
    {
        await using var w = await World.CreateAsync(db => Task.CompletedTask);
        // a hub address typed by hand
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('hub.url', '\"https://other.example\"')");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Equal(0, await w.ConnectionsAsync());
        await w.Db.ExecAsync("delete from instance_settings");

        // a connection row of another kind at the hub's own address
        await w.Db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values (gen_random_uuid(), 'https://hub.example', 'app', 'hub', 'https://hub.example', array['demo.read'], now())");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(0, await w.HubSettingsAsync());
        Assert.Equal(0, await w.PeopleAsync());
        await w.AssertNoSecretAnywhereAsync();
    }

    // ---- only the hub that was named ----

    public enum Wrong { BaseIsAnotherHub, IssuerIsAnotherHub, KeyKept, AiKeyKept, AiOnPlainHttp }

    [Theory]
    [InlineData(Wrong.BaseIsAnotherHub)]
    [InlineData(Wrong.IssuerIsAnotherHub)]
    [InlineData(Wrong.KeyKept)]
    [InlineData(Wrong.AiKeyKept)]
    [InlineData(Wrong.AiOnPlainHttp)]
    public async Task An_answer_that_is_not_the_hub_that_was_named_or_keeps_a_key_it_cannot_keep_stores_nothing(Wrong wrong)
    {
        await using var w = await World.CreateAsync();
        switch (wrong)
        {
            case Wrong.BaseIsAnotherHub: w.Hub.InstallBase = "https://elsewhere.example"; break;
            case Wrong.IssuerIsAnotherHub: w.Hub.InstallIssuer = "https://elsewhere.example"; break;
            case Wrong.KeyKept: w.Hub.InstallKeyKept = true; break;
            case Wrong.AiKeyKept: w.Hub.InstallAiKeyKept = true; break;
            case Wrong.AiOnPlainHttp: w.Hub.InstallAiBase = "http://ai.example"; break;
        }
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        Assert.Single(w.Hub.InstallRequests);                    // the hub was asked (its key exists there), but nothing of the answer is used
        await w.AssertFreshAsync();
        Assert.Contains("this app starts as a fresh installation", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app.example: unlink it there, or reinstall with replace", w.Kit.Logs.All);          // the hub made a key nobody here holds
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'connect.install'"));
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret);
        Assert.True(await w.Get<AccountService>().SetupNeededAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_link_without_the_sign_in_or_the_ai_stores_only_the_key_and_the_row()
    {
        await using var w = await World.CreateAsync();
        w.Hub.InstallWithAi = false;
        w.Hub.InstallScopes = ["tools"];                         // the sign-in client of the answer is not stored for a right that was not granted
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());
        // the key and the row of the hub, and the origin of the file as the default address of the app for passkeys (AUTH-17)
        Assert.Equal(["hub.api_url", "hub.app_key", "site.address"], await w.Db.Data.QueryAsync("select key from instance_settings order by key", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Null(w.Get<HubSettingsStore>().ActiveOrigin);
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallSecret);
    }

    [Fact]
    public async Task A_file_that_is_not_a_regular_file_is_deleted_without_being_opened()
    {
        if (!OperatingSystem.IsLinux()) return;                    // mkfifo is a Linux tool
        await using var w = await World.CreateAsync();
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mkfifo", w.FilePath) { UseShellExecute = false });
        if (made is null) return;
        await made.WaitForExitAsync(TestContext.Current.CancellationToken);
        if (made.ExitCode != 0) return;                           // no mkfifo here: the test is skipped, nothing else is lost
        Assert.True(File.Exists(w.FilePath));
        // opening a FIFO without a writer would block for ever: the start must not open it (the size 0 of a FIFO or a device is the sign)
        var run = w.Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)));
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);
        await w.AssertFreshAsync();
        Assert.Contains("install.json is refused: not a plain small file", w.Kit.Logs.All);
    }

    [Fact]
    public async Task A_link_of_the_ai_typed_by_hand_makes_the_app_not_fresh_and_is_never_overwritten()
    {
        await using var w = await World.CreateAsync(db => Task.CompletedTask);
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('ai.api_url', '\"https://ai-by-hand.example\"')");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal("\"https://ai-by-hand.example\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'ai.api_url'"));
        // the other ai.* settings are no connection: a counter or a switch does not make the app not fresh
        await w.Db.ExecAsync("delete from instance_settings");
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('ai.enabled', 'true')");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Single(w.Hub.InstallRequests);
    }

    [Fact]
    public async Task An_ai_object_of_a_right_that_was_not_granted_is_dropped_before_its_checks_and_cannot_break_the_link()
    {
        await using var w = await World.CreateAsync();
        w.Hub.InstallScopes = ["signin"];                          // no ai right ...
        w.Hub.InstallAiKeyKept = true;                             // ... and an AI object that could not be used (a key it cannot keep)
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());
        var row = await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["signin"], row!.Scopes);
        Assert.Null(row.AiBase);
        Assert.Equal(0, await w.CountAsync("select count(*) from instance_settings where key like 'ai.%'"));
        Assert.DoesNotContain("AI link not usable", w.Kit.Logs.All);
    }

    [Fact]
    public async Task A_setup_that_finishes_while_the_answer_is_stored_cannot_interleave_the_link_waits_for_it_and_then_stores_nothing()
    {
        await using var w = await World.CreateAsync(db => Task.CompletedTask);
        // a person who is being made at this moment: their transaction is open (not committed) while the exchange runs
        await using var conn = await w.Db.Data.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var other = await conn.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var cmd = new Npgsql.NpgsqlCommand("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values (gen_random_uuid(), 'owner', 'x', 'x', true, array['admin'])", conn, other))
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(w.FilePath, World.FileText(w.Hub), TestContext.Current.CancellationToken);
        var run = w.Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        while (w.Hub.InstallRequests.Count == 0) await Task.Delay(20, TestContext.Current.CancellationToken);       // the first check saw no committed person; the exchange is done
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);                           // the storing waits for the other transaction (the lock on the people), it does not write beside it
        await other.CommitAsync(TestContext.Current.CancellationToken);
        await run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.HubSettingsAsync());
        Assert.Contains("this app is no longer fresh", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app.example: unlink it there, or reinstall with replace", w.Kit.Logs.All);
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey);
    }

    [Fact]
    public async Task Without_a_file_nothing_happens_and_no_log_line_is_written()
    {
        await using var w = await World.CreateAsync();
        await w.Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(w.Hub.InstallRequests);
        Assert.DoesNotContain("InstallLink", w.Kit.Logs.All);
        await w.AssertFreshAsync();
    }

    // ---- a re-link of the same hub (decision 777) ----

    private const string NewApp = "https://app-new.example", NewKey = "cak_relink_key_00000000000000000", NewAiKey = "cak_relink_ai_000000000000000000", OtherHub = "https://other-hub.example";

    /// <summary>An app that was linked by an install link and has people (an administrator and a member, or a member only), and a hub that will make a NEW key for a new address of the app.</summary>
    private static async Task<World> LinkedAsync(bool admin = true)
    {
        var w = await World.CreateAsync();
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());
        if (admin) await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, hub_sub) values (gen_random_uuid(), 'owner', 'x', 'x', true, array['admin'], 'sub-owner')");
        await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, hub_sub) values (gen_random_uuid(), 'helper', 'x', 'x', true, array['member'], 'sub-helper')");
        w.Hub.InstallUsed = false;
        w.Hub.InstallRequests.Clear();
        w.Hub.InstallOrigin = NewApp;
        w.Hub.NextKey = NewKey;
        w.Hub.NextAiKey = NewAiKey;
        w.Hub.InstallScopes = ["signin", "ai"];
        return w;
    }

    private static Task<string> PeopleStateAsync(World w) =>
        w.Db.ScalarAsync<string>("select coalesce(string_agg(id || ' ' || name || ' ' || roles::text || ' ' || coalesce(hub_sub, '') || ' ' || state, ';' order by name), '') from users");

    private static Task<string> ConnStateAsync(World w) => w.Db.ScalarAsync<string>("select coalesce(string_agg(row_to_json(c)::text, ';'), '') from app_connections c");

    private static Task<string> KeyRowAsync(World w) => w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'hub.app_key'");

    [Fact]
    public async Task A_file_of_the_same_hub_re_links_a_running_app_with_a_new_key_and_new_rights_and_keeps_its_people_and_its_passkey_address()
    {
        await using var w = await LinkedAsync();
        var people = await PeopleStateAsync(w);
        var oldRow = await KeyRowAsync(w);
        Assert.Equal("\"" + AppOrigin + "\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp));

        Assert.False(File.Exists(w.FilePath));                                                                    // used once, deleted as on the fresh path
        var (body, authorization) = Assert.Single(w.Hub.InstallRequests);
        Assert.Equal($$"""{"grant":"install","code":"{{w.Hub.InstallCode}}","origin":"{{NewApp}}"}""", body);      // the same exchange as always: no key, no Bearer
        Assert.Null(authorization);
        var row = await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(1, await w.ConnectionsAsync());                                                              // replaced, not added
        Assert.Equal(["signin", "ai"], row.Scopes);                                                               // the rights of the answer, nothing from the file or from before
        Assert.Equal(ConnectRules.Hash(NewKey), row.KeyHash);
        Assert.Equal(ConnectRules.Hash(NewAiKey), row.AiKeyHash);
        var keys = w.Get<HubKeyStore>();
        var hubKey = await keys.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal((HubOrigin, NewKey), (hubKey.Url, hubKey.Key));
        Assert.NotEqual(oldRow, await KeyRowAsync(w));                                                            // the old key is no longer stored, in no form
        Assert.Equal(NewAiKey, (await keys.GetAiAsync(TestContext.Current.CancellationToken)).Key);
        Assert.Equal((HubOrigin, "installed-app", TestHub.InstallSecret, true), await Sign(w));
        // the people, their roles and their sign-in mapping are as they were; the first-admin rule did not run
        Assert.Equal(people, await PeopleStateAsync(w));
        // the address for passkeys stays as it was (the new file's origin does not replace it)
        Assert.Equal("\"" + AppOrigin + "\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));
        // one line in the history with the hub and the rights, and none of a key or the code
        var history = await w.Db.Data.QueryAsync("select user_name || ' | ' || event || ' | ' || coalesce(detail, '') from account_audit where event = 'install.relink'", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(["install | install.relink | https://hub.example scopes=signin,ai signin ai=ai.example"], history);
        Assert.Contains("Linked to https://hub.example again by the install link", w.Kit.Logs.All);
        Assert.DoesNotContain("first person", w.Kit.Logs.All.Split("again by the install link")[1]);
        await w.AssertNoSecretAnywhereAsync(NewKey, NewAiKey, TestHub.InstallKey, TestHub.InstallAiKey);
        // a restart does not try the file again
        await w.Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        Assert.Single(w.Hub.InstallRequests);
    }

    private static async Task<(string?, string?, string?, bool)> Sign(World w)
    {
        var c = await w.Get<HubSettingsStore>().GetAsync(TestContext.Current.CancellationToken);
        return (c.Url, c.ClientId, c.Secret, c.Enabled);
    }

    [Fact]
    public async Task A_re_link_does_not_apply_the_first_admin_rule_an_app_without_an_administrator_stays_closed_to_other_roles()
    {
        await using var w = await LinkedAsync(admin: false);
        Assert.Equal(0, await w.Get<UserStore>().CountActiveAdminsAsync(TestContext.Current.CancellationToken));
        var people = await PeopleStateAsync(w);

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp));

        Assert.Equal(1, await w.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
        Assert.Equal(people, await PeopleStateAsync(w));                                                            // nobody was made an administrator
        Assert.Equal(0, await w.Get<UserStore>().CountActiveAdminsAsync(TestContext.Current.CancellationToken));
        var refused = await w.Get<HubAccounts>().SignInAsync(new HubIdentity("sub-newcomer", "sid-9", "newcomer", "member"), TestAccounts.Ip, "test agent", TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);                                                                                   // AUTH-09 as ever: only the role admin comes in while nobody administers
        Assert.Equal(0, await w.CountAsync("select count(*) from users where hub_sub = 'sub-newcomer'"));
    }

    [Fact]
    public async Task A_file_of_another_hub_is_refused_while_the_app_is_connected_and_changes_nothing_and_asks_nobody()
    {
        await using var w = await LinkedAsync();
        var (people, oldRow) = (await PeopleStateAsync(w), await KeyRowAsync(w));
        var connection = await ConnStateAsync(w);

        await w.RunAsync(World.FileText(w.Hub, hubOrigin: OtherHub, origin: NewApp));

        Assert.False(File.Exists(w.FilePath));
        Assert.Empty(w.Hub.InstallRequests);                                                                        // nobody was asked
        Assert.Contains("is not used: this app is connected to another hub", w.Kit.Logs.All);
        Assert.Equal(connection, await ConnStateAsync(w));
        Assert.Equal(oldRow, await KeyRowAsync(w));
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
    }

    [Fact]
    public async Task A_hub_address_connected_in_another_way_is_refused_and_a_connection_without_a_key_is_not_live()
    {
        await using var w = await World.CreateAsync(db => Task.CompletedTask);
        await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values (gen_random_uuid(), 'owner', 'x', 'x', true, array['admin'])");

        // a hub of the file's origin stored in another way: refused, with its own word
        await w.Db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values (gen_random_uuid(), 'https://hub.example', 'app', 'hub', 'https://hub.example', array['demo.read'], now())");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Contains("connected in another way", w.Kit.Logs.All);
        await w.Db.ExecAsync("delete from app_connections");

        // a hub connection that holds no key (its row, or its setting) is no connection to re-link
        await using var v = await LinkedAsync();
        await v.Db.ExecAsync("update app_connections set key_hash = null");
        await v.RunAsync(World.FileText(v.Hub, origin: NewApp));
        Assert.Empty(v.Hub.InstallRequests);
        Assert.Contains("holds no key any more", v.Kit.Logs.All);
        await v.Db.ExecAsync("update app_connections set key_hash = 'abc'");
        await v.Db.ExecAsync("delete from instance_settings where key = 'hub.app_key'");
        await v.RunAsync(World.FileText(v.Hub, origin: NewApp));
        Assert.Empty(v.Hub.InstallRequests);
        Assert.Equal(0, await v.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
    }

    [Fact]
    public async Task A_file_with_the_right_hub_and_a_bad_code_changes_nothing_and_the_old_key_still_stands()
    {
        await using var w = await LinkedAsync();
        var (people, oldRow) = (await PeopleStateAsync(w), await KeyRowAsync(w));
        var connection = await ConnStateAsync(w);

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp, code: "jos_inst_" + new string('z', 43)));

        Assert.False(File.Exists(w.FilePath));
        Assert.Single(w.Hub.InstallRequests);
        Assert.Contains("was not accepted by https://hub.example", w.Kit.Logs.All);
        Assert.Equal(connection, await ConnStateAsync(w));
        Assert.Equal(oldRow, await KeyRowAsync(w));
        Assert.Equal(TestHub.InstallKey, (await w.Get<HubKeyStore>().GetAsync(TestContext.Current.CancellationToken)).Key);          // the old key still works
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
    }

    [Theory]
    [InlineData(Wrong.BaseIsAnotherHub)]
    [InlineData(Wrong.IssuerIsAnotherHub)]
    [InlineData(Wrong.KeyKept)]
    public async Task An_answer_that_is_not_the_hub_of_the_file_changes_nothing_in_a_re_link(Wrong wrong)
    {
        await using var w = await LinkedAsync();
        var (people, oldRow) = (await PeopleStateAsync(w), await KeyRowAsync(w));
        var connection = await ConnStateAsync(w);
        switch (wrong)
        {
            case Wrong.BaseIsAnotherHub: w.Hub.InstallBase = "https://elsewhere.example"; break;
            case Wrong.IssuerIsAnotherHub: w.Hub.InstallIssuer = "https://elsewhere.example"; break;
            case Wrong.KeyKept: w.Hub.InstallKeyKept = true; break;
        }

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp));

        Assert.Single(w.Hub.InstallRequests);
        Assert.Contains("this app keeps the connection it has", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app-new.example", w.Kit.Logs.All);
        Assert.Equal(connection, await ConnStateAsync(w));
        Assert.Equal(oldRow, await KeyRowAsync(w));
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
        await w.AssertNoSecretAnywhereAsync(NewKey, NewAiKey);
    }

    [Fact]
    public async Task A_connection_that_moves_to_another_hub_while_the_exchange_runs_is_not_overwritten_by_the_re_link()
    {
        await using var w = await LinkedAsync();
        // while the hub answers, the administrator of this app connects another hub (the row and the address change)
        w.Route.Before = () => w.Db.ExecAsync("update app_connections set origin = 'https://other-hub.example', base_url = 'https://other-hub.example'");
        var oldRow = await KeyRowAsync(w);

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp));

        Assert.Single(w.Hub.InstallRequests);                                                                       // the hub was asked, its new key is not held here
        Assert.Contains("the connection of this app changed meanwhile", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app-new.example", w.Kit.Logs.All);
        Assert.Equal(OtherHub, (await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken))!.Origin);
        Assert.Equal(oldRow, await KeyRowAsync(w));
        Assert.Equal(TestHub.InstallKey, (await w.Get<HubKeyStore>().GetAsync(TestContext.Current.CancellationToken)).Key);
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event = 'install.relink'"));
    }

    // ---- the first link of an app that has people and no connection (decision 779) ----

    /// <summary>A running app that was set up by hand: a local administrator with a session and a passkey, a local member, a passkey address, and no connection of any kind.</summary>
    private static async Task<World> LocalAsync(bool address = true)
    {
        var w = await World.CreateAsync(db => Task.CompletedTask);
        await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values (gen_random_uuid(), 'owner', 'x', 'x', true, array['admin'])");
        await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values (gen_random_uuid(), 'jane', 'x', 'x', true, array['member'])");
        await w.Db.ExecAsync("insert into sessions (hash, user_id, created_at, last_seen, rotated_at, form_token) select 'session-hash-1', id, now(), now(), now(), 'f' from users where name = 'owner'");
        await w.Db.ExecAsync("insert into passkeys (user_id, credential_id, public_key, name) select id, decode('00112233445566778899aabbccddeeff', 'hex'), decode('01', 'hex'), 'key' from users where name = 'owner'");
        if (address) await w.Db.ExecAsync("insert into instance_settings (key, value) values ('site.address', '\"https://old-app.example\"')");
        return w;
    }

    private static Task<string> SessionsAndPasskeysAsync(World w) =>
        w.Db.ScalarAsync<string>("select (select coalesce(string_agg(hash || user_id, ';' order by hash), '') from sessions) || '|' || (select coalesce(string_agg(name || user_id || encode(credential_id, 'hex'), ';'), '') from passkeys)");

    [Fact]
    public async Task An_app_with_a_local_administrator_and_no_connection_is_linked_for_the_first_time_and_nobody_gets_an_account_or_a_role()
    {
        await using var w = await LocalAsync(address: false);
        var (people, others) = (await PeopleStateAsync(w), await SessionsAndPasskeysAsync(w));
        Assert.Equal(0, await w.ConnectionsAsync());

        await w.RunAsync(World.FileText(w.Hub));

        Assert.False(File.Exists(w.FilePath));
        var (body, authorization) = Assert.Single(w.Hub.InstallRequests);                                         // the same exchange as the fresh path: no key, no Bearer
        Assert.Equal($$"""{"grant":"install","code":"{{w.Hub.InstallCode}}","origin":"{{AppOrigin}}"}""", body);
        Assert.Null(authorization);
        var row = await w.Get<AppConnectionStore>().FindHubAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(["signin", "ai", "tools"], row.Scopes);
        Assert.Equal(ConnectRules.Hash(TestHub.InstallKey), row.KeyHash);
        Assert.Null(await w.Db.ScalarAsync<Guid?>("select linked_by from app_connections"));
        var hubKey = await w.Get<HubKeyStore>().GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal((HubOrigin, TestHub.InstallKey), (hubKey.Url, hubKey.Key));
        Assert.Equal((HubOrigin, "installed-app", TestHub.InstallSecret, true), await Sign(w));

        // the people, their roles, sessions and passkeys are as they were; the first-admin rule did not run; no address was written
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(2, await w.PeopleAsync());
        Assert.Equal(0, await w.CountAsync("select count(*) from users where hub_sub is not null"));
        Assert.Equal(others, await SessionsAndPasskeysAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from instance_settings where key = 'site.address'"));
        // one line in the history with the hub, the rights and how many local accounts stay; none of a name, a key or the code
        var history = await w.Db.Data.QueryAsync("select user_name || ' | ' || event || ' | ' || coalesce(detail, '') from account_audit where event like 'install.%' or event = 'connect.install'", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(["install | install.firstlink | https://hub.example scopes=signin,ai,tools signin ai=ai.example; 2 local accounts stay"], history);
        Assert.Contains("Linked to https://hub.example by the install link for the first time; 2 local accounts stay; the people of this app keep their accounts, and people of the hub sign in as their own accounts.", w.Kit.Logs.All);
        Assert.DoesNotContain("first person who signs in", w.Kit.Logs.All);
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret);
        Assert.DoesNotContain("owner", string.Join('\n', history));
        // a restart does not try the file again
        await w.Get<InstallLink>().RunAsync(TestContext.Current.CancellationToken);
        Assert.Single(w.Hub.InstallRequests);
    }

    [Fact]
    public async Task The_first_link_leaves_the_address_for_passkeys_as_it_stands_and_one_account_is_counted_in_the_singular()
    {
        await using var w = await LocalAsync();
        await w.Db.ExecAsync("delete from users where name = 'jane'");
        w.Hub.InstallOrigin = NewApp;                                                                                // the file's origin is another one than the stored address

        await w.RunAsync(World.FileText(w.Hub, origin: NewApp));

        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal("\"https://old-app.example\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));
        Assert.Equal("install | install.firstlink | https://hub.example scopes=signin,ai,tools signin ai=ai.example; 1 local account stays",
            await w.Db.ScalarAsync<string>("select user_name || ' | ' || event || ' | ' || detail from account_audit where event = 'install.firstlink'"));
        Assert.Contains("for the first time; 1 local account stays;", w.Kit.Logs.All);
    }

    [Fact]
    public async Task A_person_of_the_hub_who_signs_in_after_the_first_link_gets_a_new_account_and_is_never_joined_to_a_local_account_of_the_same_name()
    {
        await using var w = await LocalAsync();
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(1, await w.ConnectionsAsync());

        // the hub says its person is "jane" and a member: the local "jane" is another person, so a new account is made, by the hub id only
        var jane = await w.Get<HubAccounts>().SignInAsync(new HubIdentity("sub-jane", "sid-1", "jane", "member"), TestAccounts.Ip, "test agent", TestContext.Current.CancellationToken);
        Assert.True(jane.Ok);
        Assert.NotEqual("jane", jane.Value.User);
        Assert.Equal(3, await w.PeopleAsync());
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub = 'sub-jane'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from users where name = 'jane' and hub_sub is null and 'member' = any(roles)"));      // the local one is untouched
        // and the hub's administrator is no local administrator: the local administrator was not given a hub id
        var admin = await w.Get<HubAccounts>().SignInAsync(new HubIdentity("sub-owner", "sid-2", "owner", "admin"), TestAccounts.Ip, "test agent", TestContext.Current.CancellationToken);
        Assert.True(admin.Ok);
        Assert.Equal(1, await w.CountAsync("select count(*) from users where name = 'owner' and hub_sub is null"));
        Assert.Equal(4, await w.PeopleAsync());
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub = 'sub-owner' and name <> 'owner'"));
    }

    [Fact]
    public async Task A_first_link_with_a_code_the_hub_refuses_stores_no_connection_and_the_local_people_are_as_they_were()
    {
        await using var w = await LocalAsync();
        var (people, others) = (await PeopleStateAsync(w), await SessionsAndPasskeysAsync(w));

        await w.RunAsync(World.FileText(w.Hub, code: "jos_inst_" + new string('z', 43)));

        Assert.False(File.Exists(w.FilePath));
        Assert.Single(w.Hub.InstallRequests);                                                                       // the hub was asked, and refused
        Assert.Contains("was not accepted by https://hub.example", w.Kit.Logs.All);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.CountAsync("select count(*) from instance_settings where key like 'hub.%' or key like 'ai.%'"));
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(others, await SessionsAndPasskeysAsync(w));
        Assert.Equal("\"https://old-app.example\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event like 'install.%'"));
        Assert.DoesNotContain("by the install link for the first time", w.Kit.Logs.All);
    }

    [Theory]
    [InlineData(Wrong.BaseIsAnotherHub)]
    [InlineData(Wrong.IssuerIsAnotherHub)]
    [InlineData(Wrong.KeyKept)]
    public async Task An_answer_that_is_not_the_hub_of_the_file_changes_nothing_in_a_first_link(Wrong wrong)
    {
        await using var w = await LocalAsync();
        var (people, others) = (await PeopleStateAsync(w), await SessionsAndPasskeysAsync(w));
        switch (wrong)
        {
            case Wrong.BaseIsAnotherHub: w.Hub.InstallBase = "https://elsewhere.example"; break;
            case Wrong.IssuerIsAnotherHub: w.Hub.InstallIssuer = "https://elsewhere.example"; break;
            case Wrong.KeyKept: w.Hub.InstallKeyKept = true; break;
        }

        await w.RunAsync(World.FileText(w.Hub));

        Assert.Single(w.Hub.InstallRequests);
        Assert.Contains("this app keeps its people and has no connection", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app.example", w.Kit.Logs.All);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.CountAsync("select count(*) from instance_settings where key like 'hub.%' or key like 'ai.%'"));
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(others, await SessionsAndPasskeysAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event like 'install.%'"));
        await w.AssertNoSecretAnywhereAsync(TestHub.InstallKey, TestHub.InstallAiKey, TestHub.InstallSecret);
    }

    [Theory]
    [InlineData("hub", "https://other-hub.example")]
    [InlineData("app", "https://hub.example")]
    public async Task A_connection_stored_while_the_exchange_runs_is_not_overwritten_by_the_first_link(string kind, string origin)
    {
        await using var w = await LocalAsync();
        // while the hub answers, the administrator connects another hub (or the hub's address is connected in another way)
        w.Route.Before = () => w.Db.ExecAsync($"insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at, key_hash) values (gen_random_uuid(), '{origin}', '{kind}', 'meanwhile', '{origin}', array['demo.read'], now(), 'abc')");

        await w.RunAsync(World.FileText(w.Hub));

        Assert.Single(w.Hub.InstallRequests);                                                                       // the hub was asked, its key is not held here
        Assert.Contains("the connection of this app changed meanwhile", w.Kit.Logs.All);
        Assert.Contains("may hold a link for https://app.example", w.Kit.Logs.All);
        Assert.Equal($"{origin}|{kind}|meanwhile|abc", await w.Db.ScalarAsync<string>("select origin || '|' || kind || '|' || name || '|' || key_hash from app_connections"));
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(0, await w.CountAsync("select count(*) from instance_settings where key like 'hub.%' or key like 'ai.%'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event like 'install.%'"));
        Assert.Equal(2, await w.PeopleAsync());
    }

    [Fact]
    public async Task A_first_link_of_an_app_with_a_connection_to_another_hub_or_another_kind_at_the_hub_or_a_hub_in_its_settings_is_refused_and_asks_nobody()
    {
        await using var w = await LocalAsync();
        var people = await PeopleStateAsync(w);

        // a hub address typed into the settings (no row): its sign-in client would be written over, so it is refused
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('hub.url', '\"https://typed.example\"')");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Contains("stands in the settings of this app without a stored connection", w.Kit.Logs.All);
        await w.Db.ExecAsync("delete from instance_settings where key = 'hub.url'");

        // the hub's own address connected in another way
        await w.Db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values (gen_random_uuid(), 'https://hub.example', 'app', 'hub', 'https://hub.example', array['demo.read'], now())");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Contains("connected in another way", w.Kit.Logs.All);
        await w.Db.ExecAsync("delete from app_connections");

        // another hub
        await w.Db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at, key_hash) values (gen_random_uuid(), 'https://other-hub.example', 'hub', 'other', 'https://other-hub.example', array['signin'], now(), 'abc')");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Empty(w.Hub.InstallRequests);
        Assert.Contains("connected to another hub", w.Kit.Logs.All);

        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(people, await PeopleStateAsync(w));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where event like 'install.%'"));
    }

    [Fact]
    public async Task A_connection_to_an_unrelated_app_does_not_stop_the_first_link_and_stays()
    {
        await using var w = await LocalAsync();
        await w.Db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values (gen_random_uuid(), 'https://calendar.example', 'app', 'calendar', 'https://calendar.example', array['demo.read'], now())");
        await w.RunAsync(World.FileText(w.Hub));
        Assert.Equal(2, await w.ConnectionsAsync());
        Assert.Equal(1, await w.CountAsync("select count(*) from app_connections where origin = 'https://calendar.example' and kind = 'app'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from app_connections where kind = 'hub'"));
    }

    [Fact]
    public void The_decision_lets_the_file_act_only_on_a_fresh_app_or_a_live_connection_to_exactly_its_hub()
    {
        ConnectionRow Row(string origin, string kind = ConnectionKind.Hub, string? hash = "h") => new(Guid.NewGuid(), origin, kind, "n", origin, ["signin"], null, null, DateTimeOffset.UtcNow, null, hash, null);
        var live = new HubConnection(HubOrigin, "key");
        Assert.Equal(InstallRules.Mode.Fresh, InstallRules.Decide(false, null, null, new HubConnection(null, null), HubOrigin, false));
        Assert.Equal(InstallRules.Mode.Relink, InstallRules.Decide(true, Row(HubOrigin), Row(HubOrigin), live, HubOrigin, false));
        Assert.Equal(InstallRules.Mode.OtherHub, InstallRules.Decide(true, Row(OtherHub), null, live, HubOrigin, false));
        Assert.Equal(InstallRules.Mode.OtherHub, InstallRules.Decide(true, Row("https://hub.example:8443"), null, live, HubOrigin, false));      // another port is another hub
        Assert.Equal(InstallRules.Mode.FirstLink, InstallRules.Decide(true, null, null, live, HubOrigin, false));                       // people or data, no connection row, no hub in the settings
        Assert.Equal(InstallRules.Mode.OtherKind, InstallRules.Decide(true, null, Row(HubOrigin, ConnectionKind.App), live, HubOrigin, false));
        Assert.Equal(InstallRules.Mode.Settings, InstallRules.Decide(true, null, null, live, HubOrigin, true));                          // a hub or an AI connection typed into the settings, no row
        Assert.Equal(InstallRules.Mode.OtherKind, InstallRules.Decide(true, null, Row(HubOrigin, ConnectionKind.App), live, HubOrigin, true));
        Assert.Equal(InstallRules.Mode.Relink, InstallRules.Decide(true, Row(HubOrigin), null, live, HubOrigin, true));                  // settings stand with a live row: a re-link, as before
        Assert.Equal(InstallRules.Mode.NotLive, InstallRules.Decide(true, Row(HubOrigin, hash: null), null, live, HubOrigin, false));       // the row holds no key
        Assert.Equal(InstallRules.Mode.NotLive, InstallRules.Decide(true, Row(HubOrigin), null, new HubConnection(HubOrigin, null), HubOrigin, false));  // the settings hold no key
        Assert.Equal(InstallRules.Mode.NotLive, InstallRules.Decide(true, Row(HubOrigin), null, new HubConnection(OtherHub, "key"), HubOrigin, false)); // the key is for another address
    }
}
