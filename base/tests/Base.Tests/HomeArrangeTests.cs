using System.Net;
using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Microsoft.AspNetCore.Builder;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The arrangement of a phone's home screen (decision 469): the first arrangement turns the shown apps into favourites, the dock holds four and a full dock swaps, "remove from home" touches the favourites only,
/// and the service stores the change checked by the same rules as every desk change.
/// </summary>
public class HomeArrangeTests
{
    private static readonly string[] None = [];

    [Fact]
    public void The_first_arrangement_turns_the_shown_apps_into_favourites_and_the_first_four_into_the_dock()
    {
        var (fav, pins) = HomeArrange.Apply(None, None, false, ["a", "b", "c", "d", "e", "f"], ["a", "b", "c", "d"], "e", "home", 0);
        Assert.Equal(["e", "a", "b", "c", "d", "f"], fav);
        Assert.Equal(["a", "b", "c", "d"], pins);
    }

    [Fact]
    public void An_app_dropped_between_icons_takes_that_place_and_leaves_the_dock()
    {
        var (fav, pins) = HomeArrange.Apply(["a", "b", "c"], ["d", "e"], false, ["a", "b", "c"], ["d", "e"], "d", "home", 1);
        Assert.Equal(["a", "d", "b", "c"], fav);
        Assert.Equal(["e"], pins);
    }

    [Fact]
    public void The_dock_holds_four_and_a_full_dock_swaps_with_the_app_under_the_finger()
    {
        string[] home = ["a", "b", "c"], dock = ["p", "q", "r", "s"];
        var (fav, pins) = HomeArrange.Apply(home, dock, false, home, dock, "b", "dock", 2);           // over "r"
        Assert.Equal(["p", "q", "b", "s"], pins);
        Assert.Equal(["a", "r", "c"], fav);                                                      // "r" goes where "b" was
        // a dock with room just takes it, at the place
        var (_, roomy) = HomeArrange.Apply(home, ["p", "q"], false, home, ["p", "q"], "a", "dock", 1);
        Assert.Equal(["p", "a", "q"], roomy);
        // reordering inside a full dock is no swap
        var (_, same) = HomeArrange.Apply(home, dock, false, home, dock, "s", "dock", 0);
        Assert.Equal(["s", "p", "q", "r"], same);
        Assert.True(HomeArrange.DockSize == 4);
    }

    [Fact]
    public void Remove_from_home_touches_the_favourites_only_and_never_the_dock()
    {
        var (fav, pins) = HomeArrange.Apply(["a", "b"], ["b", "c"], false, ["a", "b"], ["b", "c"], "b", "off-home", 0);
        Assert.Equal(["a"], fav);
        Assert.Equal(["b", "c"], pins);
        var (fav2, pins2) = HomeArrange.Apply(["a", "b"], ["b", "c"], false, ["a", "b"], ["b", "c"], "b", "off-dock", 0);
        Assert.Equal(["a", "b"], fav2);
        Assert.Equal(["c"], pins2);
    }

    [Fact]
    public void An_arranged_desk_with_no_favourites_stays_empty_and_a_first_arrangement_keeps_thirty_apps()
    {
        var (fav, _) = HomeArrange.Apply(None, None, true, ["a", "b"], ["a"], "a", "off-home", 0);
        Assert.Empty(fav);                                                                         // arranged: the shown list is no snapshot any more
        var shown = Enumerable.Range(0, 30).Select(i => "app" + i).ToArray();
        var (all, pins) = HomeArrange.Apply(None, None, false, shown, shown[..4], "app29", "home", 0);
        Assert.Equal(30, all.Count);
        Assert.Equal("app29", all[0]);
        Assert.Equal(4, pins.Count);
    }

    // ---- the service ----

    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    private static Task<StartAppKit> StartAsync(TestDb db) => StartAppKit.StartAsync(db, options: o => o with { Desk = new DeskOptions(), Connect = StartAppHost.ConnectDemo });

