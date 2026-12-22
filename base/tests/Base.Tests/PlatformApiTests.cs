using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StartApp;
using StartApp.Items;

namespace Base.Tests;

/// <summary>
/// The management contract of a hosting platform (decision 782, CONTRACT-05): <c>GET /api</c>, <c>/api/health</c>, <c>/api/state</c>, <c>/api/connections</c>, <c>/api/configure</c> and <c>/api/actions/{id}</c>, the key in <c>X-Api-Key</c> (<c>MAT_API_KEY</c>), the settings that are
/// changed all or nothing, the buttons that run a service and never a critical one. Security and contract only: what the answers hold and what they never hold.
/// </summary>
public class PlatformApiTests
{
    private const string Key = "platform-key-0000-aaaa-test-only";

    private static readonly string[] Private = ["/api/state", "/api/state/open", "/api/connections"];

    private static BaseAppOptions With(BaseAppOptions o, PlatformOptions? platform = null) =>
        o with
        {
            Settings = [.. o.Settings, SettingRule.Text("site.title", SettingScope.Instance, 60), SettingRule.Int("site.limit", SettingScope.Instance, 1, 50), SettingRule.OneOf("site.mode", SettingScope.Instance, "calm", "busy"), SettingRule.Text("site.fixed", SettingScope.Instance, 60)],
            Platform = platform ?? Declared,
        };

    private static PlatformOptions Declared => new()
    {
        State =
        [
            new("open", new Localized("Open entries", "Offene Einträge"), async c => new PlatformValue((await c.Run(c.Service<CountItems>(), default(None))).Value.Open)) { Icon = "list", WarnAbove = 5, ErrorAbove = 10 },
            new("note", new Localized("Note", "Notiz"), _ => ValueTask.FromResult(new PlatformValue("hello", Text: "Hello there"))) { Widget = "text" },
            new("broken", new Localized("Broken", "Kaputt"), _ => throw new InvalidOperationException("SECRET-REASON-OF-THE-APP")),
            new("when", new Localized("When", "Wann"), _ => ValueTask.FromResult(new PlatformValue(new DateTimeOffset(2026, 12, 16, 8, 15, 0, TimeSpan.FromHours(1))))) { Widget = "time" },
        ],
        Actions =
        [
            PlatformAction.Link("people", new Localized("People", "Leute"), "/people", "users"),
            PlatformAction.Post<ForgetRememberedDevices>("forget", new Localized("Forget devices", "Geräte vergessen"), "trash"),
            PlatformAction.Post<EndOtherDevices>("sign-out-others", new Localized("Sign out others", "Andere abmelden"), "log-out", new Localized("Really sign out all others?", "Wirklich alle anderen abmelden?")),
        ],
        Configure =
        [
            new("site.title", new Localized("Title", "Titel")) { Required = true, Pattern = "^[^\\n]{1,60}$", Placeholder = new Localized("A title", "Ein Titel") },
            new("site.limit", new Localized("Limit", "Grenze"), "number") { Min = 1, Max = 50 },
            new("site.mode", new Localized("Mode", "Modus"), "select") { Options = [new("calm", new Localized("Calm", "Ruhig")), new("busy", new Localized("Busy", "Geschäftig"))], Restart = true },
            new("mail.password", new Localized("Mail password", "Mail-Passwort"), "secret"),
            new("site.fixed", new Localized("Fixed", "Fest")) { Env = "TEST_FIXED_SITE" },
        ],
        Provides = ["items"],
        Contributes = new Dictionary<string, IReadOnlyList<string>> { ["search"] = ["items"] },
    };

    private static async Task<StartAppKit> StartAsync(TestDb db, string? key = Key, PlatformOptions? platform = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? more = null) =>
        await StartAppKit.StartAsync(db, options: o => more is null ? With(o, platform) : more(With(o, platform)), configure: b =>
        {
            if (key is not null) b.Configuration["MAT_API_KEY"] = key;
            configure?.Invoke(b);
        });

