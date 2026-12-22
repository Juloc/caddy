using System.Net;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Data;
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
/// The desk of a person (2.0, decision 389): what the desktop keeps at the person's account (the dock side, the pinned apps, the favourites, the folders, the widgets, the windows, the search sources) as settings of the person
/// (OPS-03), registered only for an app that sets <c>BaseAppOptions.Desk</c> (which needs <c>Connect</c>), read by <c>ReadDesk</c> in one trip and changed by <c>ChangeDesk</c> as the person only.
/// </summary>
public class DeskTests
{
    private static SettingRule Rule(string key) => DeskRules.All.Single(r => r.Key == key);

    private static string? Normalize(string key, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Rule(key).Normalize(doc.RootElement.Clone());
    }

    private static string Many(int n, Func<int, string> one) => "[" + string.Join(",", Enumerable.Range(0, n).Select(one)) + "]";

    // ---- the settings ----

    private const string Dev = "AAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public void Icon_cells_are_kept_when_inside_the_grid_and_unique_else_the_value_is_refused()
    {
        string One(string icons) => "[{\"device\":\"" + Dev + "\",\"icons\":" + icons + "}]";
        Assert.NotNull(Normalize("desk.icons", One("[]")));
        Assert.NotNull(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":0,\"row\":0},{\"app\":\"notes\",\"col\":31,\"row\":23}]")));
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":32,\"row\":0}]")));          // outside the grid
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":0,\"row\":24}]")));
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":-1,\"row\":0}]")));
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":1.5,\"row\":0}]")));
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":1,\"row\":1},{\"app\":\"notes\",\"col\":1,\"row\":1}]")));       // two in one cell
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"todo\",\"col\":1,\"row\":1},{\"app\":\"todo\",\"col\":2,\"row\":1}]")));       // one app twice
        Assert.Null(Normalize("desk.icons", One("[{\"app\":\"Not An Id\",\"col\":1,\"row\":1}]")));
        Assert.Null(Normalize("desk.icons", "[{\"device\":\"short\",\"icons\":[]}]"));
    }

    [Fact]
    public async Task The_cells_of_the_icons_are_saved_per_device_checked_by_the_server_and_read_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Desk = new DeskOptions { Apps = _ => [new("todo", "Todo", "/icon.svg", "/"), new("notes", "Notes", "/icon.svg", "/")] }, Connect = StartAppHost.ConnectDemo },
            map: app => app.MapPages(t => t == typeof(DeskProbePage), typeof(DeskTests).Assembly));
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        async Task<HttpStatusCode> Send(string json, string? device = Device) { var r = Change(kit, ann, json); if (device != Device) { r.Headers.Remove("Cookie"); if (device is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + ann.Token + "; startapp_dev=" + device); else r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + ann.Token); } return (await kit.Client.SendAsync(r, ct)).StatusCode; }

        Assert.Equal(0, (await StateOf(kit, ann)).GetProperty("icons").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":3,\"row\":2},{\"app\":\"notes\",\"col\":0,\"row\":5}]}"));
        var icons = (await StateOf(kit, ann)).GetProperty("icons");
        Assert.Equal(2, icons.GetArrayLength());
        Assert.Equal(("todo", 3, 2), (icons[0].GetProperty("app").GetString(), icons[0].GetProperty("col").GetInt32(), icons[0].GetProperty("row").GetInt32()));

        // another device keeps its own cells; this one is not changed by it
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":9,\"row\":9}]}", "BBBBBBBBBBBBBBBBBBBBBB"));
        Assert.Equal(2, (await StateOf(kit, ann)).GetProperty("icons").GetArrayLength());

        // refused, nothing changes: outside the grid, two in one cell, one app twice, an app the host does not know, junk, no device
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":32,\"row\":0}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":0,\"row\":24}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":1,\"row\":1},{\"app\":\"notes\",\"col\":1,\"row\":1}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"todo\",\"col\":1,\"row\":1},{\"app\":\"todo\",\"col\":2,\"row\":1}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"nosuch\",\"col\":1,\"row\":1}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[{\"app\":\"Not An Id\",\"col\":1,\"row\":1}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send("{\"kind\":\"icons\",\"icons\":[]}", null));
        var after = (await StateOf(kit, ann)).GetProperty("icons");
        Assert.Equal(2, after.GetArrayLength());
        Assert.Equal(3, after[0].GetProperty("col").GetInt32());

        // all icons back to flowing: an empty list
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"icons\",\"icons\":[]}"));
        Assert.Equal(0, (await StateOf(kit, ann)).GetProperty("icons").GetArrayLength());
    }

    [Fact]
    public async Task An_app_new_to_an_arranged_desk_is_kept_on_it_by_the_next_save_and_a_removed_one_stays_removed()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var apps = new List<AppEntry> { new("todo", "Todo", "/icon.svg", "/"), new("notes", "Notes", "/icon.svg", "/") };
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Desk = new DeskOptions { Apps = _ => [.. apps] }, Connect = StartAppHost.ConnectDemo },
            map: app => app.MapPages(t => t == typeof(DeskProbePage), typeof(DeskTests).Assembly));
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        async Task<HttpStatusCode> Send(string json) => (await kit.Client.SendAsync(Change(kit, ann, json), ct)).StatusCode;
        static string[] Strings(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array ? [.. p.EnumerateArray().Select(x => x.GetString()!)] : [];

        // an old desk (no Known) has none: the first save fills it with the apps of that moment
        Assert.Empty(Strings(await StateOf(kit, ann), "known"));
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"favourite\",\"value\":\"todo\",\"on\":true}"));
        Assert.Equal(["notes", "todo"], Strings(await StateOf(kit, ann), "known").Order());

        // an app that is installed later is new: the next save of anything keeps it as a favourite at the end
        apps.Add(new("nas", "NAS", "/icon.svg", "/"));
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"dock\",\"value\":\"left\"}"));
        var state = await StateOf(kit, ann);
        Assert.Equal(["todo", "nas"], Strings(state, "favourites"));
        Assert.Contains("nas", Strings(state, "known"));

        // taken off the wall it stays off: it is known and no longer comes back
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"favourite\",\"value\":\"nas\",\"on\":false}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send("{\"kind\":\"dock\",\"value\":\"bottom\"}"));
        Assert.Equal(["todo"], Strings(await StateOf(kit, ann), "favourites"));
    }

    private static string WinOf(string state) => "[{\"device\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"windows\":[{\"app\":\"todo\",\"href\":\"/\",\"x\":0.1,\"y\":0.1,\"w\":0.5,\"h\":0.5,\"state\":\"" + state + "\"}]}]";

    [Theory]
    [InlineData("normal"), InlineData("min"), InlineData("max"), InlineData("left"), InlineData("right")]
    [InlineData("tl"), InlineData("tr"), InlineData("bl"), InlineData("br")]
    [InlineData("third1"), InlineData("third2"), InlineData("third3")]
    public void A_window_may_be_snapped_to_a_half_a_third_or_a_quarter(string state) => Assert.NotNull(Normalize("desk.windows", WinOf(state)));

    [Theory]
    [InlineData("third4"), InlineData("zone:thirds:1"), InlineData("TL"), InlineData("top"), InlineData(""), InlineData("tl tr")]
    public void A_state_that_is_no_place_of_the_work_area_is_refused(string state) => Assert.Null(Normalize("desk.windows", WinOf(state)));

    [Fact]
    public void The_normalisers_accept_a_good_value_and_write_it_again_and_refuse_junk_and_over_limits()
    {
        Assert.Equal(["desk.arranged", "desk.dock", "desk.favourites", "desk.folders", "desk.icons", "desk.known", "desk.pinned", "desk.sources", "desk.widgets", "desk.windows"], DeskRules.All.Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.All(DeskRules.All, r => Assert.Equal(SettingScope.Person, r.Scope));

        // the dock: three sides
        Assert.Equal("\"left\"", Normalize("desk.dock", "\"left\""));
        Assert.Null(Normalize("desk.dock", "\"top\""));
        Assert.Null(Normalize("desk.dock", "3"));
        // pinned (20), favourites (24), sources: ids of a plain shape
        Assert.Equal("[\"todo\",\"files.app\"]", Normalize("desk.pinned", "[\"todo\", \"files.app\"]"));
        Assert.NotNull(Normalize("desk.pinned", Many(20, i => $"\"app{i}\"")));
        Assert.Null(Normalize("desk.pinned", Many(21, i => $"\"app{i}\"")));
        Assert.NotNull(Normalize("desk.favourites", Many(200, i => $"\"app{i}\"")));
        Assert.Null(Normalize("desk.favourites", Many(201, i => $"\"app{i}\"")));
        Assert.Null(Normalize("desk.pinned", "[\"Not An Id\"]"));            // a shape of an id: lower case, digits, dot, dash, underscore
        Assert.Null(Normalize("desk.pinned", "[\"<script>\"]"));
        Assert.Null(Normalize("desk.pinned", "[\"a\",\"a\"]"));              // twice is no list of apps
        Assert.Null(Normalize("desk.pinned", "{\"a\":1}"));
        Assert.Null(Normalize("desk.favourites", "[1]"));
        Assert.NotNull(Normalize("desk.sources", "[\"apps\",\"settings\"]"));
        Assert.Null(Normalize("desk.sources", Many(21, i => $"\"s{i}\"")));

        // folders: up to 20, a name of at most 40 characters, up to 24 apps; the unknown fields fall away
        Assert.Equal("[{\"name\":\"System\",\"apps\":[\"docker\",\"caddy\"]}]", Normalize("desk.folders", "[{\"name\":\" System \",\"apps\":[\"docker\",\"caddy\"],\"x\":1}]"));
        Assert.NotNull(Normalize("desk.folders", Many(20, i => $"{{\"name\":\"F{i}\",\"apps\":[]}}")));
        Assert.Null(Normalize("desk.folders", Many(21, i => $"{{\"name\":\"F{i}\",\"apps\":[]}}")));
        Assert.NotNull(Normalize("desk.folders", $"[{{\"name\":\"{new string('n', 40)}\",\"apps\":[]}}]"));
        Assert.Null(Normalize("desk.folders", $"[{{\"name\":\"{new string('n', 41)}\",\"apps\":[]}}]"));
        Assert.Null(Normalize("desk.folders", "[{\"name\":\"\",\"apps\":[]}]"));
        Assert.Null(Normalize("desk.folders", "[{\"name\":\"a\\nb\",\"apps\":[]}]"));
        Assert.Null(Normalize("desk.folders", "[{\"name\":\"A\",\"apps\":[]},{\"name\":\"a\",\"apps\":[]}]"));     // two folders of one name are one too many
        Assert.NotNull(Normalize("desk.folders", $"[{{\"name\":\"A\",\"apps\":{Many(24, i => $"\"a{i}\"")}}}]"));
        Assert.Null(Normalize("desk.folders", $"[{{\"name\":\"A\",\"apps\":{Many(25, i => $"\"a{i}\"")}}}]"));
        Assert.Null(Normalize("desk.folders", "[{\"name\":\"A\"}]"));
        Assert.Null(Normalize("desk.folders", "[{\"name\":\"A\",\"apps\":[\"BAD ID\"]}]"));

        // widgets: up to 12 of {app, widget, size}
        Assert.Equal("[{\"app\":\"todo\",\"widget\":\"today\",\"size\":\"2x1\"}]", Normalize("desk.widgets", "[{\"app\":\"todo\",\"widget\":\"today\",\"size\":\"2x1\"}]"));
        Assert.Null(Normalize("desk.widgets", "[{\"app\":\"todo\",\"widget\":\"today\",\"size\":\"9x9\"}]"));
        Assert.Null(Normalize("desk.widgets", "[{\"app\":\"todo\",\"widget\":\"\",\"size\":\"1x1\"}]"));
        Assert.NotNull(Normalize("desk.widgets", Many(12, i => $"{{\"app\":\"a{i}\",\"widget\":\"w\",\"size\":\"1x1\"}}")));
        Assert.Null(Normalize("desk.widgets", Many(13, i => $"{{\"app\":\"a{i}\",\"widget\":\"w\",\"size\":\"1x1\"}}")));

        // windows: a list of layouts, one per device, see DeskWindowsTests
    }

    // ---- the options: Desk needs Connect, and nothing of it exists without it ----

    private static Task<StartAppKit> StartAsync(TestDb db, bool desk = true, Action<WebApplication>? map = null) => StartAppKit.StartAsync(db,
        options: o => desk ? o with { Desk = new DeskOptions(), Connect = StartAppHost.ConnectDemo } : o,
        map: map);

    [Fact]
    public async Task Desk_is_allowed_only_together_with_connect_and_without_it_the_settings_and_the_door_are_not_there()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => StartAppKit.StartAsync(db, options: o => o with { Desk = new DeskOptions() }));
        Assert.Contains("Connect", ex.Message);

        await using var plain = await StartAsync(db, desk: false);
        var person = await plain.AddPersonAsync("Test Person", "member", "en");
        // no Desk: the door is a 404 (not a 405 or a 401) and a setting of the desk is no setting
        var door = plain.Post("/api/desk", person, null, [], extra: [("X-Base", "1")]);
        door.Content = new StringContent("{\"kind\":\"dock\",\"value\":\"left\"}", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.NotFound, (await plain.Client.SendAsync(door, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Null(plain.App.Services.GetRequiredService<SettingRules>().Find(SettingScope.Person, "desk.dock"));
    }

    // ---- the services ----

    [Page("/probe-desk", Permissions.Session)]
    public sealed class DeskProbePage(ReadDesk read) : Page
    {
        private DeskState _state = DeskState.Empty;
        public override async ValueTask Load(PageContext c) { var r = await c.Run(read, new None()); if (r.Ok) _state = r.Value; }
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new El(Tag.Pre, new Text(JsonSerializer.Serialize(_state, new JsonSerializerOptions(JsonSerializerDefaults.Web))))); }
    }

    private static Task<StartAppKit> StartWithProbeAsync(TestDb db) => StartAsync(db, map: app => app.MapPages(t => t == typeof(DeskProbePage), typeof(DeskTests).Assembly));

    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    private static HttpRequestMessage Change(StartAppKit kit, TestPerson? who, string json, string? origin = "http://localhost", string? xbase = "1")
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/desk") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (who is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token + "; startapp_dev=" + Device);
        if (origin is not null) r.Headers.Add("Origin", origin);
        if (xbase is not null) r.Headers.Add("X-Base", xbase);
        return r;
    }

    /// <summary>The desk as the page reads it; the windows are the ones of the device whose mark the request carries (<see cref="Device"/>).</summary>
    private static async Task<JsonElement> StateOf(StartAppKit kit, TestPerson who)
    {
        var html = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/probe-desk", who.Token, extraCookie: "startapp_dev=" + Device), TestContext.Current.CancellationToken));
        var json = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "<pre>(.*?)</pre>", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task ReadDesk_is_one_trip_and_gives_the_defaults_for_a_person_with_nothing_stored()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWithProbeAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, _) = await kit.VisitAsync("/probe-desk", person);
        // the caller's trip and the service's own: one call, two trips, two statements (the read of the settings is one statement)
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(response));
        var empty = await StateOf(kit, person);
        Assert.Equal("bottom", empty.GetProperty("dock").GetString());
        Assert.Equal(0, empty.GetProperty("pinned").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("windows").GetArrayLength());

        // with every kind stored it is still one trip
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'desk.dock', '\"right\"'), ($1, 'desk.pinned', '[\"todo\"]'), ($1, 'desk.favourites', '[\"todo\",\"files\"]'), ($1, 'desk.folders', '[{\"name\":\"A\",\"apps\":[\"todo\"]}]'), ($1, 'desk.widgets', '[{\"app\":\"todo\",\"widget\":\"today\",\"size\":\"1x1\"}]'), ($1, 'desk.windows', '[{\"device\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"windows\":[{\"app\":\"todo\",\"href\":\"/\",\"x\":0,\"y\":0,\"w\":0.5,\"h\":0.5,\"state\":\"normal\"}]}]'), ($1, 'desk.sources', '[\"apps\"]')", person.Id);
        var (full, _) = await kit.VisitAsync("/probe-desk", person);
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(full));
        var state = await StateOf(kit, person);
        Assert.Equal("right", state.GetProperty("dock").GetString());
        Assert.Equal("todo", state.GetProperty("pinned")[0].GetString());
        Assert.Equal(2, state.GetProperty("favourites").GetArrayLength());
        Assert.Equal("A", state.GetProperty("folders")[0].GetProperty("name").GetString());
        Assert.Equal("today", state.GetProperty("widgets")[0].GetProperty("widget").GetString());
        Assert.Equal(0.5, state.GetProperty("windows")[0].GetProperty("w").GetDouble());
        Assert.Equal("apps", state.GetProperty("sources")[0].GetString());
    }

    [Fact]
    public async Task A_value_that_was_stored_before_a_rule_changed_is_dropped_on_read_and_never_breaks_the_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWithProbeAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'desk.dock', '\"top\"'), ($1, 'desk.pinned', '{\"x\":1}'), ($1, 'desk.folders', '[{\"name\":\"\"}]')", person.Id);
        var (response, _) = await kit.VisitAsync("/probe-desk", person);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await StateOf(kit, person);
        Assert.Equal("bottom", state.GetProperty("dock").GetString());
        Assert.Equal(0, state.GetProperty("pinned").GetArrayLength());
        Assert.Equal(0, state.GetProperty("folders").GetArrayLength());
    }

    [Fact]
    public async Task A_person_changes_only_their_own_desk_and_every_kind_of_change_is_checked()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWithProbeAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        async Task<HttpStatusCode> Send(TestPerson who, string json) => (await kit.Client.SendAsync(Change(kit, who, json), ct)).StatusCode;

        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"pin\",\"value\":\"todo\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"pin\",\"value\":\"files\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"pin\",\"value\":\"todo\",\"on\":false}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"favourite\",\"value\":\"todo\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"dock\",\"value\":\"left\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"folder\",\"name\":\"System\",\"apps\":[\"docker\",\"caddy\"]}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"widget\",\"value\":\"todo\",\"widget\":\"today\",\"size\":\"2x1\"}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"windows\",\"windows\":[{\"app\":\"todo\",\"href\":\"/\",\"x\":0.1,\"y\":0.1,\"w\":0.5,\"h\":0.5,\"state\":\"normal\"}]}"));
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"sources\",\"apps\":[\"apps\"]}"));

        var a = await StateOf(kit, ann);
        Assert.Equal("left", a.GetProperty("dock").GetString());
        Assert.Equal(["files"], a.GetProperty("pinned").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["todo"], a.GetProperty("favourites").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["docker", "caddy"], a.GetProperty("folders")[0].GetProperty("apps").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("2x1", a.GetProperty("widgets")[0].GetProperty("size").GetString());
        Assert.Equal(1, a.GetProperty("windows").GetArrayLength());
        Assert.Equal(["apps"], a.GetProperty("sources").EnumerateArray().Select(e => e.GetString()));

        // the other person's desk did not move: there is no way to name another person (the input has no id; the statements take the caller's)
        var b = await StateOf(kit, bob);
        Assert.Equal("bottom", b.GetProperty("dock").GetString());
        Assert.Equal(0, b.GetProperty("pinned").GetArrayLength());
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key like 'desk.%'", bob.Id));
        Assert.Equal(7L, await db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key like 'desk.%'", ann.Id));
        // a person who sends an id of someone else gets the field dropped (unknown to the input) and still changes only their own
        Assert.Equal(HttpStatusCode.NoContent, await Send(bob, $"{{\"kind\":\"dock\",\"value\":\"right\",\"userId\":\"{ann.Id}\"}}"));
        Assert.Equal("left", (await StateOf(kit, ann)).GetProperty("dock").GetString());
        Assert.Equal("right", (await StateOf(kit, bob)).GetProperty("dock").GetString());

        // junk and over-limits are a 400 and change nothing
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"nope\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"dock\",\"value\":\"top\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"pin\",\"value\":\"NOT AN ID\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"pin\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, $"{{\"kind\":\"folder\",\"name\":\"{new string('n', 41)}\",\"apps\":[]}}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"widget\",\"value\":\"todo\",\"widget\":\"today\",\"size\":\"9x9\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"windows\",\"windows\":[{\"app\":\"todo\",\"href\":\"javascript:1\",\"x\":0,\"y\":0,\"w\":1,\"h\":1,\"state\":\"normal\"}]}"));
        for (var i = 0; i < 20; i++) await Send(ann, $"{{\"kind\":\"pin\",\"value\":\"app{i}\"}}");           // the 20th would be the 21st with "files" in the list
        Assert.Equal(20, (await StateOf(kit, ann)).GetProperty("pinned").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, await Send(ann, "{\"kind\":\"pin\",\"value\":\"one-more\"}"));
        Assert.Equal("left", (await StateOf(kit, ann)).GetProperty("dock").GetString());
        // a folder with no apps is gone
        Assert.Equal(HttpStatusCode.NoContent, await Send(ann, "{\"kind\":\"folder\",\"name\":\"System\",\"apps\":[]}"));
        Assert.Equal(0, (await StateOf(kit, ann)).GetProperty("folders").GetArrayLength());
    }

    [Fact]
    public async Task The_endpoint_needs_a_session_the_script_header_and_the_own_origin()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWithProbeAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        const string Body = "{\"kind\":\"dock\",\"value\":\"left\"}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Change(kit, null, Body), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Change(kit, person, Body, origin: "http://evil.example"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Change(kit, person, Body, origin: null), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Change(kit, person, Body, xbase: null), ct)).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'desk.dock'", person.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await kit.Client.SendAsync(Change(kit, person, Body), ct)).StatusCode);
        Assert.Equal("left", (await StateOf(kit, person)).GetProperty("dock").GetString());
        // only a post
        var get = new HttpRequestMessage(HttpMethod.Get, "/api/desk");
        get.Headers.Add("Cookie", StartAppKit.Cookie + "=" + person.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(get, ct)).StatusCode);
    }

    [Fact]
    public void A_form_without_script_becomes_the_same_change_as_the_script_sends()
    {
        var form = new FormData(new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["kind"] = "favourite", ["value"] = "todo", ["on"] = "0",
        }));
        var change = DeskChange.FromForm(form);
        Assert.Equal("favourite", change.Kind);
        Assert.Equal("todo", change.Value);
        Assert.False(change.On);
        var folder = DeskChange.FromForm(new FormData(new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { ["kind"] = "folder", ["name"] = "A", ["apps"] = new[] { "x", "y" } })));
        Assert.Equal(["x", "y"], folder.Apps);
        Assert.True(folder.On);                                                                               // "on" is true unless the form says 0
    }
}
