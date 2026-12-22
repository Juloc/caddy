namespace Base.Tests;

/// <summary>The rules the family sheet of 12 December changed (decisions 486 to 488): UI-12 the settings, UI-14 the person menu, UI-22 the row.</summary>
public partial class UiRuleTests
{
    private static async Task<string> BodyAsync(StartAppKit kit, string url, TestPerson who)
    {
        var request = kit.Get(url, who.Token);
        request.Headers.Add("Accept", "text/html,application/xhtml+xml");
        var response = await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_settings_are_one_page_with_the_menu_staying_and_every_sub_page_goes_back_to_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o);
        var admin = await kit.AddPersonAsync("Test Admin", "admin", "en");
        var member = await kit.AddPersonAsync("Test Member", "member", "en");

        var settings = await BodyAsync(kit, "/settings", admin);
        Assert.Contains("<h1 class=\"page-title\">Settings</h1>", settings);
        Assert.Contains("<nav class=\"nav nav-settings\"", settings);         // a wide screen's side menu swaps to the areas (decisions 745 and 859)
        Assert.DoesNotContain("settings-mode", settings);                      // the phone's frame stays
        Assert.Contains("<a class=\"nav-item nav-back\" href=\"/overview\">", settings);       // the way back to the app
        Assert.Contains("class=\"area-list\"", settings);
        Assert.Contains("Personal", settings);
        Assert.DoesNotContain("/settings/installation", settings);                  // the administration is its own list (decision 859)
        Assert.Contains("href=\"/settings/installation\"", await BodyAsync(kit, "/administration", admin));
        Assert.DoesNotContain("href=\"/administration\"", await BodyAsync(kit, "/settings", member));      // only for whoever may open an area of it

        foreach (var sub in new[] { "/account", "/settings/appearance", "/settings/installation", "/settings/connections" })
        {
            var html = await BodyAsync(kit, sub, admin);
            var back = html.IndexOf("class=\"page-back page-back-list\"", StringComparison.Ordinal);
            var list = sub is "/settings/installation" or "/settings/connections" ? "/administration" : "/settings";
            Assert.True(back > 0 && html.Substring(back, 200).Contains($"href=\"{list}\"", StringComparison.Ordinal), sub + ": the way back leads to its list");
            Assert.Contains("<nav class=\"nav nav-settings\"", html);
        }
        // Save and Cancel appear only once something has changed (script): the bar carries the element that hides it until then
        Assert.Contains("<b-changed", await BodyAsync(kit, "/settings/list", member));      // the list setting is the app's own area of the settings
        var shell = Repo.Read("src", "Base.Ui", "Shell.cs");
        Assert.Contains("SettingsNav(", shell);
    }

    [Fact]
    public async Task The_profile_is_one_link_and_what_the_person_menu_held_is_in_the_settings()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("Test Member", "member", "en");
        var html = await BodyAsync(kit, "/", member);
        Assert.DoesNotContain("foot-menu", html);                                // no menu, no popover
        Assert.DoesNotContain("notif-line", html);
        Assert.DoesNotContain("<a class=\"person\"", html);
        Assert.DoesNotContain("<button class=\"person\"", html);
        Assert.Contains("href=\"/notifications\"", html);
        // nothing is lost: the account, the look and the sign-out are in the settings (the list of a phone ends with the sign-out, the side list of a computer too)
        var settings = await BodyAsync(kit, "/settings", member);
        Assert.Contains("href=\"/account\"", settings);
        Assert.Contains("href=\"/settings/appearance\"", settings);
        Assert.Contains("action=\"/sign-out\"", settings);
    }

    [Fact]
    public void A_row_of_the_start_app_opens_the_entrys_own_page_and_no_page_of_it_writes_a_side_panel()
    {
        var pages = Directory.GetFiles(Repo.Path_("samples", "StartApp", "Pages"), "*.cs", SearchOption.AllDirectories);
        foreach (var file in pages)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("SidePanel", text);
            Assert.DoesNotContain("TablePanel", text);
        }
        var item = Repo.Read("samples", "StartApp", "Pages", "Items", "ItemPage.cs");
        Assert.Contains("items.col.due", item);                                  // all the facts of the old panel, the day it is due included
        Assert.Contains("ActionBar", item);                                      // the actions in the top bar (Edit, done, delete)
        Assert.True(File.Exists(Repo.Path_("src", "Base.Ui", "Components", "SidePanel", "SidePanel.cs")), "the component stays for lists a person switches through often");
    }
}
