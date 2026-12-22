using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Base.Web.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The windows of the desktop (2.0, decision 390 and 391, SEC-02, SHELL-03): the frame policy of a Desktop page (<c>frame-src</c> is exactly the list of app origins the host holds, never anything a request says), the apps that cannot be framed
/// (a normal link in a new tab, the script only upgrades the known ones), the device mark (a cookie the base sets) and the layout of the windows PER DEVICE (the value of <c>desk.windows</c> is a list of the layouts of the devices, each with its device mark, the one written to last at the end (jsonb keeps no order of keys, so it is a list)).
/// </summary>
public class DeskWindowsTests
{
    private const string A = "AAAAAAAAAAAAAAAAAAAAAA", B = "BBBBBBBBBBBBBBBBBBBBBB";
    private const string Win = "{\"app\":\"files\",\"href\":\"https://files.example.com/\",\"x\":0.1,\"y\":0.2,\"w\":0.5,\"h\":0.6,\"state\":\"normal\"}";

    private static readonly AppEntry[] Apps =
    [
        new("files", "Files", "/icon.svg", "https://files.example.com/"), new("notes", "Notes", "/icon.svg", "https://notes.example.com/app"),
        new("other", "Other", "/icon.svg", "https://other.example.com/"), new("local", "Local", "/icon.svg", "/base/catalog"),
    ];

