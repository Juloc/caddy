using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Microsoft.AspNetCore.Builder;
using StartApp;

namespace Base.Tests;

/// <summary>
/// Widget tiles (2.0, slice 13, decision 402, SHELL-04): three fixed sizes, a widget is a part of its app that fills exactly its tile, another app's widget is shown in a frame of the exact tile size (never as foreign markup in the desk),
/// and the person adds, resizes, reorders and removes them by forms without script and by dragging.
/// </summary>
public class DeskWidgetsTests
{
    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    [Part("/widgets/probe", Permissions.Session)]
    public sealed class ProbeWidget : Widget
    {
        protected override IComponent Content(string size) => new El(Tag.Div, new El(Tag.B, new Text("7")), new El(Tag.Span, new Text("size " + size))).Class("d-big");
    }

    private static readonly WidgetEntry[] Catalog =
    [
        new("probe", "Probe", "own", "Tasks", ["1x1", "2x1", "2x2"], "/widgets/probe"),
        new("calendar", "Calendar", "dates", "Dates", ["1x1", "2x1"], "https://calendar.example.com/widgets/dates"),
        new("notes", "Notes", "recent", "Recent notes", ["2x1", "2x2"], "https://notes.example.com/widgets/recent"),
    ];

    [Page("/probe-widgets", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class WidgetProbePage(ReadDesk read, ChangeDesk change) : Page
    {
        private DeskState _state = DeskState.Empty;
        private bool _open;

        public override async ValueTask Load(PageContext c) { var r = await c.Run(read, new None()); if (r.Ok) _state = r.Value; _open = c.Query("widgets") == "1"; }

        public override async ValueTask<PageResult> Post(PageContext c, FormData form)
        {
            await c.Run(change, DeskChange.FromForm(form));
            return PageResult.Redirect("/probe-widgets");
        }

        public override void Define(PageBody page) => page.Title("settings.title").Desktop(new DeskFrame(_state, [new("todo", "Todo", "/icon.svg", "/probe-widgets")], "/probe-widgets")
        {
            SaveTo = "/api/desk", WidgetCatalog = Catalog, WidgetsOpen = _open, Frames = ["https://calendar.example.com"],
        });
    }

    private static Task<StartAppKit> StartAsync(TestDb db, Func<BaseAppOptions, BaseAppOptions>? more = null) => StartAppKit.StartAsync(db,
        options: o => (more ?? (x => x))(o with { Desk = new DeskOptions(), Connect = StartAppHost.ConnectDemo }),
        map: app => app.MapPages(t => t == typeof(WidgetProbePage) || t == typeof(ProbeWidget), typeof(DeskWidgetsTests).Assembly));

    private static async Task<HttpStatusCode> Json(StartAppKit kit, TestPerson who, string json)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/desk") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token + "; startapp_dev=" + Device);
        r.Headers.Add("Origin", kit.Origin);
        r.Headers.Add("X-Base", "1");
        return (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).StatusCode;
    }

    private static async Task<HttpStatusCode> Form(StartAppKit kit, TestPerson who, params (string, string)[] fields) =>
        (await kit.Client.SendAsync(kit.Post("/probe-widgets", who, who.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))), TestContext.Current.CancellationToken)).StatusCode;

    private static async Task<string> Stored(StartAppKit kit, TestPerson who) =>
        string.Join(",", JsonDocument.Parse(await kit.Db.ScalarAsync<string?>("select coalesce(max(value::text), '[]') from user_settings where user_id = $1 and key = 'desk.widgets'", who.Id) ?? "[]")
            .RootElement.EnumerateArray().Select(e => e.GetProperty("app").GetString() + "/" + e.GetProperty("widget").GetString() + ":" + e.GetProperty("size").GetString()));

    // a browser asks for HTML: a part answers its small page then (the frame of a desk is a browser), not the fragment a loader gets
    private static async Task<HttpResponseMessage> Get(StartAppKit kit, TestPerson who, string url)
    {
        var request = kit.Get(url, who.Token, extraCookie: "startapp_dev=" + Device);
        request.Headers.Add("Accept", "text/html");
        return await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // ---- the data ----

    [Fact]
    public async Task A_widget_is_added_resized_in_place_moved_and_removed_by_forms_and_by_the_script_and_the_cap_holds()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var p = await kit.AddPersonAsync("Test Person", "member", "en");

        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"probe\",\"widget\":\"own\",\"size\":\"1x1\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"calendar\",\"widget\":\"dates\",\"size\":\"2x1\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"notes\",\"widget\":\"recent\",\"size\":\"2x2\"}"));
        Assert.Equal("probe/own:1x1,calendar/dates:2x1,notes/recent:2x2", await Stored(kit, p));
        // a new size of a widget that is there keeps its place (it used to go to the end)
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"probe\",\"widget\":\"own\",\"size\":\"2x1\"}"));
        Assert.Equal("probe/own:2x1,calendar/dates:2x1,notes/recent:2x2", await Stored(kit, p));
        // later and earlier: one step, at the ends nothing happens
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget_move\",\"value\":\"probe\",\"widget\":\"own\",\"name\":\"later\"}"));
        Assert.Equal("calendar/dates:2x1,probe/own:2x1,notes/recent:2x2", await Stored(kit, p));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widget_move\",\"value\":\"calendar\",\"widget\":\"dates\",\"name\":\"earlier\"}"));
        Assert.Equal("calendar/dates:2x1,probe/own:2x1,notes/recent:2x2", await Stored(kit, p));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, p, "{\"kind\":\"widget_move\",\"value\":\"calendar\",\"widget\":\"dates\",\"name\":\"sideways\"}"));
        // the script sends the order of all of them: an unknown one is ignored, one left out stays at the end
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, "{\"kind\":\"widgets\",\"apps\":[\"notes/recent\",\"ghost/none\",\"probe/own\"]}"));
        Assert.Equal("notes/recent:2x2,probe/own:2x1,calendar/dates:2x1", await Stored(kit, p));
        // the form without script is the same service
        Assert.Equal(HttpStatusCode.SeeOther, await Form(kit, p, ("kind", "widget"), ("value", "notes"), ("widget", "recent"), ("on", "0")));
        Assert.Equal("probe/own:2x1,calendar/dates:2x1", await Stored(kit, p));
        // a size that does not exist, and a thirteenth widget
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"probe\",\"widget\":\"own\",\"size\":\"3x3\"}"));
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.NoContent, await Json(kit, p, $"{{\"kind\":\"widget\",\"value\":\"a{i}\",\"widget\":\"w\",\"size\":\"1x1\"}}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"a99\",\"widget\":\"w\",\"size\":\"1x1\"}"));
        Assert.Equal(12, (await Stored(kit, p)).Split(',').Length);
    }

    // ---- the frame ----

    private static string Desk(string html) => html[html.IndexOf("<b-desk", StringComparison.Ordinal)..html.IndexOf("</b-desk>", StringComparison.Ordinal)];

    [Fact]
    public async Task The_desk_writes_every_tile_at_its_exact_size_a_foreign_widget_in_a_sandboxed_frame_and_never_foreign_markup()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var p = await kit.AddPersonAsync("Test Person", "member", "en");
        foreach (var j in new[] { "probe\",\"widget\":\"own\",\"size\":\"1x1", "calendar\",\"widget\":\"dates\",\"size\":\"2x1", "notes\",\"widget\":\"recent\",\"size\":\"2x2" })
            await Json(kit, p, "{\"kind\":\"widget\",\"value\":\"" + j + "\"}");

        var r = await Get(kit, p, "/probe-widgets");
        var html = await StartAppKit.Html(r);
        var desk = Desk(html);
        var tiles = Regex.Matches(desk, "class=\"wg wg-(\\d)x(\\d)\"[^>]*data-widget=\"([^\"]+)\"").Select(m => m.Groups[3].Value + ":" + m.Groups[1].Value + "x" + m.Groups[2].Value).ToArray();
        Assert.Equal(["probe/own:1x1", "calendar/dates:2x1", "notes/recent:2x2"], tiles);
        // the frame of the own widget is of this server (its page answers 'self'), the one of a listed origin has the exact size in its address, the origin not listed is a link
        Assert.Contains("src=\"/widgets/probe?size=1x1\"", desk);
        Assert.Contains("src=\"https://calendar.example.com/widgets/dates?size=2x1\"", desk);
        Assert.Equal(2, Regex.Matches(desk, "<iframe ").Count);
        Assert.Contains("href=\"https://notes.example.com/", desk);
        Assert.All(Regex.Matches(desk, "<iframe [^>]*>").Select(m => m.Value), f =>
        {
            Assert.Contains("sandbox=\"allow-same-origin allow-scripts allow-forms allow-popups allow-popups-to-escape-sandbox\"", f);
            Assert.Contains("referrerpolicy=\"no-referrer\"", f);
        });
        // the skeleton is behind every frame, so a tile never jumps (SHELL-02)
        Assert.Equal(3, Regex.Matches(desk, "class=\"wg-skel\"").Count);
        // the policy lets a Desktop page frame its own origin only because it has a widget of its own, and the listed origin
        var csp = string.Join(";", r.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-src 'self' https://calendar.example.com", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        // each tile has its menu: the sizes the widget has, earlier and later, remove, as posts with the token
        var calendar = Regex.Match(desk, "data-widget=\"calendar/dates\".*?</b-context>", RegexOptions.Singleline).Value;
        Assert.Contains("value=\"1x1\"", calendar);
        Assert.Contains("value=\"2x1\"", calendar);
        Assert.DoesNotContain("value=\"2x2\"", calendar);
        Assert.Contains("name=\"kind\" value=\"widget_move\"", calendar);
        Assert.Contains("name=\"on\" value=\"0\"", calendar);
        Assert.Contains("name=\"_token\"", calendar);
        // the phone's home shows the same tiles
        var home = html[html.IndexOf("class=\"launcher", StringComparison.Ordinal)..];
        Assert.Equal(3, Regex.Matches(home[..home.IndexOf("class=\"tiles l-fav", StringComparison.Ordinal)], "class=\"wg wg-").Count);
    }

    [Fact]
    public async Task Without_widgets_the_desk_offers_the_picker_by_a_link_and_the_picker_adds_by_forms_per_size()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var p = await kit.AddPersonAsync("Test Person", "member", "en");

        var plain = Desk(await StartAppKit.Html(await Get(kit, p, "/probe-widgets")));
        Assert.DoesNotContain("class=\"wg ", plain);
        Assert.Contains("href=\"/probe-widgets?widgets=1\"", plain);                              // the menu of the desktop

        var open = await StartAppKit.Html(await Get(kit, p, "/probe-widgets?widgets=1"));
        var panel = open[open.IndexOf("id=\"d-wadd\"", StringComparison.Ordinal)..];
        panel = panel[..panel.IndexOf("</form></div>", StringComparison.Ordinal)];
        Assert.Contains("Tasks", panel);
        Assert.Contains("Recent notes", panel);
        Assert.Contains("name=\"size\" value=\"2x2\"", panel);
        Assert.Contains("name=\"widget\" value=\"recent\"", panel);
        Assert.Contains("href=\"/probe-widgets\"", panel);                                         // the way to close it
    }

    // ---- the widget of an app ----

    [Fact]
    public async Task A_widget_page_is_bare_fills_its_size_and_may_be_framed_by_its_own_origin_only()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var p = await kit.AddPersonAsync("Test Person", "member", "en");

        var r = await Get(kit, p, "/widgets/probe?size=2x1");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await StartAppKit.Html(r);
        Assert.Contains("class=\"wg-page wg-s-2x1\"", html);
        Assert.Contains("size 2x1", html);
        Assert.DoesNotContain("class=\"d-bar\"", html);
        Assert.DoesNotContain("<nav", html);                                                         // no shell, no pill, no menu
        Assert.DoesNotMatch("<script(?![^>]*\\ssrc=)", html);                                         // no inline script
        Assert.Contains("frame-ancestors 'self'", string.Join(";", r.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("SAMEORIGIN", r.Headers.GetValues("X-Frame-Options").Single());

        // a size that does not exist is the smallest; a size the widget does not offer is too
        Assert.Contains("class=\"wg-page wg-s-1x1\"", await StartAppKit.Html(await Get(kit, p, "/widgets/probe?size=9x9")));
        Assert.Contains("class=\"wg-page wg-s-1x1\"", await StartAppKit.Html(await Get(kit, p, "/widgets/probe")));
        // an ordinary page is still never framed
        var other = await Get(kit, p, "/probe-widgets");
        Assert.Equal("DENY", other.Headers.GetValues("X-Frame-Options").Single());
        // without a session the widget is no page of anybody
        var anonymous = new HttpRequestMessage(HttpMethod.Get, "/widgets/probe?size=1x1");
        anonymous.Headers.Add("Accept", "text/html");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(anonymous, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task An_app_declares_its_widgets_in_about_without_a_permission_and_a_hub_makes_entries_from_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, o => o with { Widgets = [new WidgetInfo("own", new Localized("Tasks", "Aufgaben"), ["1x1", "2x1"], "/widgets/probe", Permissions.Session)] });
        var text = await kit.Client.GetStringAsync("/api/about", TestContext.Current.CancellationToken);
        var about = JsonDocument.Parse(text).RootElement;
        var w = about.GetProperty("widgets");
        Assert.Equal(1, w.GetArrayLength());
        Assert.Equal(["id", "name", "path", "sizes"], w[0].EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Aufgaben", w[0].GetProperty("name").GetProperty("de").GetString());
        Assert.DoesNotContain("session", text, StringComparison.OrdinalIgnoreCase);

        var parsed = WidgetCatalog.FromAbout("todo", "Todo", "https://todo.example.com", w, "de");
        var e = Assert.Single(parsed);
        Assert.Equal(("todo", "Todo", "own", "Aufgaben", "https://todo.example.com/widgets/probe"), (e.AppId, e.AppName, e.Id, e.Name, e.Src));
        Assert.Equal(["1x1", "2x1"], e.Sizes);
        // nothing a foreign app says is trusted: a path outside /widgets/, a size that does not exist, a name too long, too many
        using var bad = JsonDocument.Parse("[{\"id\":\"x\",\"name\":{\"en\":\"X\"},\"sizes\":[\"1x1\"],\"path\":\"/admin\"},{\"id\":\"y\",\"name\":{\"en\":\"Y\"},\"sizes\":[\"7x7\"],\"path\":\"/widgets/y\"},{\"id\":\"Z Z\",\"name\":{\"en\":\"Z\"},\"sizes\":[\"1x1\"],\"path\":\"/widgets/z\"},{\"id\":\"ok\",\"name\":{\"en\":\"Ok\"},\"sizes\":[\"1x1\",\"7x7\"],\"path\":\"/widgets/ok?x=1\"}]");
        Assert.Empty(WidgetCatalog.FromAbout("todo", "Todo", "javascript:alert(1)", bad.RootElement, "en"));
        Assert.DoesNotContain(WidgetCatalog.FromAbout("todo", "Todo", "https://todo.example.com", bad.RootElement, "en"), x => x.Id != "ok");
        Assert.Empty(WidgetCatalog.FromAbout("todo", "Todo", "https://todo.example.com", bad.RootElement, "en"));    // "ok" has a query in its path: refused too
    }

    [Fact]
    public void The_script_of_the_widgets_makes_no_markup_from_text_and_the_texts_and_rule_exist()
    {
        var js = File.ReadAllText(Path.Combine(Repo(), "src/Base.Ui/Components/DeskFrame/Widgets.js"));
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.DoesNotContain("eval(", js);
        Assert.Contains("customElements.define('b-widgets'", js);
        var rules = File.ReadAllText(Path.Combine(Repo(), "docs/RULES.md"));
        Assert.Contains("**SHELL-04 (GUIDE)**", rules);
        Assert.Contains("\n402. ", File.ReadAllText(Path.Combine(Repo(), "docs/history/DECISIONS-1-to-727.md")));
    }

    private static string Repo()
    {
        var d = AppContext.BaseDirectory;
        while (d is not null && !File.Exists(Path.Combine(d, "CLAUDE.md"))) d = Path.GetDirectoryName(d);
        return d ?? throw new InvalidOperationException("The repository was not found.");
    }
}