    private static async Task<HttpStatusCode> Json(StartAppKit kit, TestPerson who, string json)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/desk") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token + "; startapp_dev=" + Device);
        r.Headers.Add("Origin", kit.Origin);
        r.Headers.Add("X-Base", "1");
        return (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).StatusCode;
    }

    private static async Task<string?> Stored(StartAppKit kit, TestPerson who, string key) =>
        await kit.Db.ScalarAsync<string?>("select max(value::text) from user_settings where user_id = $1 and key = $2", who.Id, key);

    [Fact]
    public async Task Thirty_shown_apps_are_a_valid_first_arrangement_and_an_arranged_desk_keeps_an_empty_home()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var apps = string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"app{i}\""));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"app5\",\"name\":\"off-home\",\"apps\":[" + apps + "],\"pins\":[\"app0\",\"app1\",\"app2\",\"app3\"]}"));
        Assert.Equal(29, System.Text.Json.JsonDocument.Parse((await Stored(kit, person, "desk.favourites"))!).RootElement.GetArrayLength());
        // remove them all one by one: an arranged desk stays empty, it does not show every app again
        foreach (var i in Enumerable.Range(0, 30).Where(i => i != 5))
            Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"app" + i + "\",\"name\":\"off-home\",\"apps\":[" + apps + "]}"));
        Assert.Equal("[]", await Stored(kit, person, "desk.favourites"));
        Assert.Equal("true", await Stored(kit, person, "desk.arranged"));
    }

    [Fact]
    public async Task A_folder_that_dissolves_gives_its_remaining_app_back_to_the_favourites()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        // arrange: a and b are favourites, then they become a folder (both leave the favourites), then b is taken out of the folder
        await Json(kit, person, "{\"kind\":\"home\",\"value\":\"c\",\"name\":\"home\",\"at\":0,\"apps\":[\"a\",\"b\"],\"pins\":[]}");
        await Json(kit, person, "{\"kind\":\"folder\",\"name\":\"Work\",\"apps\":[\"a\",\"b\"]}");
        await Json(kit, person, "{\"kind\":\"home\",\"value\":\"a\",\"name\":\"off-home\"}");
        await Json(kit, person, "{\"kind\":\"home\",\"value\":\"b\",\"name\":\"off-home\"}");
        Assert.Equal("[\"c\"]", await Stored(kit, person, "desk.favourites"));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"folder\",\"name\":\"Work\",\"apps\":[\"a\"]}"));       // the folder dissolves
        Assert.Equal("[\"c\", \"a\", \"b\"]", await Stored(kit, person, "desk.favourites"));          // both are in no folder now: back on the home screen
        Assert.Equal("[]", await Stored(kit, person, "desk.folders"));
    }

    [Fact]
    public async Task The_service_stores_a_home_change_and_refuses_a_bad_one()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");

        // the first arrangement: nothing is stored, the shown apps become the favourites, "a" goes to the dock
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"a\",\"name\":\"dock\",\"at\":0,\"apps\":[\"a\",\"b\",\"c\"],\"pins\":[\"a\",\"b\",\"c\",\"d\"]}"));
        Assert.Equal("[\"b\", \"c\"]", await Stored(kit, person, "desk.favourites"));
        Assert.Equal("[\"a\", \"b\", \"c\", \"d\"]", await Stored(kit, person, "desk.pinned"));
        // removing from home leaves the dock alone
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"b\",\"name\":\"off-home\"}"));
        Assert.Equal("[\"c\"]", await Stored(kit, person, "desk.favourites"));
        Assert.Equal("[\"a\", \"b\", \"c\", \"d\"]", await Stored(kit, person, "desk.pinned"));
        // not an id, not a place, a place out of range: refused, nothing written
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"../x\",\"name\":\"home\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"a\",\"name\":\"sideways\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"home\",\"value\":\"a\",\"name\":\"home\",\"at\":-1}"));
        Assert.Equal("[\"c\"]", await Stored(kit, person, "desk.favourites"));
    }
}