    [Page("/probe-frames", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class FramesProbePage(ReadDesk read, DeskFrames frames) : Page
    {
        private DeskState _state = DeskState.Empty;

        public override async ValueTask Load(PageContext c) { var r = await c.Run(read, new None()); if (r.Ok) _state = r.Value; }

        public override void Define(PageBody page)
        {
            var state = _state with { Pinned = ["files", "other", "local"] };
            var windows = state.Windows.Select(w => new DeskWin(Apps.First(a => a.Id == w.App), w, new Text(w.App))).ToList();
            page.Title("settings.title").Desktop(new DeskFrame(state, Apps, "/probe-frames") { Frames = frames.Origins(), Windows = windows, SaveTo = "/api/desk" });
        }
    }

    private static readonly string[] Origins =
    [
        "https://files.example.com", "https://notes.example.com", "http://localhost:3000",
        "http://files.example.com",                // http for another host: dropped
        "https://x.example.com/path",              // a path: not an origin
        "https" + "://user:pw@x.example.com",      // a user: dropped
        "javascript:alert(1)", "https://a.example.com; script-src *", "https" + "://a b.example.com", "", "*", "'self'", "https://files.example.com",
    ];

    private static Task<StartAppKit> StartAsync(TestDb db, bool https = false, Func<IReadOnlyList<string>>? origins = null) => StartAppKit.StartAsync(db, https,
        options: o => o with { Desk = new DeskOptions { AppOrigins = origins ?? (() => Origins) }, Connect = StartAppHost.ConnectDemo },
        map: app => app.MapPages(t => t == typeof(FramesProbePage), typeof(DeskWindowsTests).Assembly));

    private static string[] FrameSrc(HttpResponseMessage r)
    {
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        var m = Regex.Match(csp, "(?:^|; )frame-src ([^;]*)");
        return m.Success ? m.Groups[1].Value.Split(' ') : [];
    }

    private static string WithoutTemplates(string html) => Regex.Replace(html, "<template.*?</template>", "", RegexOptions.Singleline);

    private static HttpRequestMessage Layout(StartAppKit kit, TestPerson who, string? device, string windowsJson)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/desk") { Content = new StringContent("{\"kind\":\"windows\",\"windows\":" + windowsJson + "}", Encoding.UTF8, "application/json") };
        r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token + (device is null ? "" : "; startapp_dev=" + device));
        r.Headers.Add("Origin", kit.Origin);
        r.Headers.Add("X-Base", "1");
        return r;
    }

    private static async Task<string> Seen(StartAppKit kit, TestPerson who, string? device) =>
        WithoutTemplates(await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/probe-frames", who.Token, extraCookie: device is null ? null : "startapp_dev=" + device), TestContext.Current.CancellationToken)));

    // ---- the frame policy ----

    [Fact]
    public async Task A_desktop_page_frames_exactly_the_origins_the_host_holds_and_no_other_page_frames_anything_new()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var desk = await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token), ct);
        Assert.Equal(HttpStatusCode.OK, desk.StatusCode);
        // https only (http only for this machine), origin form only; what is not an origin is dropped, a repeated one stays once, order kept
        Assert.Equal(["https://files.example.com", "https://notes.example.com", "http://localhost:3000"], FrameSrc(desk));
        var csp = desk.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);            // the page itself is still never framed

        // a page that is no desktop keeps what it had: no frame-src at all
        var other = await kit.Client.SendAsync(kit.Get("/", person.Token), ct);
        Assert.Empty(FrameSrc(other));
        Assert.DoesNotContain("frame-src", other.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Empty(FrameSrc(await kit.Client.SendAsync(kit.Get("/base/catalog", person.Token), ct)));
    }

    [Fact]
    public async Task The_desk_page_lets_its_popups_keep_their_opener_and_every_other_page_keeps_same_origin()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        string Coop(HttpResponseMessage r) => r.Headers.GetValues("Cross-Origin-Opener-Policy").Single();
        Assert.Equal("same-origin-allow-popups", Coop(await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token), ct)));
        Assert.Equal("same-origin", Coop(await kit.Client.SendAsync(kit.Get("/", person.Token), ct)));
        Assert.Equal("same-origin", Coop(await kit.Client.SendAsync(kit.Get("/sign-in"), ct)));
    }

    [Fact]
    public async Task A_desktop_of_a_sign_in_centre_also_frames_its_own_origin_and_one_that_is_not_never_does()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        string[] app = ["https://app.example"];

        // the host says it is the sign-in centre (decision 464): 'self' first, then the app origins; the page itself is still never framed
        await using (var kit = await StartAppKit.StartAsync(db, false,
            options: o => o with { Desk = new DeskOptions { AppOrigins = () => app, FramesOwnSignIn = true }, Connect = StartAppHost.ConnectDemo },
            map: a => a.MapPages(t => t == typeof(FramesProbePage), typeof(DeskWindowsTests).Assembly)))
        {
            var who = await kit.AddPersonAsync("Test Person", "member", "en");
            var desk = await kit.Client.SendAsync(kit.Get("/probe-frames", who.Token), ct);
            Assert.Equal(["'self'", "https://app.example"], FrameSrc(desk));
            Assert.Contains("frame-ancestors 'none'", desk.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Empty(FrameSrc(await kit.Client.SendAsync(kit.Get("/", who.Token), ct)));     // no other page frames anything
        }

        // without it, and with no widget of its own: only the app origin, or 'none' with no origin
        await using (var kit = await StartAsync(db, origins: () => app))
        {
            var who = await kit.AddPersonAsync("Second Person", "member", "en");
            Assert.Equal(["https://app.example"], FrameSrc(await kit.Client.SendAsync(kit.Get("/probe-frames", who.Token), ct)));
        }
        await using (var kit = await StartAsync(db, origins: () => []))
        {
            var who = await kit.AddPersonAsync("Third Person", "member", "en");
            Assert.Equal(["'none'"], FrameSrc(await kit.Client.SendAsync(kit.Get("/probe-frames", who.Token), ct)));
        }
    }

    [Fact]
    public async Task A_request_can_not_add_an_origin_to_the_frame_policy()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, origins: () => ["https://files.example.com"]);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var req = kit.Get("/probe-frames?frame-src=https://evil.example.com&origin=https://evil.example.com&q=https://evil.example.com", person.Token, extraCookie: "frames=https://evil.example.com");
        req.Headers.Add("X-Frame-Src", "https://evil.example.com");
        req.Headers.Add("Referer", "https://evil.example.com/");
        req.Headers.Add("Origin", "https://evil.example.com");
        var response = await kit.Client.SendAsync(req, ct);
        Assert.Equal(["https://files.example.com"], FrameSrc(response));
        Assert.DoesNotContain("evil", response.Headers.GetValues("Content-Security-Policy").Single());

        // a form post to the page comes back with the same policy
        var post = await kit.Client.SendAsync(kit.Post("/probe-frames", person, person.FormToken, [new("kind", "dock"), new("value", "left"), new("frame-src", "https://evil.example.com")]), ct);
        Assert.DoesNotContain("evil", string.Join(" ", post.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value))));

        // a host with no known app: the desktop frames nothing
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        await using var none = await StartAsync(db2, origins: () => []);
        var p2 = await none.AddPersonAsync("Test Two", "member", "en");
        Assert.Equal(["'none'"], FrameSrc(await none.Client.SendAsync(none.Get("/probe-frames", p2.Token), ct)));
    }

    [Theory]
    [InlineData("https://files.example.com", "https://files.example.com")]
    [InlineData("HTTPS://Files.Example.COM", "https://files.example.com")]
    [InlineData("https://files.example.com:8443", "https://files.example.com:8443")]
    [InlineData("https://files.example.com:443", "https://files.example.com")]
    [InlineData("http://localhost", "http://localhost")]
    [InlineData("http://localhost:3000", "http://localhost:3000")]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080")]
    [InlineData("http://files.example.com", null)]
    [InlineData("http" + "://192.0.2.7", null)]
    [InlineData("https://files.example.com/", null)]
    [InlineData("https://files.example.com/x", null)]
    [InlineData("https://files.example.com?x=1", null)]
    [InlineData("https://files.example.com#x", null)]
    [InlineData("https" + "://u%40files.example.com", null)]
    [InlineData("//files.example.com", null)]
    [InlineData("ftp://files.example.com", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://a.example.com; script-src *", null)]
    [InlineData("https" + "://a b.example.com", null)]
    [InlineData("*", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_origin_is_https_or_http_on_this_machine_in_origin_form_and_nothing_else(string? given, string? expected) =>
        Assert.Equal(expected, DeskFrames.Normalize(given));

    [Fact]
    public void The_origin_of_an_address_is_found_for_every_app_and_the_list_is_capped()
    {
        Assert.Equal("https://notes.example.com", DeskFrames.OriginOf("https://notes.example.com/app?x=1"));
        Assert.Null(DeskFrames.OriginOf("/base/catalog"));
        Assert.Null(DeskFrames.OriginOf("javascript:alert(1)"));
        Assert.Null(DeskFrames.OriginOf("http://notes.example.com/"));
        var many = new DeskFrames(() => Enumerable.Range(0, 200).Select(i => $"https" + $"://app{i}.example.com").ToList());
        Assert.Equal(DeskFrames.MaxOrigins, many.Origins().Count);
        Assert.Empty(new DeskFrames(null).Origins());
    }

    [Fact]
    public async Task An_app_that_cannot_be_framed_is_a_link_in_a_new_tab_and_only_the_known_ones_are_marked_for_a_window()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var html = await Seen(kit, person, null);
        var dock = Regex.Match(html, "class=\"d-dock .*?data-open", RegexOptions.Singleline).Value;

        string Link(string name) => Regex.Match(dock, "<a class=\"d-dk\"[^>]*aria-label=\"" + name + "\"[^>]*>").Value;
        var files = Link("Files");
        Assert.Contains("data-frame", files);                                   // in the list: the script may open it in a window
        Assert.Contains("href=\"https://files.example.com/\"", files);          // and without script it is a link
        Assert.Contains("target=\"_blank\"", files);
        var other = Link("Other");
        Assert.NotEmpty(other);
        Assert.DoesNotContain("data-frame", other);                              // not in the list: a link in a new tab, always
        Assert.Contains("target=\"_blank\"", other);
        Assert.Contains("rel=\"noopener noreferrer\"", other);
        var local = Link("Local");
        Assert.DoesNotContain("data-frame", local);                              // a page of this server is never framed
        Assert.DoesNotContain("target=", local);

        // the same in the start popover's tiles
        Assert.Matches("<a class=\"tl\"[^>]*data-frame[^>]*>(?:(?!</a>).)*Files", Regex.Match(html, "id=\"d-start\".*", RegexOptions.Singleline).Value.Replace("\n", " "));
        Assert.DoesNotMatch("<a class=\"tl\"[^>]*data-frame[^>]*href=\"https:" + "//other", html);
        Assert.Contains("<b-desk", html);
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/Desk\.js""", html);
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.Contains("data-save=\"/api/desk\"", html);
    }

    [Fact]
    public void The_script_of_the_windows_is_a_custom_element_that_writes_no_markup_from_text()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "DeskFrame", "Desk.js");
        Assert.Contains("customElements.define('b-desk'", script);
        foreach (var part in new[] { "pointerdown", "pointermove", "data-frame", "X-Base", "/api/desk", "min", "max", "left", "right", "Escape", "ArrowLeft", "ArrowRight" }) Assert.Contains(part, script);
        foreach (var bad in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function" }) Assert.DoesNotContain(bad, script);        // SEC-05
    }

    // ---- the device mark ----

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA", true)]
    [InlineData("abcDEF0123456789_-abcd", true)]
    [InlineData("short", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAA", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA=", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAA\"A", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_device_mark_is_22_characters_of_base64_url(string? mark, bool ok)
    {
        Assert.Equal(ok, DeviceMark.IsValid(mark));
        Assert.True(DeviceMark.IsValid(DeviceMark.New()));
        Assert.NotEqual(DeviceMark.New(), DeviceMark.New());
    }

    [Fact]
    public async Task The_first_desktop_page_sets_the_device_mark_once_and_nothing_else_does()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var first = await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token), ct);
        var (mark, header) = StartAppKit.SetCookie(first, "startapp_dev");
        Assert.True(DeviceMark.IsValid(mark), header);
        Assert.Contains("httponly", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; secure", header, StringComparison.OrdinalIgnoreCase);       // plain http on this machine
        Assert.Matches("max-age=\\d{8}", header);                                              // long-lived

        // with a good mark the page leaves it alone; a mark of a wrong shape is replaced, never used
        Assert.Null(StartAppKit.SetCookie(await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token, extraCookie: "startapp_dev=" + mark), ct), "startapp_dev").Value);
        Assert.True(DeviceMark.IsValid(StartAppKit.SetCookie(await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token, extraCookie: "startapp_dev=%3Cscript%3E"), ct), "startapp_dev").Value));
        // a page that is no desktop does not set it
        Assert.Null(StartAppKit.SetCookie(await kit.Client.SendAsync(kit.Get("/", person.Token), ct), "startapp_dev").Value);
    }

    [Fact]
    public async Task Over_https_the_device_mark_is_secure_and_pinned_to_the_host()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, https: true);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var response = await kit.Client.SendAsync(kit.Get("/probe-frames", person.Token, StartAppKit.SecureCookie), TestContext.Current.CancellationToken);
        var (mark, header) = StartAppKit.SetCookie(response, "__Host-startapp_dev");
        Assert.True(DeviceMark.IsValid(mark), header);
        Assert.Contains("secure", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
    }

    // ---- the layout per device ----

    [Fact]
    public async Task The_layout_of_the_windows_is_kept_per_device_and_one_device_never_sees_or_changes_another()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Layout(kit, ann, A, "[" + Win + "]"), ct)).StatusCode);
        Assert.Contains("aria-label=\"Files\"", await Seen(kit, ann, A));
        Assert.DoesNotContain("class=\"d-win", await Seen(kit, ann, B));              // the same person on another device: nothing
        Assert.DoesNotContain("class=\"d-win", await Seen(kit, ann, null));            // and with no mark at all

        var two = "[" + Win.Replace("files", "notes").Replace("https://notes.example.com/", "https://notes.example.com/app") + ",\n" + Win.Replace("\"normal\"", "\"left\"") + "]";
        Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Layout(kit, ann, B, two), ct)).StatusCode);
        var b = await Seen(kit, ann, B);
        Assert.Equal(2, Regex.Matches(b, "<section class=\"d-win").Count);
        Assert.Contains("st-left", b);
        var a = await Seen(kit, ann, A);
        Assert.Single(Regex.Matches(a, "<section class=\"d-win"));              // device A did not move
        Assert.DoesNotContain("st-left", a);

        // one setting of the person, a map of the devices; the other keys of the desk are the person's, not the device's
        var stored = JsonDocument.Parse(await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'desk.windows'", ann.Id)!).RootElement;
        Assert.Equal([A, B], stored.EnumerateArray().Select(e => e.GetProperty("device").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(1, stored.EnumerateArray().Single(e => e.GetProperty("device").GetString() == A).GetProperty("windows").GetArrayLength());
        Assert.Equal(2, stored.EnumerateArray().Single(e => e.GetProperty("device").GetString() == B).GetProperty("windows").GetArrayLength());

        // another person's device mark is just a mark: they see their own desk
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        Assert.DoesNotContain("class=\"d-win", await Seen(kit, bob, A));

        // no device mark, no layout to write (a 400, nothing changes); a mark of a wrong shape is no mark
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Layout(kit, ann, null, "[]"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Layout(kit, ann, "not-a-mark", "[]"), ct)).StatusCode);
        Assert.Single(Regex.Matches(await Seen(kit, ann, A), "<section class=\"d-win"));
        // an empty layout is written as empty for that device only
        Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Layout(kit, ann, A, "[]"), ct)).StatusCode);
        Assert.DoesNotContain("class=\"d-win", await Seen(kit, ann, A));
        Assert.Equal(2, Regex.Matches(await Seen(kit, ann, B), "<section class=\"d-win").Count);
    }

    [Fact]
    public async Task At_most_eight_devices_are_kept_and_the_one_not_written_for_longest_is_dropped()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        string Mark(int i) => ((char)('a' + i)).ToString().PadRight(22, 'x');
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Layout(kit, ann, Mark(i), "[" + Win + "]"), ct)).StatusCode);
        // device 0 writes again: it is the newest now, device 2 is the oldest
        Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Layout(kit, ann, Mark(0), "[]"), ct)).StatusCode);
        var stored = JsonDocument.Parse(await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'desk.windows'", ann.Id)!).RootElement;
        var keys = stored.EnumerateArray().Select(e => e.GetProperty("device").GetString()!).ToArray();
        Assert.Equal(DeskRules.MaxDevices, keys.Length);
        Assert.Equal(8, keys.Length);
        Assert.DoesNotContain(Mark(1), keys);
        Assert.DoesNotContain(Mark(2), keys);
        Assert.Equal(Mark(0), keys[^1]);
        Assert.Equal(Mark(9), keys[^2]);
    }

    // ---- the value ----

    private static string? Normalize(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return DeskRules.All.Single(r => r.Key == "desk.windows").Normalize(doc.RootElement.Clone());
    }

    private static string Entry(string device, string windows) => "{\"device\":\"" + device + "\",\"windows\":" + windows + "}";

    [Fact]
    public void The_windows_value_is_a_list_of_device_layouts_that_is_normalised_and_capped()
    {
        Assert.Equal("[" + Entry(A, "[" + Win + "]") + "]", Normalize("[" + Entry(A, "[" + Win + "]") + "]"));
        Assert.Equal("[" + Entry(A, "[]") + "]", Normalize("[" + Entry(A, "[]") + "]"));
        Assert.Equal("[]", Normalize("[]"));
        Assert.Null(Normalize("[" + Win + "]"));                                                        // the flat layout of 2.0.0-dev.8 is no value any more
        Assert.Null(Normalize("\"x\""));
        Assert.Null(Normalize("{}"));
        Assert.Null(Normalize("[" + Entry("short", "[]") + "]"));                                       // a device is a device mark
        Assert.Null(Normalize("[" + Entry(A, "{}") + "]"));
        Assert.Null(Normalize("[{\"device\":\"" + A + "\"}]"));
        Assert.Null(Normalize("[" + Entry(A, "[" + Win.Replace("https://files.example.com/", "javascript:alert(1)") + "]") + "]"));
        Assert.Null(Normalize("[" + Entry(A, "[" + Win.Replace("normal", "fullscreen") + "]") + "]"));
        Assert.Null(Normalize("[" + Entry(A, "[" + Win.Replace("\"w\":0.5", "\"w\":\"wide\"") + "]") + "]"));
        // a layout holds at most 20 windows
        Assert.NotNull(Normalize("[" + Entry(A, "[" + string.Join(",", Enumerable.Repeat(Win, 20)) + "]") + "]"));
        Assert.Null(Normalize("[" + Entry(A, "[" + string.Join(",", Enumerable.Repeat(Win, 21)) + "]") + "]"));
        // numbers are clamped into the work area, not refused
        var clamped = Normalize("[" + Entry(A, "[" + Win.Replace("\"x\":0.1", "\"x\":1.5").Replace("\"y\":0.2", "\"y\":-3").Replace("\"w\":0.5", "\"w\":9") + "]") + "]")!;
        Assert.Contains("\"x\":1,", clamped);
        Assert.Contains("\"y\":0,", clamped);
        Assert.Contains("\"w\":1,", clamped);
        // more than eight devices: the first (oldest) are dropped, the order of the rest kept
        string Mark(int i) => ((char)('a' + i)).ToString().PadRight(22, 'x');
        var ten = "[" + string.Join(",", Enumerable.Range(0, 10).Select(i => Entry(Mark(i), "[]"))) + "]";
        using var kept = JsonDocument.Parse(Normalize(ten)!);
        Assert.Equal(Enumerable.Range(2, 8).Select(Mark), kept.RootElement.EnumerateArray().Select(e => e.GetProperty("device").GetString()));
        // a device twice is no list of layouts
        Assert.Null(Normalize("[" + Entry(A, "[]") + "," + Entry(A, "[]") + "]"));
    }
}
