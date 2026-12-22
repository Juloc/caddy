using System.Net;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Builder;

namespace Base.Tests;

/// <summary>A page with <c>WithoutHead()</c> writes its own heading: the shell's first row writes no title for it (so it stands once); a normal page still gets it, and the document title stays.</summary>
public class WithoutHeadTests
{
    [Page("/probe-headless", Permissions.Session)]
    public sealed class HeadlessProbePage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) => page.Title("settings.title").WithoutHead();
    }

    [Page("/probe-headed", Permissions.Session)]
    public sealed class HeadedProbePage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) => page.Title("settings.title");
    }

    [Fact]
    public async Task A_page_without_a_head_writes_no_shell_title_and_a_normal_page_still_does()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, map: app => app.MapPages(t => t == typeof(HeadlessProbePage) || t == typeof(HeadedProbePage), typeof(WithoutHeadTests).Assembly));
        var person = await kit.AddPersonAsync("Test Person", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var headless = await kit.Client.SendAsync(kit.Get("/probe-headless", person.Token), ct);
        Assert.Equal(HttpStatusCode.OK, headless.StatusCode);
        var headlessHtml = await headless.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("shell-title", headlessHtml.Split("<body", 2)[1]);
        Assert.Contains("<title>", headlessHtml);                       // the document title stays

        var headed = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/probe-headed", person.Token), ct));
        Assert.Contains("class=\"shell-title\"", headed);
    }
}
