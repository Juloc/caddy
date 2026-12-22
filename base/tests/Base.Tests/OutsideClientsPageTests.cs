using System.Net;
using Base.Accounts;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The page of the outside clients (decision 381): who may open and post, that a secret is never written back, that saving needs a fresh proof, and that an empty secret keeps the stored one.</summary>
public class OutsideClientsPageTests
{
    private const string Page = "/settings/outside";
    private const string Secret = "unit-test-secret-value-1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestPerson Anna, Ben;

        public static async Task<World> CreateAsync()
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => o with { Outside = new OutsideOptions([OutsideProviders.Google(["https://scope.example/a"], "/settings/google", (_, _) => Task.FromResult<OutsideIdentity?>(null), "items.write")]) });
            var w = new World { Db = db, Kit = kit, Anna = await kit.AddPersonAsync("anna", "admin"), Ben = await kit.AddPersonAsync("ben", "member") };
            return w;
        }

        /// <summary>What the form of the page posts: its Save button names the purpose and is the confirmation (decision 465).</summary>
        public Task<(HttpResponseMessage Response, string Html)> SaveAsync(string id, string secret) =>
            Kit.SendFormAsync(Page, Anna, ("do", "save:google"), ("google_client_id", id), ("google_secret", secret), ("_confirms", "outside.client"));
        /// <summary>The same post without the press (a form that does not name the purpose).</summary>
        public Task<(HttpResponseMessage Response, string Html)> SaveUnpressedAsync(string id, string secret) =>
            Kit.SendFormAsync(Page, Anna, ("do", "save:google"), ("google_client_id", id), ("google_secret", secret));
        public Task<OutsideClientRow?> StoredAsync() => Kit.App.Services.GetRequiredService<OutsideStore>().GetClientAsync("google", Ct);

        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    [Fact]
    public async Task Only_whoever_holds_the_settings_permission_opens_or_posts()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(Page, w.Ben)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync(Page, w.Ben, ("do", "save:google"), ("google_client_id", "c1.example"), ("google_secret", Secret))).Response.StatusCode);
        Assert.Null(await w.StoredAsync());
        var (page, html) = await w.Kit.VisitAsync(Page, w.Anna);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("/outside/google/callback", html);
        Assert.Contains("href=\"" + Page + "\"", (await w.Kit.VisitAsync("/settings/connections", w.Anna)).Html);
    }

    [Fact]
    public async Task The_secret_is_never_shown_and_an_empty_secret_keeps_the_stored_one()
    {
        await using var w = await World.CreateAsync();
        var (first, firstHtml) = await w.SaveAsync("c1.example", Secret);
        Assert.Equal(HttpStatusCode.SeeOther, first.StatusCode);
        Assert.DoesNotContain(Secret, firstHtml);
        Assert.DoesNotContain(Secret, await w.Db.ScalarAsync<string>("select secret_sealed from outside_clients"));
        var shown = (await w.Kit.VisitAsync(Page, w.Anna)).Html;
        Assert.DoesNotContain(Secret, shown);
        Assert.Contains("c1.example", shown);
        Assert.Contains("A secret is stored", shown);
        // the id alone changes: the stored secret stays
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SaveAsync("c2.example", "")).Response.StatusCode);
        var stored = (await w.StoredAsync())!;
        Assert.Equal(("c2.example", Secret), (stored.ClientId, stored.ClientSecret));
        // a first save without a secret is refused
        await w.Db.ExecAsync("delete from outside_clients");
        var (refused, html) = await w.SaveAsync("c3.example", "");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Null(await w.StoredAsync());
        Assert.DoesNotContain(Secret, html);
    }

    [Fact]
    public async Task Saving_without_the_press_asks_Really_on_the_same_page_and_the_press_stores_the_client_at_once()
    {
        await using var w = await World.CreateAsync();
        await w.Db.ExecAsync("update sessions set confirmed_at = null");                        // nothing decides on the sign-in time (AUTH-15)
        Assert.Contains("name=\"_confirms\" value=\"outside.client\"", (await w.Kit.VisitAsync(Page, w.Anna)).Html);        // the form names the purpose: Save is the confirmation (decision 465)
        // a form that does not name it: the same page asks "Really?", no detour, nothing is stored
        var (response, html) = await w.SaveUnpressedAsync("c1.example", Secret);
        Assert.True(StartAppKit.IsReally(response, html));
        Assert.Null(response.Headers.Location);
        Assert.Null(await w.StoredAsync());
        // the press of the question runs the step and goes where the form said
        var pressed = await w.Kit.PressReallyAsync(w.Anna, html);
        Assert.Equal(HttpStatusCode.SeeOther, pressed.Response.StatusCode);
        Assert.Equal(Page, StartAppKit.Location(pressed.Response));
        Assert.NotNull(await w.StoredAsync());
    }

    [Fact]
    public async Task The_save_button_is_the_confirmation_one_press_stores_the_client_without_any_question()
    {
        await using var w = await World.CreateAsync();
        var (response, html) = await w.SaveAsync("c1.example", Secret);
        Assert.Equal(Page, StartAppKit.Location(response));
        Assert.False(StartAppKit.IsReally(response, html));
        Assert.NotNull(await w.StoredAsync());
        // the press serves one save: a second post without it asks again
        var (second, secondHtml) = await w.SaveUnpressedAsync("c2.example", "");
        Assert.True(StartAppKit.IsReally(second, secondHtml));
        Assert.Equal("c1.example", (await w.StoredAsync())!.ClientId);
    }
}
