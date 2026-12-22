using Base.Ui;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// An app's card on the person page (<see cref="IPersonCard"/>, decision 866): it shows below base's card for the person it was loaded for, a card that returns null shows nothing, and a card that throws is left out while base's own actions stay.
/// Through the start app with a throwaway database.
/// </summary>
public sealed class PersonCardTests
{
    private sealed class AppCard(bool fails = false) : IPersonCard
    {
        public List<Guid> Asked { get; } = [];

        public ValueTask<IComponent?> LoadAsync(PageContext c, Guid personId)
        {
            Asked.Add(personId);
            if (fails) throw new InvalidOperationException("made-up failure");
            return ValueTask.FromResult<IComponent?>(new Card(null, new Text("app-card-for-" + personId.ToString("N"))));
        }
    }

    private sealed class NoCard : IPersonCard
    {
        public ValueTask<IComponent?> LoadAsync(PageContext c, Guid personId) => ValueTask.FromResult<IComponent?>(null);
    }

    [Fact]
    public async Task The_card_of_the_app_shows_for_the_person_and_one_that_fails_is_left_out()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var card = new AppCard();
        var failing = new AppCard(fails: true);
        await using var kit = await StartAppKit.StartAsync(db, configure: b =>
        {
            b.Services.AddSingleton<IPersonCard>(failing);
            b.Services.AddSingleton<IPersonCard>(new NoCard());
            b.Services.AddSingleton<IPersonCard>(card);
        });
        var admin = await kit.AddRealPersonAsync("root", "admin");
        var mia = await kit.AddPersonAsync("mia", "member");

        var html = (await kit.VisitAsync($"/people/{mia.Id}", admin.Who)).Html;
        Assert.Contains("app-card-for-" + mia.Id.ToString("N"), html);
        Assert.Contains($"/people/{mia.Id}/block", html);            // base's own actions stay although one card failed
        Assert.Equal([mia.Id], card.Asked);
        Assert.Equal([mia.Id], failing.Asked);
        // the card stands after base's card with the facts
        Assert.True(html.IndexOf($"/people/{mia.Id}/history", StringComparison.Ordinal) < html.IndexOf("app-card-for-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_card_is_loaded_for_someone_without_the_right_or_for_a_person_who_does_not_exist()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var card = new AppCard();
        await using var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton<IPersonCard>(card));
        var admin = await kit.AddRealPersonAsync("root", "admin");
        var mia = await kit.AddRealPersonAsync("mia", "member");
        var ann = await kit.AddPersonAsync("ann", "member");

        var refused = await kit.VisitAsync($"/people/{ann.Id}", mia.Who);
        Assert.DoesNotContain("app-card-for-", refused.Html);
        var missing = await kit.VisitAsync($"/people/{Guid.NewGuid()}", admin.Who);
        Assert.DoesNotContain("app-card-for-", missing.Html);
        Assert.Empty(card.Asked);
    }
}
