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
/// Folders in the app grid (2.0, slice 8, decision 392, KIT-04, SHELL-03): an app is in at most one folder, a folder of fewer than two apps dissolves, the favourites keep the order the person gave them; the no-script way (a form of the
/// folder and a form for a new one, posted to the desktop page with the form token and handed to <c>ChangeDesk</c>) and the script (<c>b-grid</c>, drag and drop on the grid) change the same two settings.
/// </summary>
public class DeskFoldersTests
{
    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    private static readonly AppEntry[] Apps =
    [
        new("todo", "Todo", "/icon.svg", "/probe-grid"), new("calendar", "Calendar", "/icon.svg", "/probe-grid"), new("notes", "Notes", "/icon.svg", "/probe-grid"),
        new("files", "Files", "/icon.svg", "/probe-grid"), new("docker", "Docker", "/icon.svg", "/probe-grid"),
    ];

    [Page("/probe-grid", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class GridProbePage(ReadDesk read, ChangeDesk change) : Page
    {
        private DeskState _state = DeskState.Empty;

        public override async ValueTask Load(PageContext c) { var r = await c.Run(read, new None()); if (r.Ok) _state = r.Value; }

        public override async ValueTask<PageResult> Post(PageContext c, FormData form)
        {
            await c.Run(change, DeskChange.FromForm(form));
            return PageResult.Redirect("/probe-grid");
        }

        public override void Define(PageBody page) => page.Title("settings.title").Desktop(new DeskFrame(_state, Apps, "/probe-grid") { SaveTo = "/api/desk" });
    }

    private static Task<StartAppKit> StartAsync(TestDb db) => StartAppKit.StartAsync(db,
        options: o => o with { Desk = new DeskOptions(), Connect = StartAppHost.ConnectDemo },
        map: app => app.MapPages(t => t == typeof(GridProbePage), typeof(DeskFoldersTests).Assembly));

    private static async Task<string> Seen(StartAppKit kit, TestPerson who) =>
        await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/probe-grid", who.Token, extraCookie: "startapp_dev=" + Device), TestContext.Current.CancellationToken));

    private static async Task<HttpStatusCode> Json(StartAppKit kit, TestPerson who, string json)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/desk") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token + "; startapp_dev=" + Device);
        r.Headers.Add("Origin", kit.Origin);
        r.Headers.Add("X-Base", "1");
        return (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).StatusCode;
    }

    private static async Task<HttpStatusCode> Form(StartAppKit kit, TestPerson who, params (string, string)[] fields) =>
        (await kit.Client.SendAsync(kit.Post("/probe-grid", who, who.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))), TestContext.Current.CancellationToken)).StatusCode;

    // jsonb keeps its own order of keys and spaces: compare the value, not the text
    private static string? Canon(string? json) => json is null ? null : Sorted(System.Text.Json.Nodes.JsonNode.Parse(json))!.ToJsonString();

    private static System.Text.Json.Nodes.JsonNode? Sorted(System.Text.Json.Nodes.JsonNode? n) => n switch
    {
        System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(a.Select(Sorted).ToArray()),
        _ => n?.DeepClone(),
    };

    private static async Task<string?> Stored(StartAppKit kit, TestPerson who, string key) =>
        Canon(await kit.Db.ScalarAsync<string?>("select max(value::text) from user_settings where user_id = $1 and key = $2", who.Id, key));

    // the folders of a rendered page as "name:app,app", from the buttons of the grid and their panels
    private static string[] FoldersIn(string html)
    {
        var start = html.IndexOf("class=\"d-start", StringComparison.Ordinal);
        var grid = Regex.Replace(html[start..html.IndexOf("</b-desk>", start, StringComparison.Ordinal)], "<template.*?</template>", "", RegexOptions.Singleline);
        return [.. Regex.Matches(grid, "<div class=\"fo\"[^>]*><div class=\"ft\">([^<]*)</div><div class=\"tiles\">(.*?)</div>", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value + ":" + string.Join(",", Regex.Matches(m.Groups[2].Value, "data-app=\"([^\"]+)\"").Select(a => a.Groups[1].Value)))];
    }

    private static string? Normalize(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return DeskRules.All.Single(r => r.Key == "desk.folders").Normalize(doc.RootElement.Clone());
    }

    // ---- the rules ----

    [Fact]
    public void An_app_is_in_at_most_one_folder_and_the_limits_stay()
    {
        Assert.Null(Normalize("[{\"name\":\"A\",\"apps\":[\"x\",\"y\"]},{\"name\":\"B\",\"apps\":[\"y\",\"z\"]}]"));          // y twice
        Assert.NotNull(Normalize("[{\"name\":\"A\",\"apps\":[\"x\",\"y\"]},{\"name\":\"B\",\"apps\":[\"z\",\"w\"]}]"));
        Assert.Equal(20, DeskRules.MaxFolders);
        Assert.Equal(24, DeskRules.MaxFolderApps);
        Assert.Equal(40, DeskRules.MaxFolderName);
    }

    [Fact]
    public async Task A_folder_change_moves_an_app_out_of_its_old_folder_and_a_folder_of_one_app_dissolves()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");

        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"folder\",\"name\":\"Work\",\"apps\":[\"todo\",\"calendar\",\"notes\"]}"));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"folder\",\"name\":\"Play\",\"apps\":[\"notes\",\"files\"]}"));        // notes moves
        Assert.Equal(Canon("[{\"name\":\"Work\",\"apps\":[\"todo\",\"calendar\"]},{\"name\":\"Play\",\"apps\":[\"notes\",\"files\"]}]"), await Stored(kit, person, "desk.folders"));
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"folder\",\"name\":\"Work\",\"apps\":[\"todo\"]}"));              // one app left: no folder
        Assert.Equal(Canon("[{\"name\":\"Play\",\"apps\":[\"notes\",\"files\"]}]"), await Stored(kit, person, "desk.folders"));
        // a rename keeps the place of the folder
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"folder\",\"was\":\"Play\",\"name\":\"Fun\",\"apps\":[\"notes\",\"files\"]}"));
        Assert.Equal(Canon("[{\"name\":\"Fun\",\"apps\":[\"notes\",\"files\"]}]"), await Stored(kit, person, "desk.folders"));
    }

    [Fact]
    public async Task The_script_sends_all_folders_at_once_the_server_tidies_them_and_the_order_of_the_favourites_is_kept()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");

        // todo is in two folders (the first keeps it), "Lone" has one app (dissolves), the rest stays
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person,
            "{\"kind\":\"folders\",\"folders\":[{\"name\":\"A\",\"apps\":[\"todo\",\"calendar\"]},{\"name\":\"B\",\"apps\":[\"todo\",\"notes\",\"files\"]},{\"name\":\"Lone\",\"apps\":[\"docker\"]}]}"));
        Assert.Equal(Canon("[{\"name\":\"A\",\"apps\":[\"todo\",\"calendar\"]},{\"name\":\"B\",\"apps\":[\"notes\",\"files\"]}]"), await Stored(kit, person, "desk.folders"));
        // the same name twice, a name too long, too many folders: refused, nothing written
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"folders\",\"folders\":[{\"name\":\"A\",\"apps\":[\"a1\",\"a2\"]},{\"name\":\"a\",\"apps\":[\"b1\",\"b2\"]}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"folders\",\"folders\":[{\"name\":\"" + new string('n', 41) + "\",\"apps\":[\"a1\",\"a2\"]}]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Json(kit, person, "{\"kind\":\"folders\"}"));
        Assert.Equal(Canon("[{\"name\":\"A\",\"apps\":[\"todo\",\"calendar\"]},{\"name\":\"B\",\"apps\":[\"notes\",\"files\"]}]"), await Stored(kit, person, "desk.folders"));

        // the order of the favourites: the same apps, another order; an app that is no favourite is not added by it
        await Json(kit, person, "{\"kind\":\"favourite\",\"value\":\"todo\"}");
        await Json(kit, person, "{\"kind\":\"favourite\",\"value\":\"notes\"}");
        await Json(kit, person, "{\"kind\":\"favourite\",\"value\":\"files\"}");
        Assert.Equal(HttpStatusCode.NoContent, await Json(kit, person, "{\"kind\":\"order\",\"apps\":[\"files\",\"todo\",\"docker\",\"notes\"]}"));
        Assert.Equal(Canon("[\"files\",\"todo\",\"notes\"]"), await Stored(kit, person, "desk.favourites"));
    }

    // ---- without script ----

    [Fact]
    public async Task Without_script_a_folder_is_made_renamed_emptied_and_deleted_by_forms_and_the_grid_shows_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");

        Assert.Empty(FoldersIn(await Seen(kit, person)));
        // create: a name and the chosen apps
        Assert.InRange((int)await Form(kit, person, ("kind", "folder"), ("name", "Work"), ("apps", "todo"), ("apps", "calendar")), 300, 399);
        Assert.Equal(["Work:todo,calendar"], FoldersIn(await Seen(kit, person)));
        // join: the form of the folder holds exactly the apps that are checked
        await Form(kit, person, ("kind", "folder"), ("was", "Work"), ("name", "Work"), ("apps", "todo"), ("apps", "calendar"), ("apps", "notes"));
        Assert.Equal(["Work:todo,calendar,notes"], FoldersIn(await Seen(kit, person)));
        // rename
        await Form(kit, person, ("kind", "folder"), ("was", "Work"), ("name", "Office"), ("apps", "todo"), ("apps", "calendar"), ("apps", "notes"));
        Assert.Equal(["Office:todo,calendar,notes"], FoldersIn(await Seen(kit, person)));
        // take an app out
        await Form(kit, person, ("kind", "folder"), ("was", "Office"), ("name", "Office"), ("apps", "todo"), ("apps", "calendar"));
        Assert.Equal(["Office:todo,calendar"], FoldersIn(await Seen(kit, person)));
        // one app left: the folder is gone
        await Form(kit, person, ("kind", "folder"), ("was", "Office"), ("name", "Office"), ("apps", "todo"));
        Assert.Empty(FoldersIn(await Seen(kit, person)));
        // delete
        await Form(kit, person, ("kind", "folder"), ("name", "Work"), ("apps", "todo"), ("apps", "calendar"));
        await Form(kit, person, ("kind", "folder"), ("was", "Work"), ("name", "Work"), ("delete", "1"), ("apps", "todo"), ("apps", "calendar"));
        Assert.Empty(FoldersIn(await Seen(kit, person)));
        Assert.Equal(Canon("[]"), await Stored(kit, person, "desk.folders"));
    }

    [Fact]
    public async Task The_folder_forms_carry_the_form_token_and_a_post_without_it_or_from_another_origin_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        await Form(kit, person, ("kind", "folder"), ("name", "Work"), ("apps", "todo"), ("apps", "calendar"));

        var html = await Seen(kit, person);
        var start = html.IndexOf("class=\"d-start", StringComparison.Ordinal);
        var grid = Regex.Replace(html[start..html.IndexOf("</b-desk>", start, StringComparison.Ordinal)], "<template.*?</template>", "", RegexOptions.Singleline);
        // the form of the folder (in its panel) and the form for a new folder: method post, the token, the kind, a text field of at most 40 and a box for every app
        var forms = Regex.Matches(grid, "<form[^>]*method=\"post\"[^>]*>(?:(?!</form>).)*name=\"kind\" value=\"folder\"(?:(?!</form>).)*</form>", RegexOptions.Singleline).Select(m => m.Value).ToList();
        Assert.Equal(2, forms.Count);
        Assert.All(forms, f => Assert.Contains("name=\"_token\"", f));
        Assert.All(forms, f => Assert.Contains("maxlength=\"40\"", f));
        Assert.All(forms, f => Assert.Equal(Apps.Length, Regex.Matches(f, "type=\"checkbox\" name=\"apps\"").Count));
        Assert.Contains("name=\"was\" value=\"Work\"", forms[0]);

        // no token, and a foreign origin: refused, and nothing changed
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/probe-grid", person, null, [new("kind", "folder"), new("name", "Evil"), new("apps", "todo"), new("apps", "files")]), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/probe-grid", person, person.FormToken, [new("kind", "folder"), new("name", "Evil"), new("apps", "todo"), new("apps", "files")], origin: "http://evil.example"), ct)).StatusCode);
        Assert.Equal(["Work:todo,calendar"], FoldersIn(await Seen(kit, person)));
    }

    [Fact]
    public async Task The_grid_of_a_desktop_is_the_element_of_the_script_with_its_words_and_the_address_to_save_to_and_a_plain_grid_is_not()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        await Form(kit, person, ("kind", "folder"), ("name", "Work"), ("apps", "todo"), ("apps", "calendar"));
        var html = await Seen(kit, person);

        Assert.Contains("<b-grid", html);
        Assert.Contains("data-save=\"/api/desk\"", html);
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/Grid\.js""", html);
        Assert.Matches("data-folder-name=\"Folder\"", html);                 // the default name of a new folder, a text of the page (I18N-01)
        Assert.Matches(@"<a class=""tl""[^>]* data-app=""todo""", html);     // every tile names its app, the script reads nothing else
        foreach (var lang in new[] { "en", "de" })
            foreach (var key in new[] { "grid.folder_new", "grid.new_folder", "grid.edit_folder", "grid.folder_name", "grid.folder_apps", "grid.folder_save", "grid.folder_delete", "grid.folder_make", "grid.picked", "grid.moved" })
                Assert.Matches("(?m)^" + Regex.Escape(key) + " = .+$", Repo.Read("src", "Base.Ui", "Texts", lang + ".txt"));

        // the catalogue's plain grid (no desk behind it) has neither the script nor the forms
        var plain = HtmlWriterTests.Render((ref Html h) => new AppGrid(Apps, DeskState.Empty, null, "/").Write(ref h), HtmlWriterTests.Texts([("grid.search", "Search"), ("grid.search_go", "Go")]));
        Assert.DoesNotContain("<b-grid", plain);
        Assert.DoesNotContain("<form class=\"stack\"", plain);
    }

    // ---- the script ----

    [Fact]
    public void The_script_of_the_grid_is_a_custom_element_that_writes_no_markup_from_text_and_posts_only_the_two_settings_it_owns()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "AppGrid", "Grid.js");
        Assert.Contains("customElements.define('b-grid'", script);
        Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(|new Function", script);
        Assert.Contains("'X-Base': '1'", script);
        Assert.Contains("this.dataset.save", script);                          // the address is what the server wrote, never a string of the script
        Assert.Contains("kind: 'folders'", script);
        Assert.Contains("kind: 'order'", script);
        Assert.DoesNotContain("kind: 'windows'", script);
        Assert.Contains("pointerdown", script);                                // mouse and touch are one code path (pointer events)
        Assert.Contains("keydown", script);                                    // the keyboard way
        var rule = Repo.Read("tests", "Base.Tests", "RuleFileTests.cs");
        Assert.Contains("Components/AppGrid/Grid.js", rule);                   // the list of scripts that fetch names it, with its reason
    }
}
