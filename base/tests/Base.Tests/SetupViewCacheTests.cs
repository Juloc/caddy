using Base.Core;
using Base.Ui;
using Base.Web;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The 30 s cache of the setup view (<see cref="SetupService.ViewCacheFor"/>) answers the banner of every page of an app that declares a guided setup. The page that finds it run out pays the refill
/// in its own trips: this is why an app's PageBudgetTests (which asks many pages over more than 30 s) counted one trip too many on one page, a different one each run.
/// </summary>
public class SetupViewCacheTests
{
    private static async Task<StartAppKit> StartAsync(TestDb db) => await StartAppKit.StartAsync(db, options: o => o with
    {
        Setup = [new("alpha", new Localized("Alpha job", "Alpha-Aufgabe"), null, "/settings", true, _ => ValueTask.FromResult(false))],
    });

    [Fact]
    public async Task The_refill_of_the_30_second_cache_is_counted_apart_so_a_page_costs_the_same_on_every_run()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var admin = await kit.AddPersonAsync("root", "admin");
        const string Own = "calls=0, trips=1, statements=1, wtrips=0, wstatements=0";      // the caller, nothing else: /about reads nothing of its own

        var first = await kit.Client.SendAsync(kit.Get("/about", admin.Token), TestContext.Current.CancellationToken);       // fills the cache
        Assert.Equal(Own, StartAppKit.Numbers(first));
        Assert.True(first.Headers.Contains("X-Base-Refill"));
        var warm = await kit.Client.SendAsync(kit.Get("/about", admin.Token), TestContext.Current.CancellationToken);
        Assert.Equal(Own, StartAppKit.Numbers(warm));
        Assert.False(warm.Headers.Contains("X-Base-Refill"));

        kit.Accounts.Clock.Advance(SetupService.ViewCacheFor - TimeSpan.FromSeconds(1));
        Assert.False((await kit.Client.SendAsync(kit.Get("/about", admin.Token), TestContext.Current.CancellationToken)).Headers.Contains("X-Base-Refill"));       // still inside the 30 s

        kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(2));
        var refill = await kit.Client.SendAsync(kit.Get("/about", admin.Token), TestContext.Current.CancellationToken);        // run out: this page refills it
        Assert.Equal(Own, StartAppKit.Numbers(refill));                  // the page's own trips are the same as on a warm run
        Assert.True(refill.Headers.Contains("X-Base-Refill"));     // the refill is shown, apart
    }
}
