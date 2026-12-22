using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The contract of the family and the installable frame in the host of 1.0 (step 6a, OPS-04, CONTRACT-01, CONTRACT-02, SEC-08): <c>/api/health</c> and <c>/api/about</c> with exactly the answers of 0.x (the same code answers them), the manifest and
/// the icons, the worker that keeps only the files under the build id and the page without a network, and the one small module that registers it. The mirror of <c>AboutTests</c> and <c>PwaTests</c> against the pages.
/// </summary>
public class ContractPwaTests
{
    private static async Task<JsonElement> JsonOf(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    [Fact]
    public async Task About_describes_the_app_without_a_session_and_holds_nothing_private()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var r = await kit.Client.GetAsync("/api/about", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("public, max-age=300", r.Headers.CacheControl!.ToString());
        var text = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var about = JsonDocument.Parse(text).RootElement;

        // exactly the fields of 0.x and connect (decision 772), nothing else: a new field is a decision
        Assert.Equal(["accentHue", "base", "connect", "contract", "description", "embed", "icon", "id", "name", "roles", "start", "version"], about.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1, about.GetProperty("contract").GetInt32());
        Assert.Equal("startapp", about.GetProperty("id").GetString());
        Assert.Equal("Start App", about.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(about.GetProperty("description").GetProperty("en").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(about.GetProperty("description").GetProperty("de").GetString()));
        Assert.Equal("bookmark", about.GetProperty("icon").GetString());
        Assert.False(about.GetProperty("embed").GetProperty("hub").GetBoolean());
        Assert.Equal("/", about.GetProperty("start").GetString());
        Assert.Equal(["admin", "member", "viewer"], about.GetProperty("roles").EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToArray());
        // the permissions of a role are the app's own business and never leave it
        Assert.DoesNotContain("items.read", text);
        Assert.DoesNotContain("permission", text, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"^\d+\.\d+\.\d+(-[a-z]+\.\d+)?$", about.GetProperty("version").GetString()!);
        Assert.Equal(Repo.Read("VERSION").Trim(), about.GetProperty("base").GetString());
        Assert.DoesNotContain("http", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("localhost", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BASE_", text);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task About_is_limited_per_address_and_health_is_not()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        for (var i = 0; i < 60; i++) Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync("/api/about", TestContext.Current.CancellationToken)).StatusCode);
        var refused = await kit.Client.GetAsync("/api/about", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds is > 0 and <= 60);
        Assert.Equal("too_many", (await JsonOf(refused)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync("/api/health", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Health_tells_ok_degraded_or_down_with_the_contract_version()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var response = await kit.Client.GetAsync("/api/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var ok = await JsonOf(response);
        Assert.Equal(["app", "base", "checks", "contract", "db", "ok", "status", "time", "version"], ok.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("ok", ok.GetProperty("status").GetString());
        Assert.Equal(1, ok.GetProperty("contract").GetInt32());
        Assert.True(ok.GetProperty("ok").GetBoolean());
        Assert.True(ok.GetProperty("db").GetBoolean());
        Assert.Equal("startapp", ok.GetProperty("app").GetString());
        Assert.Equal(Repo.Read("VERSION").Trim(), ok.GetProperty("base").GetString());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", ok.GetProperty("time").GetString());

        // "it works, but something is wrong": still 200, never a reason in the answer
        var state = kit.App.Services.GetRequiredService<HealthState>();
        state.Set("mail", true);
        var r = await kit.Client.GetAsync("/api/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("degraded", JsonDocument.Parse(text).RootElement.GetProperty("status").GetString());
        Assert.DoesNotContain("mail", text);
        state.Set("mail", false);
        Assert.Equal("ok", (await JsonOf(await kit.Client.GetAsync("/api/health", TestContext.Current.CancellationToken))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_is_503_and_down_when_the_database_does_not_answer()
    {
        // an app whose database is not there: it starts (nothing asks the database at the start here) and says so
        var app = StartAppHost.Build([], b =>
        {
            b.Configuration["BASE_DB"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1";
            b.Configuration["BASE_SECRET_KEY"] = TestKeys.Key;
            b.WebHost.UseTestServer();
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var r = await app.GetTestClient().GetAsync("/api/health", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            var body = await JsonOf(r);
            Assert.Equal("down", body.GetProperty("status").GetString());
            Assert.False(body.GetProperty("ok").GetBoolean());
            Assert.False(body.GetProperty("db").GetBoolean());
            Assert.DoesNotContain("127.0.0.1", body.ToString());                          // no address of the database in the answer
        }
        finally { await app.DisposeAsync(); }
    }

    [Fact]
    public async Task The_manifest_and_the_icons_are_made_from_the_options_and_are_anonymous()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var manifest = await kit.Client.GetAsync("/manifest.webmanifest", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType!.MediaType);
        var json = JsonDocument.Parse(await manifest.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        Assert.Equal("Start App", json.GetProperty("name").GetString());
        Assert.Equal("/", json.GetProperty("start_url").GetString());
        Assert.Equal("standalone", json.GetProperty("display").GetString());
        Assert.Contains(json.GetProperty("icons").EnumerateArray(), i => i.GetProperty("purpose").GetString() == "maskable");
        foreach (var icon in new[] { "/icon.svg", "/icon-maskable.svg", "/icon-192.png", "/icon-512.png", "/icon-maskable-512.png", "/apple-touch-icon.png" })
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync(icon, TestContext.Current.CancellationToken)).StatusCode);
        var png = await kit.Client.GetByteArrayAsync("/icon-192.png", TestContext.Current.CancellationToken);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        // the files are checked by their ETag, so an update arrives at once
        var again = new HttpRequestMessage(HttpMethod.Get, "/manifest.webmanifest");
        again.Headers.TryAddWithoutValidation("If-None-Match", manifest.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NotModified, (await kit.Client.SendAsync(again, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task The_worker_keeps_only_the_files_under_the_build_id_and_the_offline_page_and_never_a_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("mia", "member");
        var pageHtml = (await kit.VisitAsync("/", member)).Html;
        var tokensUrl = Regex.Match(pageHtml, "(/a/[0-9a-f]{16}/tokens\\.css)").Groups[1].Value;       // every file has the address of its own bytes
        var kitUrl = Regex.Match(pageHtml, "(/a/[0-9a-f]{16}/kit\\.css)").Groups[1].Value;
        var buttonUrl = Regex.Match(pageHtml, "(/a/[0-9a-f]{16}/c/Button\\.css)").Groups[1].Value;       // the button is part of the core every page links

        var response = await kit.Client.GetAsync("/sw.js", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType!.MediaType);
        var worker = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // the cache is named after the versions and the build id, so a new build starts empty and the old ones are deleted when it takes over
        Assert.Matches($"const CACHE = 'startapp-[^']+-base[^']+-[0-9a-f]{{16}}';", worker);
        Assert.Contains("const FILES = '/a/';", worker);
        Assert.Contains("keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))", worker);
        // what it keeps at its install: the page without a network and the look under the build id, nothing else
        Assert.Contains($"const PRECACHE = ['/offline.html', '{tokensUrl}', '{kitUrl}', '{buttonUrl}'];", worker);
        // it writes to the cache in one place only, in the branch of the files under the build id; a page (a navigation) is asked from the network and answered with the offline page, never kept
        Assert.Single(Regex.Matches(worker, @"\.put\("));
        var filesBranch = worker[worker.IndexOf("if (url.pathname.startsWith(FILES))", StringComparison.Ordinal)..worker.IndexOf("// a page: always from the network", StringComparison.Ordinal)];
        Assert.Contains(".put(", filesBranch);
        var pageBranch = worker[worker.IndexOf("if (req.mode === 'navigate')", StringComparison.Ordinal)..];
        Assert.DoesNotContain(".put(", pageBranch);
        Assert.Contains("caches.match(OFFLINE)", pageBranch);
        // navigation preload (decision 744): turned on when the worker takes over, and a page takes the preloaded answer first, then the network
        Assert.Contains("self.registration.navigationPreload.enable()", worker[worker.IndexOf("addEventListener('activate'", StringComparison.Ordinal)..worker.IndexOf("addEventListener('fetch'", StringComparison.Ordinal)]);
        Assert.Contains("Promise.resolve(e.preloadResponse).then((pre) => pre || fetch(req))", pageBranch);
        Assert.DoesNotContain("caches.match('/')", worker);                      // no kept start page
        Assert.DoesNotMatch(@"isShell|SHELL", worker);                           // none of the 0.x list of kept paths
        Assert.DoesNotContain("/api", worker);
        // a new worker takes over by itself (decision 742): skipWaiting once, at the end of its install, and no message of a page can steer it
        Assert.Single(Regex.Matches(worker, @"skipWaiting\(\)"));
        Assert.Contains(".then(() => self.skipWaiting()));", worker[worker.IndexOf("addEventListener('install'", StringComparison.Ordinal)..worker.IndexOf("addEventListener('activate'", StringComparison.Ordinal)]);
        Assert.DoesNotContain("'skip-waiting'", worker);
        // everything the worker names exists
        foreach (var path in new[] { "/offline.html", tokensUrl, kitUrl, buttonUrl })
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task The_page_without_a_network_is_static_in_both_languages_with_the_look_under_the_build_id()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var response = await kit.Client.GetAsync("/offline.html", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotMatch(@"\sstyle\s*=|\son[a-z]+\s*=", html);
        Assert.Matches("<link rel=\"stylesheet\" href=\"/a/[0-9a-f]{16}/tokens\\.css\">", html);
        Assert.Contains("Keine Verbindung", html);
        Assert.Contains("No connection", html);
        Assert.Contains("<svg", html);                                           // the mark of the app, drawn in place: no further file
        Assert.Contains("Start App", html);
    }

    [Fact]
    public async Task A_signed_in_page_links_the_manifest_and_the_one_module_that_registers_the_worker_and_no_other_page_does()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("mia", "member");

        var html = (await kit.VisitAsync("/items/new", member)).Html;
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\">", html);
        Assert.Contains("<link rel=\"icon\" type=\"image/svg+xml\" href=\"/icon.svg\">", html);
        Assert.Matches("<script type=\"module\" src=\"/a/[0-9a-f]{16}/pwa\\.js\"></script>", html);     // no texts: no "new version" offer (decision 742)
        Assert.DoesNotContain("data-update", html);
        Assert.Equal(7, Regex.Matches(html, "<script").Count);                          // the notifications (Notify.js, SHELL-05),  a dialog page has no script but the kit file (Escape, DIALOG-01), the registration and the report of the device's zone (a person on "as this device")
        Assert.Matches("<script type=\"module\" src=\"/a/[0-9a-f]{16}/c/Zone\\.js\"", html);
        // in German the same: the module carries no words, because it shows nothing
        var german = (await kit.VisitAsync("/items/new", await kit.AddPersonAsync("gerd", "member", "de"), acceptLanguage: null)).Html;
        Assert.Matches("<script type=\"module\" src=\"/a/[0-9a-f]{16}/pwa\\.js\"></script>", german);
        Assert.DoesNotContain("Eine neue Version", german);
        // nobody signed in: the door has none of it
        var door = (await kit.VisitAsync("/sign-in", null)).Html;
        Assert.DoesNotContain("manifest", door);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/kit\.js"")", door);      // the door has no script of its own; the kit's one file (the eye and Copy, 1.3.1) is the only one it may link

        // the module is a plain file under the build id, immutable, and holds no innerHTML
        var src = Regex.Match(html, "src=\"(/a/[0-9a-f]{16}/pwa\\.js)\"").Groups[1].Value;
        var module = await kit.Client.GetAsync(src, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, module.StatusCode);
        Assert.Contains("immutable", module.Headers.CacheControl!.ToString());
        var code = await module.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("register('/sw.js')", code);
        Assert.DoesNotContain("innerHTML", code);
    }

    [Fact]
    public async Task An_app_that_is_not_installable_has_no_manifest_link_and_no_script_on_a_page_without_scripted_parts()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Installable = false });
        var member = await kit.AddPersonAsync("mia", "member");
        var html = (await kit.VisitAsync("/items/new", member)).Html;
        Assert.DoesNotContain("manifest", html);
        Assert.DoesNotContain("pwa.js", html);
        Assert.Equal(["c/DatePicker.js", "c/DialogHost.js", "c/Dock.js", "c/Notify.js", "c/Zone.js", "kit.js"], Regex.Matches(html, "<script type=\"module\" src=\"/a/[0-9a-f]{16}/([^\"]+)\"").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray());          // only the report of the device's zone
        Assert.Equal(6, Regex.Matches(html, "<script").Count);
    }
}
