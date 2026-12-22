using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Desk;
using StartApp;
using Microsoft.AspNetCore.Builder;

namespace Base.Tests;

/// <summary>
/// The places of an app as windows of its desk (decisions 502 and 503; the owner's patterns D2 and D3): a visit from the address bar to a place of an app that opted in leads to the desk with that window open, a page in a frame is served and
/// may be framed by its own origin only, the desk itself is never framed, and <c>?open=</c> takes a path of this server and nothing else.
/// </summary>
public class DeskPlacesTests
{
    private static readonly AppEntry[] Apps = [new("home", "Home", "/icon.svg", "/probe-places"), new("files", "Files", "/icon.svg", "https://files.example.com/")];

    [Page("/probe-places", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class PlacesProbePage : Page
    {
        private string? _open;
        public override ValueTask Load(PageContext c) { _open = c.Query("open"); return ValueTask.CompletedTask; }
        public override void Define(PageBody page) =>
            page.Title("settings.title").Desktop(new DeskFrame(DeskState.Empty, Apps, "/probe-places") { Places = Apps[0], Open = _open });
    }

    private static Task<StartAppKit> Start(TestDb db, bool ownPlaces) => StartAppKit.StartAsync(db,
        options: o => o with { Desk = new DeskOptions { OwnPlaces = ownPlaces }, Connect = StartAppHost.ConnectDemo },
        map: app => app.MapPages(t => t == typeof(PlacesProbePage), typeof(DeskPlacesTests).Assembly));

    private static HttpRequestMessage Get(StartAppKit kit, string path, string? token, string? dest)
    {
        var r = kit.Get(path, token);
        if (dest is not null) r.Headers.Add("Sec-Fetch-Dest", dest);
        return r;
    }

    private static string Csp(HttpResponseMessage r) => r.Headers.GetValues("Content-Security-Policy").Single();

    [Fact]
    public async Task A_visit_to_a_place_leads_to_the_desk_with_that_window_a_frame_gets_the_page_and_the_doors_are_left_alone()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await Start(db, ownPlaces: true);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        // the address bar: to the desk, the place in ?open= (a path of this server)
        var visit = await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, "document"), ct);
        Assert.Equal(HttpStatusCode.SeeOther, visit.StatusCode);
        Assert.Equal("/probe-places?open=%2Fbase%2Fcatalog", visit.Headers.Location!.OriginalString);
        // with its query
        Assert.Equal("/probe-places?open=%2Fbase%2Fcatalog%3Fx%3D1", (await kit.Client.SendAsync(Get(kit, "/base/catalog?x=1", person.Token, "document"), ct)).Headers.Location!.OriginalString);

