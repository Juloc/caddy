using System.Net;
using Base.Data;
using Base.Service;
using Base.Ui;
using Microsoft.AspNetCore.Builder;

namespace Base.Tests;

/// <summary>
/// The workspace exception of PAGE-01 (2.0, decision 389): exactly four things are script by nature (an app's desktop, a remote picture, a terminal, a file explorer), a page that shows one names it in its
/// attribute, and without script each still shows a working first state. Everything else stays a page that works without script.
/// </summary>
public partial class ScriptPartsTests
{
    private static readonly WorkspaceLink[] AppLinks = [new("http://app-a.example/", new Text("App A"), NewTab: true), new("http://app-b.example/", new Text("App B"), NewTab: true)];
    private static readonly WorkspaceLink[] Around = [new("/settings", new Text("Settings"))];

    [Page("/probe-ws-desktop", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class WsDesktopPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Desktop, new WorkspaceLinks(AppLinks))); }
    }

    [Page("/probe-ws-remote", Permissions.Session, Workspace = Workspace.Remote)]
    public sealed class WsRemotePage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Remote, links: Around)); }
    }

    [Page("/probe-ws-terminal", Permissions.Session, Workspace = Workspace.Terminal)]
    public sealed class WsTerminalPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Terminal, links: Around)); }
    }

    [Page("/probe-ws-files", Permissions.Session, Workspace = Workspace.Files)]
    public sealed class WsFilesPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Files, links: Around)); }
    }

    /// <summary>Shows a workspace and does not name it: a page that is no workspace may not need script.</summary>
    [Page("/probe-ws-unnamed", Permissions.Session)]
    public sealed class WsUnnamedPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Terminal, links: Around)); }
    }

    /// <summary>Names one workspace and shows another.</summary>
    [Page("/probe-ws-wrong", Permissions.Session, Workspace = Workspace.Files)]
    public sealed class WsWrongPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) { page.Title("settings.title"); page.Add(new WorkspaceStart(Workspace.Remote, links: Around)); }
    }

    private static readonly Type[] WsProbes = [typeof(WsDesktopPage), typeof(WsRemotePage), typeof(WsTerminalPage), typeof(WsFilesPage), typeof(WsUnnamedPage), typeof(WsWrongPage)];

    private static Task<StartAppKit> StartWorkspaceAsync(TestDb db) => StartAppKit.StartAsync(db,
        map: app => app.MapPages(t => WsProbes.Contains(t), typeof(ScriptPartsTests).Assembly));

    [Fact]
    public async Task Only_a_page_that_names_one_of_the_four_workspaces_may_need_script()
    {
        // the four, and no others
        Assert.Equal(["Desktop", "Remote", "Terminal", "Files"], Enum.GetNames<Workspace>());
        // a page that names none is no workspace
        Assert.False(new PageAttribute("/x", Permissions.Session).IsWorkspace);
        Assert.True(new PageAttribute("/x", Permissions.Session) { Workspace = Workspace.Files }.IsWorkspace);

        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWorkspaceAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");
        // a page that names its workspace shows it
        foreach (var name in new[] { "desktop", "remote", "terminal", "files" })
            Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/probe-ws-" + name, member)).Response.StatusCode);
        // a page that shows a workspace without naming it, or names another one, is a fault of the code: the answer is an error, never a page
        Assert.Equal(HttpStatusCode.InternalServerError, (await kit.VisitAsync("/probe-ws-unnamed", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await kit.VisitAsync("/probe-ws-wrong", member)).Response.StatusCode);
    }

    [Fact]
    public async Task A_workspace_without_script_shows_its_first_state_with_working_links()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartWorkspaceAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        // the desktop: its apps as links, each opening in its own tab
        var (desktop, dHtml) = await kit.VisitAsync("/probe-ws-desktop", member);
        Assert.Equal("desktop", desktop.Headers.GetValues("X-Base-Workspace").Single());
        Assert.Contains("data-workspace=\"desktop\"", dHtml);
        Assert.Contains("<a href=\"http://app-a.example/\" target=\"_blank\" rel=\"noopener noreferrer\">App A</a>", dHtml);
        Assert.Contains("href=\"http://app-b.example/\"", dHtml);
        Assert.DoesNotContain("class=\"notice", dHtml);                    // the desktop has a first state of its own: nothing says it is broken

        // the other three: a notice that they need script and a link to the server page around them, which opens
        foreach (var key in new[] { "remote", "terminal", "files" })
        {
            var (response, html) = await kit.VisitAsync("/probe-ws-" + key, member);
            Assert.Equal(key, response.Headers.GetValues("X-Base-Workspace").Single());
            Assert.Contains($"data-workspace=\"{key}\"", html);
            Assert.Contains("class=\"notice", html);
            Assert.Contains("needs script", StartAppKit.Plain(html));
            Assert.Contains("<a href=\"/settings\">Settings</a>", html);
        }
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/settings", member)).Response.StatusCode);
        // a page that is no workspace carries no mark
        Assert.False((await kit.VisitAsync("/settings", member)).Response.Headers.Contains("X-Base-Workspace"));
    }
}