    private static HttpRequestMessage Req(HttpMethod method, string url, string? key = Key, string? body = null, string? language = null)
    {
        var r = new HttpRequestMessage(method, url);
        if (key is not null) r.Headers.Add("X-Api-Key", key);
        if (language is not null) r.Headers.Add("Accept-Language", language);
        if (body is not null) r.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return r;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    // ---- the key ----

    [Fact]
    public async Task The_private_endpoints_need_the_key_a_wrong_one_and_no_one_get_401()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        foreach (var url in Private.Append("/api/configure"))
        {
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Get, url, Key), ct)).StatusCode);
            foreach (var wrong in new string?[] { null, "", "wrong", Key + "x", Key[..^1], Key.ToUpperInvariant() })
            {
                var r = await kit.Client.SendAsync(Req(HttpMethod.Get, url, wrong), ct);
                Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
                Assert.DoesNotContain(Key, await r.Content.ReadAsStringAsync(ct));
            }
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Put, "/api/configure", "wrong", "{}"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget", "wrong"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget", null), ct)).StatusCode);
        // the session of a person is no key: the platform's doors never read the cookie
        var admin = await kit.AddPersonAsync("root", "admin");
        var viaSession = kit.Get("/api/state", admin.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(viaSession, ct)).StatusCode);
        // the key in the query is no key either
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.GetAsync("/api/state?key=" + Key, ct)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Without_MAT_API_KEY_every_private_endpoint_answers_401_even_to_an_empty_header(string? empty)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, key: empty ?? "");
        foreach (var sent in new string?[] { null, "", "   ", "anything" })
        {
            foreach (var url in Private.Append("/api/configure"))
                Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Get, url, sent), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Put, "/api/configure", sent, "{\"site.title\":\"x\"}"), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget", sent), ct)).StatusCode);
        }
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from instance_settings where key like 'site.%'"));
        var about = await JsonOf(await kit.Client.GetAsync("/api", ct));
        Assert.False(about.GetProperty("auth").GetProperty("apiKey").GetBoolean());
    }

    [Fact]
    public async Task A_key_of_less_than_32_characters_counts_as_not_set_and_the_log_names_the_variable_never_the_value()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        var shortKey = Key[..31];
        await using (var kit = await StartAsync(db, key: shortKey))
        {
            foreach (var url in Private.Append("/api/configure"))
                Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Get, url, shortKey), ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget", shortKey), ct)).StatusCode);
            Assert.False((await JsonOf(await kit.Client.GetAsync("/api", ct))).GetProperty("auth").GetProperty("apiKey").GetBoolean());
            Assert.Contains(PlatformEnv.ApiKeyVar, kit.Logs.All);
            Assert.DoesNotContain(shortKey, kit.Logs.All);
        }
        await using var enough = await StartAsync(db, key: Key);            // 32 characters: the least that counts
        Assert.Equal(PlatformEnv.MinKeyLength, Key.Length);
        Assert.Equal(HttpStatusCode.OK, (await enough.Client.SendAsync(Req(HttpMethod.Get, "/api/state", Key), ct)).StatusCode);
    }

    [Fact]
    public async Task Junk_requests_from_one_address_never_block_the_platform_with_the_right_key()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 40; i++) codes.Add((await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state", "junk-" + i), ct)).StatusCode);
        Assert.Equal(30, codes.Count(c => c == HttpStatusCode.Unauthorized));          // thirty wrong keys a minute are answered, the rest are told to wait
        Assert.Equal(10, codes.Count(c => c == HttpStatusCode.TooManyRequests));
        var wait = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state", "junk-more"), ct);
        Assert.True(wait.Headers.Contains("Retry-After"));
        // the right key has a bucket of its own: from the same address, at once
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state", Key), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget", Key), ct)).StatusCode);
        // and the description with a wrong key is answered as with none (it counts as a wrong key, but never as a 401)
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api", "junk"), ct)).StatusCode);
    }

    // ---- GET /api ----

    [Fact]
    public async Task The_description_with_the_key_names_the_admin_pages_the_patterns_and_what_the_environment_fixes_and_without_it_none_of_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, configure: b => b.Configuration["TEST_FIXED_SITE"] = "VALUE-OF-THE-ENVIRONMENT", more: o => o with { Places = [.. o.Places, new Base.Ui.Place("/audit", "settings.title", "shield", "audit.read")] });
        var open = await kit.Client.GetAsync("/api", ct);
        var openText = await open.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("/audit", openText);                      // a page only the administrator reaches
        Assert.DoesNotContain("\"pattern\"", openText);
        Assert.DoesNotContain("\"fixed\"", openText);
        Assert.Contains("\"/settings\"", openText);                    // the pages everybody reaches stay
        var full = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api", Key), ct);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("no-cache, private", full.Headers.CacheControl!.ToString());
        Assert.NotEqual(open.Headers.ETag!.ToString(), full.Headers.ETag!.ToString());
        var doc = await JsonOf(full);
        Assert.Contains("/audit", doc.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("path").GetString()));
        var configure = doc.GetProperty("configure").EnumerateArray().ToArray();
        Assert.Equal("^[^\\n]{1,60}$", configure[0].GetProperty("pattern").GetString());
        Assert.False(configure[0].GetProperty("fixed").GetBoolean());
        Assert.True(configure[4].GetProperty("fixed").GetBoolean());                      // a fact (the environment fixes it), not the value
        Assert.DoesNotContain("VALUE-OF-THE-ENVIRONMENT", await full.Content.ReadAsStringAsync(ct));
        // a wrong key gets the public one
        Assert.Equal(openText, await (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api", "wrong-key"), ct)).Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task The_description_holds_names_and_limits_and_no_value_and_is_the_same_for_everybody()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, configure: b => b.Configuration["TEST_FIXED_SITE"] = "VALUE-OF-THE-ENVIRONMENT");
        await db.ExecAsync("insert into instance_settings (key, value) values ('site.title', '\"A-STORED-TITLE\"'::jsonb)");
        var r = await kit.Client.GetAsync("/api", ct);                                      // no key: anonymous
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("no-cache", r.Headers.CacheControl!.ToString());
        Assert.NotNull(r.Headers.ETag);
        var text = await r.Content.ReadAsStringAsync(ct);
        var doc = JsonDocument.Parse(text).RootElement;
        Assert.Equal(new[] { "actions", "app", "auth", "configure", "consumes", "contract", "contributes", "pages", "permissions", "provides", "quotas", "roles", "state" }, doc.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, doc.GetProperty("contract").GetInt32());
        var app = doc.GetProperty("app");
        Assert.Equal(["accent", "description", "home", "icon", "id", "name", "version"], app.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("startapp", app.GetProperty("id").GetString());
        Assert.Matches("^#[0-9a-f]{6}$", app.GetProperty("accent").GetString());
        Assert.Equal("/", app.GetProperty("home").GetString());
        Assert.True(doc.GetProperty("auth").GetProperty("apiKey").GetBoolean());
        Assert.Equal(["admin", "member", "viewer"], doc.GetProperty("roles").EnumerateArray().Select(x => x.GetProperty("key").GetString()));      // the most powerful first
        Assert.Contains("items.read", doc.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["open", "note", "broken", "when"], doc.GetProperty("state").EnumerateArray().Select(x => x.GetProperty("key").GetString()));
        Assert.Equal(5, doc.GetProperty("state")[0].GetProperty("warnAbove").GetInt32());
        var actions = doc.GetProperty("actions").EnumerateArray().ToArray();
        Assert.Equal("link", actions[0].GetProperty("kind").GetString());
        Assert.Equal("/people", actions[0].GetProperty("url").GetString());
        Assert.Equal("post", actions[1].GetProperty("kind").GetString());
        Assert.Equal("/api/actions/forget", actions[1].GetProperty("url").GetString());
        Assert.False(actions[1].GetProperty("danger").GetBoolean());
        Assert.True(actions[2].GetProperty("danger").GetBoolean());
        Assert.False(string.IsNullOrEmpty(actions[2].GetProperty("confirm").GetString()));
        var configure = doc.GetProperty("configure").EnumerateArray().ToArray();
        Assert.True(configure[0].GetProperty("required").GetBoolean());
        Assert.Equal(["calm", "busy"], configure[2].GetProperty("options").EnumerateArray().Select(x => x.GetProperty("value").GetString()));
        Assert.True(configure[2].GetProperty("restart").GetBoolean());
        // without the key no pattern and no word on what the environment fixes
        Assert.All(configure, c => { Assert.False(c.TryGetProperty("fixed", out _)); Assert.False(c.TryGetProperty("pattern", out _)); });
        Assert.Equal(["items"], doc.GetProperty("provides").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["items"], doc.GetProperty("contributes").GetProperty("search").EnumerateArray().Select(x => x.GetString()));

        // never a value, a key, an address or a secret
        foreach (var never in new[] { Key, "A-STORED-TITLE", "VALUE-OF-THE-ENVIRONMENT", "isSet", "SECRET-REASON-OF-THE-APP", "http://", "https://", "localhost", "BASE_" })
            Assert.DoesNotContain(never, text, StringComparison.Ordinal);

        // the same bytes for everybody (a session changes nothing), a 304 for the same ETag, and the other language has its own tag
        var admin = await kit.AddPersonAsync("root", "admin");
        var again = await kit.Client.SendAsync(kit.Get("/api", admin.Token), ct);
        Assert.Equal(text, await again.Content.ReadAsStringAsync(ct));
        var cached = new HttpRequestMessage(HttpMethod.Get, "/api");
        cached.Headers.TryAddWithoutValidation("If-None-Match", r.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.NotModified, (await kit.Client.SendAsync(cached, ct)).StatusCode);
        var en = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api", null, language: "en"), ct);
        var de = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api", null, language: "de-DE,de;q=0.9"), ct);
        Assert.NotEqual(en.Headers.ETag!.ToString(), de.Headers.ETag!.ToString());
        Assert.Equal("Open entries", (await JsonOf(en)).GetProperty("state")[0].GetProperty("label").GetString());
        Assert.Equal("Offene Einträge", (await JsonOf(de)).GetProperty("state")[0].GetProperty("label").GetString());
        Assert.Contains("Accept-Language", en.Headers.Vary);
    }

    [Fact]
    public async Task An_app_without_platform_options_answers_the_description_with_empty_lists()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var doc = await JsonOf(await kit.Client.GetAsync("/api", TestContext.Current.CancellationToken));
        Assert.Equal(0, doc.GetProperty("state").GetArrayLength());
        Assert.Equal(0, doc.GetProperty("actions").GetArrayLength());
        Assert.Equal(0, doc.GetProperty("configure").GetArrayLength());
        Assert.False(doc.GetProperty("auth").GetProperty("apiKey").GetBoolean());
        Assert.NotEmpty(doc.GetProperty("pages").EnumerateArray());
        // and without entries there is no /api/configure at all
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/configure"), TestContext.Current.CancellationToken)).StatusCode);
    }

    // ---- GET /api/health ----

    [Fact]
    public async Task Health_lists_its_checks_and_keeps_every_field_it_had()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var ok = await JsonOf(await kit.Client.GetAsync("/api/health", ct));
        Assert.Equal(["app", "base", "checks", "contract", "db", "ok", "status", "time", "version"], ok.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["database", "app"], ok.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.All(ok.GetProperty("checks").EnumerateArray(), c => Assert.Equal("ok", c.GetProperty("status").GetString()));
        var state = kit.App.Services.GetRequiredService<HealthState>();
        state.Set("some-signal", true);
        var r = await kit.Client.GetAsync("/api/health", ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"degraded\"", text);
        Assert.DoesNotContain("some-signal", text);                                       // the reason stays inside
    }

    // ---- GET /api/state ----

    [Fact]
    public async Task State_answers_the_values_with_levels_and_a_read_that_throws_is_an_error_and_never_a_failure_or_a_reason()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var all = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state"), ct);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal("no-store", all.Headers.CacheControl?.ToString());
        var text = await all.Content.ReadAsStringAsync(ct);
        var doc = JsonDocument.Parse(text).RootElement;
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", doc.GetProperty("time").GetString());
        var values = doc.GetProperty("values");
        Assert.Equal(0, values.GetProperty("open").GetProperty("value").GetInt32());
        Assert.Equal("hello", values.GetProperty("note").GetProperty("value").GetString());
        Assert.Equal("Hello there", values.GetProperty("note").GetProperty("text").GetString());
        Assert.Equal("2026-12-16T07:15:00Z", values.GetProperty("when").GetProperty("value").GetString());       // a time is always UTC
        Assert.Equal(JsonValueKind.Null, values.GetProperty("broken").GetProperty("value").ValueKind);
        Assert.Equal("error", values.GetProperty("broken").GetProperty("level").GetString());
        Assert.DoesNotContain("SECRET-REASON-OF-THE-APP", text);
        Assert.DoesNotContain("SECRET-REASON-OF-THE-APP", kit.Logs.All);                  // the log says the type of the failure, not its text

        // the limits give the level of a number
        await kit.SeedItemsAsync(Guid.Empty, 0);
        var one = await JsonOf(await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state/note"), ct));
        Assert.Equal(["note"], one.GetProperty("values").EnumerateObject().Select(p => p.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state/nothing"), ct)).StatusCode);
    }

    [Fact]
    public async Task A_number_past_its_limits_is_warn_and_error()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        var level = 0;
        var platform = new PlatformOptions { State = [new("n", new Localized("N"), _ => ValueTask.FromResult(new PlatformValue(level))) { WarnAbove = 5, ErrorAbove = 10, Decimals = 1 }] };
        await using var kit = await StartAsync(db, platform: platform);
        foreach (var (given, expected) in new[] { (3, "ok"), (7, "warn"), (11, "error") })
        {
            level = given;
            var v = (await JsonOf(await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/state/n"), ct))).GetProperty("values").GetProperty("n");
            Assert.Equal(given, v.GetProperty("value").GetDouble());
            if (expected == "ok") Assert.False(v.TryGetProperty("level", out _)); else Assert.Equal(expected, v.GetProperty("level").GetString());
        }
    }

    // ---- GET /api/connections ----

    [Fact]
    public async Task Connections_name_what_the_app_uses_and_offers_without_a_key_or_an_address_of_the_hub()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, more: o => o with { Connect = StartAppHost.ConnectDemo });
        var r = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/connections"), ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var doc = await JsonOf(r);
        Assert.Equal(["hub", "ai"], doc.GetProperty("uses").EnumerateArray().Select(u => u.GetProperty("key").GetString()));
        Assert.All(doc.GetProperty("uses").EnumerateArray(), u => Assert.False(u.GetProperty("linked").GetBoolean()));
        Assert.Equal(["demo.read", "items"], doc.GetProperty("offers").EnumerateArray().Select(u => u.GetProperty("key").GetString()));
        Assert.Equal(["items"], doc.GetProperty("contributes").GetProperty("search").EnumerateArray().Select(x => x.GetString()));
    }

    // ---- POST /api/actions/{id} ----

    [Fact]
    public async Task A_post_action_runs_a_service_of_the_base_as_the_system_and_a_link_or_an_unknown_id_is_a_404()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var r = await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget"), ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await JsonOf(r);
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("message").GetString()));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'platform.action' and detail = 'forget ok'"));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/sign-out-others"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/people"), ct)).StatusCode);       // a link is no post
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/nothing"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/actions/forget"), ct)).StatusCode);
    }

    [Fact]
    public async Task The_history_line_of_an_action_names_its_outcome_and_a_line_that_cannot_be_written_never_turns_a_done_action_into_a_409()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, platform: new PlatformOptions { Actions = [PlatformAction.Post<ForgetRememberedDevices>("forget", new Localized("Forget"), "trash"), PlatformAction.Post<AlwaysRefuses>("refuse", new Localized("Refuse"), "x")] }, configure: b => b.Services.AddSingleton<AlwaysRefuses>());
        Assert.Equal(HttpStatusCode.Conflict, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/refuse"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget"), ct)).StatusCode);
        var lines = await db.Data.QueryAsync("select detail from account_audit where event = 'platform.action' order by id", r => r.GetString(0), ct);
        Assert.Equal(["refuse failed", "forget ok"], lines);
        // the history cannot be written any more: the action that ran is still done and answered
        await db.ExecAsync("alter table account_audit rename to account_audit_gone");
        var done = await kit.Client.SendAsync(Req(HttpMethod.Post, "/api/actions/forget"), ct);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.True((await JsonOf(done)).GetProperty("ok").GetBoolean());
        Assert.Contains("could not be written", kit.Logs.All);
    }

    /// <summary>A service of the test that says no: the outcome of such an action is "failed".</summary>
    public sealed class AlwaysRefuses : Service<None, None>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<None> c) => ValueTask.FromResult<Result<None>>(Error.Conflict("refused", "The test says no."));
    }

    [Fact]
    public async Task A_critical_or_step_up_service_can_never_be_an_action_and_a_dangerous_one_needs_its_confirm()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        // the services of the base that carry a step-up (and so are critical): the start stops for every one of them
        foreach (var critical in new[] { typeof(CreateAccessToken), typeof(SaveOutsideClient) })
        {
            var platform = new PlatformOptions { Actions = [new PlatformAction("press", new Localized("Press")) { Service = critical }] };
            var e = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: platform); });
            Assert.Contains("can never be an action", e.Message);
        }
        var plain = new PlatformOptions { Actions = [new PlatformAction("press", new Localized("Press")) { Service = typeof(EndOtherDevices) }] };       // dangerous and no confirm
        var noConfirm = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: plain); });
        Assert.Contains("Confirm", noConfirm.Message);
        var notAService = new PlatformOptions { Actions = [new PlatformAction("press", new Localized("Press")) { Service = typeof(string) }] };
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: notAService); });
        var needsInput = new PlatformOptions { Actions = [new PlatformAction("press", new Localized("Press")) { Service = typeof(ForgetRememberedDevice) }] };
        var wrongInput = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: needsInput); });
        Assert.Contains("None", wrongInput.Message);
        // a link is a path of the app, never an address elsewhere
        foreach (var bad in new[] { "https://evil.example/", "//evil.example", "people" })
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Actions = [PlatformAction.Link("go", new Localized("Go"), bad)] }); });
    }

    // ---- /api/configure ----

    [Fact]
    public async Task Configure_shows_the_values_and_a_secret_only_as_isSet()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, configure: b => b.Configuration["TEST_FIXED_SITE"] = "from-the-environment");
        var first = await JsonOf(await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/configure"), ct));
        var values = first.GetProperty("values");
        Assert.Equal(["site.title", "site.limit", "site.mode", "mail.password", "site.fixed"], values.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, values.GetProperty("site.title").ValueKind);
        Assert.False(values.GetProperty("mail.password").GetProperty("isSet").GetBoolean());
        Assert.Equal("from-the-environment", values.GetProperty("site.fixed").GetString());

        var put = await kit.Client.SendAsync(Req(HttpMethod.Put, "/api/configure", body: "{\"site.title\":\"My app\",\"site.limit\":7,\"site.mode\":\"busy\",\"mail.password\":\"THE-SECRET-VALUE-123\"}"), ct);
        var putText = await put.Content.ReadAsStringAsync(ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.DoesNotContain("THE-SECRET-VALUE-123", putText);
        var again = await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/configure"), ct);
        var text = await again.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("THE-SECRET-VALUE-123", text);
        var v = JsonDocument.Parse(text).RootElement.GetProperty("values");
        Assert.Equal("My app", v.GetProperty("site.title").GetString());
        Assert.Equal(7, v.GetProperty("site.limit").GetInt32());
        Assert.Equal("busy", v.GetProperty("site.mode").GetString());
        Assert.True(v.GetProperty("mail.password").GetProperty("isSet").GetBoolean());
        Assert.Equal(["isSet"], v.GetProperty("mail.password").EnumerateObject().Select(p => p.Name));

        // the value is stored where the app's settings are, the secret sealed: the plain text is nowhere in the database
        Assert.Equal("\"My app\"", await db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.title'"));
        Assert.DoesNotContain("THE-SECRET-VALUE-123", string.Join("|", await db.Data.QueryAsync("select value::text from instance_settings", r => r.GetString(0), ct)));
        Assert.Equal("THE-SECRET-VALUE-123", await kit.App.Services.GetRequiredService<PlatformConfig>().GetSecretAsync("mail.password", ct));
        // an empty text clears a secret and a setting that is not required
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Req(HttpMethod.Put, "/api/configure", body: "{\"mail.password\":\"\",\"site.limit\":null}"), ct)).StatusCode);
        var cleared = (await JsonOf(await kit.Client.SendAsync(Req(HttpMethod.Get, "/api/configure"), ct))).GetProperty("values");
        Assert.False(cleared.GetProperty("mail.password").GetProperty("isSet").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("site.limit").ValueKind);
        Assert.Equal("My app", cleared.GetProperty("site.title").GetString());
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'platform.configure'") - 1);   // two changes, two lines; the first named the keys
        Assert.DoesNotContain("THE-SECRET-VALUE-123", string.Join("|", await db.Data.QueryAsync("select coalesce(detail, '') from account_audit", r => r.GetString(0), ct)));
    }

    [Fact]
    public async Task Configure_is_all_or_nothing_and_refuses_a_fixed_an_unknown_and_a_wrong_key()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, configure: b => b.Configuration["TEST_FIXED_SITE"] = "from-the-environment");
        await db.ExecAsync("insert into instance_settings (key, value) values ('site.title', '\"before\"'::jsonb)");
        async Task<HttpResponseMessage> Put(string json) => await kit.Client.SendAsync(Req(HttpMethod.Put, "/api/configure", body: json, language: "en"), ct);
        async Task<JsonElement> Errors(HttpResponseMessage r) { Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); return (await JsonOf(r)).GetProperty("errors"); }

        // one good and one wrong: neither is written
        var errors = await Errors(await Put("{\"site.title\":\"after\",\"site.limit\":99}"));
        Assert.Equal(["site.limit"], errors.EnumerateObject().Select(p => p.Name));
        Assert.Equal("\"before\"", await db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.title'"));
        // a fixed key is refused (and the others in the same change are not written either)
        errors = await Errors(await Put("{\"site.title\":\"after\",\"site.fixed\":\"changed\"}"));
        Assert.Equal(["site.fixed"], errors.EnumerateObject().Select(p => p.Name));
        Assert.Equal("\"before\"", await db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.title'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from instance_settings where key = 'site.fixed'"));
        // an unknown key, a person's setting, the platform's own rows: refused
        errors = await Errors(await Put("{\"nothing\":1,\"items.hideDone\":true,\"platform.secret.mail.password\":\"x\",\"hub.app_key\":\"x\"}"));
        Assert.Equal(["nothing", "items.hideDone", "platform.secret.mail.password", "hub.app_key"], errors.EnumerateObject().Select(p => p.Name));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from instance_settings where key in ('hub.app_key', 'platform.secret.mail.password')"));
        // a required setting is not cleared; the wrong type, an option that is not one, a secret that is no text
        errors = await Errors(await Put("{\"site.title\":\"\"}"));
        Assert.Equal(["site.title"], errors.EnumerateObject().Select(p => p.Name));
        errors = await Errors(await Put("{\"site.limit\":\"seven\",\"site.mode\":\"loud\",\"mail.password\":5,\"site.title\":7}"));
        Assert.Equal(4, errors.EnumerateObject().Count());
        // not JSON, not an object, too large
        Assert.Equal(HttpStatusCode.BadRequest, (await Put("{nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put("[1,2]")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put("{\"site.title\":\"" + new string('a', PlatformConfig.MaxBody) + "\"}")).StatusCode);
        Assert.Equal("\"before\"", await db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.title'"));
        // and a change that is fine goes through, in one piece
        Assert.Equal(HttpStatusCode.OK, (await Put("{\"site.title\":\"after\",\"site.limit\":3,\"mail.password\":\"abc\"}")).StatusCode);
        Assert.Equal("\"after\"", await db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.title'"));
    }

    [Fact]
    public async Task A_setting_that_is_not_the_apps_or_a_secret_that_is_a_plain_setting_stops_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("not.a.setting", new Localized("X"))] }); });
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("site.title", new Localized("X"), "secret")] }); });
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("a", new Localized("X"), "select")] }); });
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("a", new Localized("X"), "colour")] }); });
    }

    [Fact]
    public async Task A_setting_of_the_base_can_never_be_declared_for_the_platform_and_nor_can_a_variable_of_the_platform_or_the_base_be_shown_as_one()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        // registration, the address of the app, the trusted proxies, the zone, the AI and the files belong to the base: the start stops, with the rule there or not
        foreach (var key in new[] { "people.registration", "site.address", "proxy.trusted", "zone", "ai.keepDays", "files.maxMb", "hub.url", "platform.secret.x", "lang" })
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new(key, new Localized("X"))] }, more: o => o with { Registration = new RegistrationOptions() }); });
            Assert.Contains(key, e.Message);
        }
        // the same for a secret that only looks like one of them: a secret may not be a setting of the base either way
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("people.registration", new Localized("X"), "secret")] }, more: o => o with { Registration = new RegistrationOptions() }); });
        // an own setting by the name of one of the base's is no way round it
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("people.registration", new Localized("X"))] }, more: o => o with { Settings = [.. o.Settings, SettingRule.Text("people.registration", SettingScope.Instance, 20)] }); });
        // a variable of the platform or of the base is never a setting's environment (its value would be shown)
        foreach (var env in new[] { "MAT_API_KEY", "MATOS_NOTIFY_TOKEN", "MATAI_KEY", "MAT_FRAME_ANCESTORS", "BASE_SECRET_KEY" })
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAsync(db, platform: new PlatformOptions { Configure = [new("site.title", new Localized("X")) { Env = env }] }); });
        // the app's own settings still start
        await using var fine = await StartAsync(db);
        Assert.Equal(HttpStatusCode.OK, (await fine.Client.SendAsync(Req(HttpMethod.Get, "/api/configure"), TestContext.Current.CancellationToken)).StatusCode);
    }

    // ---- the doors on the one list ----

    [Fact]
    public async Task Every_endpoint_the_platform_maps_is_on_the_one_list_of_doors_and_without_entries_the_settings_doors_are_not()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var with = await StartAsync(db);
        var options = with.App.Services.GetRequiredService<BaseAppOptions>();
        var mapped = with.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => m + " " + e.RoutePattern.RawText)).ToHashSet();
        var listed = RawDoors.Of(options).Select(d => d.Method + " " + d.Path).ToHashSet();
        foreach (var door in new[] { "GET /api", "GET /api/state", "GET /api/state/{key}", "GET /api/connections", "POST /api/actions/{id}", "GET /api/configure", "PUT /api/configure" })
        {
            Assert.Contains(door, mapped);
            Assert.Contains(door, listed);
        }
        Assert.Equal(DoorProof.None, RawDoors.All.Single(d => d.Path == "/api").Proof);
        Assert.All(RawDoors.All.Where(d => d.Path.StartsWith("/api/state") || d.Path is "/api/connections" or "/api/actions/{id}"), d => Assert.Equal(DoorProof.Platform, d.Proof));
        // an own door of the app may not sit on them
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/state", _ => ValueTask.FromResult(true), 10)], RawDoors.ReservedFor(options)));
        Assert.Throws<InvalidOperationException>(() => RawDoors.Check(options with { RawDoors = [new RawDoor("GET", "/api/configure", DoorProof.None)] }));
    }
}