        // a frame (the window itself), a fetch, a request without the header and a visit that asks to stay: the page
        foreach (var dest in new[] { "iframe", "empty", null })
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, dest), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/base/catalog?nodesk=1", person.Token, "document"), ct)).StatusCode);

        // the place may be framed by its own origin and nobody else; no loop: the desk itself is served, and never framed
        var framed = await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, "iframe"), ct);
        Assert.Contains("frame-ancestors 'self'", Csp(framed));
        Assert.DoesNotContain("frame-ancestors 'none'", Csp(framed));
        var desk = await kit.Client.SendAsync(Get(kit, "/probe-places", person.Token, "document"), ct);
        Assert.Equal(HttpStatusCode.OK, desk.StatusCode);
        Assert.Contains("frame-ancestors 'none'", Csp(desk));
        Assert.Matches("frame-src 'self'", Csp(desk));                       // its own places are framed by the desk

        // the sign-in page and a person who is not signed in are never led to the desk
        var door = await kit.Client.SendAsync(Get(kit, "/sign-in", null, "document"), ct);
        Assert.NotEqual("/probe-places", door.Headers.Location?.OriginalString.Split('?')[0]);
        var anon = await kit.Client.SendAsync(Get(kit, "/base/catalog", null, "document"), ct);
        Assert.StartsWith("/sign-in", anon.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Open_takes_only_a_path_of_this_server_that_is_not_the_desk_itself()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await Start(db, ownPlaces: true);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        async Task<string> Desk(string query) => await StartAppKit.Html(await kit.Client.SendAsync(Get(kit, "/probe-places" + query, person.Token, "document"), ct));
        Assert.Contains("data-places=\"home\"", await Desk(""));
        Assert.DoesNotMatch("<b-desk[^>]*data-open=", await Desk(""));
        Assert.Matches("<b-desk[^>]*data-open=\"/base/catalog\"", await Desk("?open=%2Fbase%2Fcatalog"));
        foreach (var bad in new[] { "https%3A%2F%2Fevil.example%2F", "%2F%2Fevil.example%2Fx", "%2F%5Cevil.example", "javascript%3Aalert(1)", "%2Fprobe-places", "%2Fapi%2Fdesk", "%2Fsign-in", "x", "%2Fa%0Ab" })
            Assert.DoesNotMatch("<b-desk[^>]*data-open=", await Desk("?open=" + bad));
    }

    [Fact]
    public async Task An_app_that_did_not_opt_in_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await Start(db, ownPlaces: false);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var visit = await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, "document"), ct);
        Assert.Equal(HttpStatusCode.OK, visit.StatusCode);
        Assert.Contains("frame-ancestors 'none'", Csp(visit));
        var desk = await StartAppKit.Html(await kit.Client.SendAsync(Get(kit, "/probe-places?open=%2Fbase%2Fcatalog", person.Token, "document"), ct));
        Assert.DoesNotContain("data-places", desk);
        Assert.DoesNotMatch("<b-desk[^>]*data-open=\"/", desk);
    }

    [Theory]
    [InlineData("/hosts", "/hosts")]
    [InlineData("/hosts?id=3#x", "/hosts?id=3#x")]
    [InlineData("//evil.example", null)]
    [InlineData("https://evil.example/", null)]
    [InlineData("/", "/")]
    [InlineData("/desk", null)]
    [InlineData("/desk/", null)]
    [InlineData("/desk?x=1", null)]
    [InlineData("/sign-in", null)]
    [InlineData("/sign-in?next=/x", null)]
    [InlineData("/api/live", null)]
    [InlineData("/oidc/authorize", null)]
    [InlineData("/%73ign-out", null)]
    [InlineData("/%61pi/x", null)]
    [InlineData("/Desk", null)]
    [InlineData("/API/x", null)]
    [InlineData("/a%2F%2Fb", null)]
    [InlineData("/a%5Cb", null)]
    [InlineData("/a%00b", null)]
    [InlineData("/connections", "/connections")]
    [InlineData("/sign-in-help", "/sign-in-help")]
    [InlineData("/connect", null)]
    [InlineData("/connect/x", null)]
    [InlineData("/apis", "/apis")]
    [InlineData("/x/%2e%2e/sign-out", null)]
    [InlineData("/x/%2E%2E/sign-out", null)]
    [InlineData("/x/../sign-out", null)]
    [InlineData("/x/./../api/y", null)]
    [InlineData("/x/../../api", null)]
    [InlineData("/x/y/../../desk", null)]
    [InlineData("/x/./y", "/x/./y")]
    [InlineData("/x/y/../z", "/x/y/../z")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_open_path_rules(string? given, string? expected) => Assert.Equal(expected, DeskPlaces.OpenPath(given, "/desk"));

    [Fact]
    public void A_deep_link_carries_the_place_escaped_and_never_a_path_that_is_too_long()
    {
        Assert.Equal("/?open=%2Fhosts%3Fa%3Db%26c%3Dd", DeskPlaces.DeepLink("/", "/hosts?a=b&c=d"));
        Assert.Null(DeskPlaces.DeepLink("/", "/" + new string('a', 1100)));
        Assert.Null(DeskPlaces.DeepLink("/", "/"));      // the desk itself
    }

    [Fact]
    public async Task A_visit_that_is_marked_nodesk_is_not_led_to_the_desk_and_a_redirect_varies_by_the_destination()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await Start(db, ownPlaces: true);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var led = await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, "document"), ct);
        Assert.Equal(HttpStatusCode.SeeOther, led.StatusCode);
        Assert.Contains("Sec-Fetch-Dest", string.Join(",", led.Headers.Vary));
        var alone = await kit.Client.SendAsync(Get(kit, "/base/catalog?nodesk=1", person.Token, "document"), ct);
        Assert.Equal(HttpStatusCode.OK, alone.StatusCode);
        Assert.False(DeskPlaces.IsTopLevelVisit(new Microsoft.AspNetCore.Http.DefaultHttpContext { Request = { Method = "GET", QueryString = new("?x=1&nodesk=1") } }.Request));
    }

    [Fact]
    public async Task A_page_in_a_window_of_its_own_desk_has_no_navigation_of_places_and_in_a_tab_it_has_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ct = TestContext.Current.CancellationToken;
        await using var kit = await Start(db, ownPlaces: true);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var framed = Get(kit, "/base/catalog", person.Token, "iframe");
        framed.Headers.Add("Sec-Fetch-Site", "same-origin");
        var html = await (await kit.Client.SendAsync(framed, ct)).Content.ReadAsStringAsync(ct);
        Assert.Contains("class=\"shell in-desk", html);
        foreach (var gone in new[] { "class=\"side\"", "class=\"pill\"><nav class=\"shell-tabs\"" }) Assert.DoesNotContain(gone, html);
        // another origin's frame, and a tab: the navigation stays
        var other = Get(kit, "/base/catalog", person.Token, "iframe");
        other.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Contains("class=\"pill\"><nav class=\"shell-tabs\"", await (await kit.Client.SendAsync(other, ct)).Content.ReadAsStringAsync(ct));
        Assert.Contains("class=\"side\"", await (await kit.Client.SendAsync(Get(kit, "/base/catalog", person.Token, null), ct)).Content.ReadAsStringAsync(ct));
    }
}
