using System.Net;
using Base.Web;
using static Base.Tests.ToolDoorTests;

namespace Base.Tests;

/// <summary>
/// The person's switch "The AI may use my tools in {app}" (TOOL-02, decision 557): with <c>AiToolsOffByDefault</c> a call through a token is refused <c>tools_off</c> until the person turns it on under /settings/ai-tools; without the option it runs; a browser page of the
/// same service is never refused; and the list still lists.
/// </summary>
public sealed class AiToolsSwitchTests
{
    private static async Task<(StartAppKit Kit, TestPerson Mia, string Token)> WorldAsync(TestDb db, bool offByDefault)
    {
        var (kit, _) = await StartAsync(db, o => o with { AiToolsOffByDefault = offByDefault });
        var mia = await kit.AddPersonAsync("mia", "member");
        await kit.SeedItemsAsync(mia.Id, 2);
        var (token, _) = await TokenAsync(db, mia.Id, "the laptop");
        return (kit, mia, token);
    }

    [Fact]
    public async Task With_the_option_a_call_is_refused_tools_off_until_the_person_switches_on_and_then_it_runs()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, mia, token) = await WorldAsync(db, offByDefault: true);
        await using var _k = kit;

        var refused = await CallAsync(kit, token, "read_items");
        Assert.True(refused.IsError);
        var body = Parse(refused.Texts[0]);
        Assert.Equal("tools_off", body["error"]!.GetValue<string>());
        Assert.Contains("is off. Turn it on under Settings", body["message"]!.GetValue<string>());
        Assert.Contains("tools_off", (await HistoryAsync(db)).Single());
        Assert.Contains("read_items", await NamesAsync(kit, token, all: true));          // the list still lists

        // the page shows the switch at the top, off; the person turns it on
        var page = await kit.VisitAsync("/settings/ai-tools", mia);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        Assert.Contains("The AI may use my tools in", StartAppKit.Plain(page.Html));
        Assert.DoesNotContain(" checked", page.Html[page.Html.IndexOf("name=\"ai_tools\"", StringComparison.Ordinal)..][..120]);
        var saved = await kit.SendFormAsync("/settings/ai-tools", mia, ("ai_tools", "1"));
        Assert.Equal("/settings/ai-tools", StartAppKit.Location(saved.Response));
        Assert.Equal("\"on\"", await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'ai.tools'", mia.Id));

        var ran = await CallAsync(kit, token, "read_items");
        Assert.False(ran.IsError);

        // and off again
        await kit.SendFormAsync("/settings/ai-tools", mia, ("x", "1"));
        Assert.Equal("tools_off", Parse((await CallAsync(kit, token, "read_items")).Texts[0])["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Without_the_option_a_call_runs_and_the_person_may_still_switch_off()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, mia, token) = await WorldAsync(db, offByDefault: false);
        await using var _k = kit;

        Assert.False((await CallAsync(kit, token, "read_items")).IsError);
        var page = await kit.VisitAsync("/settings/ai-tools", mia);
        Assert.Contains(" checked", page.Html[page.Html.IndexOf("name=\"ai_tools\"", StringComparison.Ordinal)..][..120]);
        await kit.SendFormAsync("/settings/ai-tools", mia, ("x", "1"));
        Assert.Equal("tools_off", Parse((await CallAsync(kit, token, "read_items")).Texts[0])["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_browser_page_of_the_same_service_is_never_refused()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, mia, token) = await WorldAsync(db, offByDefault: true);
        await using var _k = kit;

        Assert.True((await CallAsync(kit, token, "read_items")).IsError);
        var page = await kit.VisitAsync("/overview", mia);          // a page that runs the same read as the tool
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
    }
}
