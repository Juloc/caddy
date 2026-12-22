using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The badges of the menu on every page, from the app's memory: each place the person may open is asked once per page, a page's own badge wins, a place the person may not open is never asked, and a failing provider never breaks a page.</summary>
public class MenuBadgeProviderTests
{
    private sealed class Memory : IMenuBadges
    {
        public readonly List<string> Asked = [];
        public bool Fail;
        public MenuBadge For(Place place, Caller caller)
        {
            lock (Asked) Asked.Add(place.Path);
            if (Fail) throw new InvalidOperationException("broken");
            return place.Path == "/ask" ? MenuBadge.Of(7) : MenuBadge.None;
        }
    }

    [Fact]
    public async Task A_provider_gives_the_badge_on_every_page_only_for_places_the_person_may_open()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var memory = new Memory();
        await using var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton<IMenuBadges>(memory));
        var member = await kit.AddPersonAsync("mia", "member");
        var guest = await kit.AddPersonAsync("gus", "guest");              // a role with no permission at all

        var (response, html) = await kit.VisitAsync("/settings", member);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<span aria-hidden=\"true\">7</span>", html);                 // on a page that gave no badge itself
        Assert.Contains("7 Needs attention", html);

        lock (memory.Asked) memory.Asked.Clear();
        var (_, guestHtml) = await kit.VisitAsync("/settings", guest);
        Assert.DoesNotContain("nav-badge", guestHtml);
        lock (memory.Asked) Assert.DoesNotContain("/ask", memory.Asked);              // the place he may not open is never asked
        memory.Fail = true;
        var (broken, afterFail) = await kit.VisitAsync("/settings", member);
        Assert.Equal(System.Net.HttpStatusCode.OK, broken.StatusCode);                  // a failing provider shows no badge and breaks nothing
        Assert.DoesNotContain("nav-badge", afterFail);
    }
}
