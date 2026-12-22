using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The Google client of the linked hub (decision 857, JulOS decision 144) against the small door of the tests (<see cref="TestGoogleHub"/>): the own client always wins, no call without a link or without the right and the very key of the connect,
/// the copy sealed and replaced by a new version, the refusals that drop it and the failures that keep it, the pace of the calls, a redirect never followed, the secret never in a log or a page, the setup step, the source on the page and the right
/// the app asks for. The hub itself (JulOS) is not under test: a run against the real hub is a manual check.
/// </summary>
public class OutsideHubClientTests
{
    private const string OwnId = "own-client.example", OwnSecret = "OWN-CLIENT-SECRET-VALUE";
    private const string Page = "/settings/outside";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OutsideProvider Google() => OutsideProviders.Google(["https://scope.example/a"], "/settings/google", (_, _) => Task.FromResult<OutsideIdentity?>(null), "items.write");

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestGoogleHub Hub;
        public required TestPerson Anna;
        public ManualTime Clock => Kit.Accounts.Clock;
        public T Get<T>() where T : notnull => Kit.App.Services.GetRequiredService<T>();
        public OutsideClientResolver Resolver => Get<OutsideClientResolver>();
        public OutsideStore Store => Get<OutsideStore>();

        public static async Task<World> CreateAsync(bool google = true, string[]? scopes = null)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => google ? o with { Outside = new OutsideOptions([Google()]) } : o);
            var w = new World { Db = db, Kit = kit, Hub = await TestGoogleHub.StartAsync(), Anna = await kit.AddPersonAsync("anna", "admin") };
            if (scopes is not null) await w.ConnectAsync(scopes);
            return w;
        }

        /// <summary>This app holds the hub's key as a connect makes it (the key store and the connection row with the key's hash), with these rights.</summary>
        public async Task ConnectAsync(string[]? scopes = null, string key = TestGoogleHub.Key)
        {
            await Get<HubKeyStore>().SaveAsync(Hub.Url, null, key, Ct);
            await using var tx = await SqlTx.BeginAsync(Get<DataSources>().Write, Ct);
            await Get<AppConnectionStore>().SaveAsync(tx, Hub.Url, "hub", "Test Hub", Hub.Url, null, scopes ?? ["signin", "google"], "app-1", null, null, null, ConnectRules.Hash(key), null, null, Ct);
            await tx.CommitAsync(Ct);
        }

        public Task<ResolvedOutsideClient?> ResolveAsync() => Resolver.ResolveAsync("google", Ct);

        public Task<string> SealedAsync() => Db.ScalarAsync<string>("select coalesce((select secret_sealed from outside_clients where provider = 'google-hub'), '')");

        public Task<long> RowsAsync(string provider) => Db.ScalarAsync<long>("select count(*) from outside_clients where provider = $1", provider);

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- who is asked, and when not ----

    [Fact]
    public async Task The_own_client_wins_and_then_the_hub_is_never_asked()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        await w.Store.SetClientAsync("google", OwnId, OwnSecret, Ct);
        var used = (await w.ResolveAsync())!;
        Assert.Equal(OutsideClientSource.Own, used.Source);
        Assert.Equal((OwnId, OwnSecret), (used.Client.ClientId, used.Client.ClientSecret));
        Assert.Empty(w.Hub.Calls);
        // the own client goes: the hub's takes its place
        Assert.True(await w.Store.RemoveClientAsync("google", Ct));
        used = (await w.ResolveAsync())!;
        Assert.Equal(OutsideClientSource.Hub, used.Source);
        Assert.Equal((TestGoogleHub.ClientId, TestGoogleHub.ClientSecret), (used.Client.ClientId, used.Client.ClientSecret));
        // and an own client stored again wins again, with the hub's copy still there
        await w.Store.SetClientAsync("google", OwnId, OwnSecret, Ct);
        Assert.Equal(OutsideClientSource.Own, (await w.ResolveAsync())!.Source);
        Assert.Single(w.Hub.Calls);
    }

    [Fact]
    public async Task Without_a_link_nothing_is_asked_and_no_client_is_found()
    {
        await using var w = await World.CreateAsync();
        Assert.Null(await w.ResolveAsync());
        Assert.Empty(w.Hub.Calls);
    }

    [Fact]
    public async Task Without_the_right_or_with_another_key_nothing_is_asked_and_a_copy_is_dropped()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);                      // linked, but not with the right google
        Assert.Null(await w.ResolveAsync());
        Assert.Empty(w.Hub.Calls);

        await w.ConnectAsync(["signin", "google"]);
        Assert.NotNull(await w.ResolveAsync());
        Assert.Single(w.Hub.Calls);
        Assert.Equal(1, await w.RowsAsync("google-hub"));

        // the connection loses the right: no use of the copy, no call, and the copy is gone
        await w.ConnectAsync(["signin"]);
        w.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(await w.ResolveAsync());
        Assert.Single(w.Hub.Calls);
        Assert.Equal(0, await w.RowsAsync("google-hub"));

        // a key pasted by hand since the connect is not the key the connect stored: no right
        await w.ConnectAsync(["signin", "google"]);
        await w.Get<HubKeyStore>().SaveAsync(w.Hub.Url, null, "another-key-0000-bbbb", Ct);
        Assert.Null(await w.ResolveAsync());
        Assert.Single(w.Hub.Calls);
    }

    [Fact]
    public async Task An_app_without_the_google_provider_never_asks()
    {
        await using var w = await World.CreateAsync(google: false, scopes: ["signin", "google"]);
        Assert.Null(await w.Resolver.ResolveAsync("google", Ct));
        Assert.Empty(w.Hub.Calls);
    }

    // ---- what is asked and what is kept ----

    [Fact]
    public async Task The_call_is_a_get_with_the_key_as_Bearer_and_the_copy_is_sealed_at_rest_and_found_again()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        var used = (await w.ResolveAsync())!;
        Assert.Equal(OutsideClientSource.Hub, used.Source);
        var call = Assert.Single(w.Hub.Calls);
        Assert.Equal(("GET", "Bearer " + TestGoogleHub.Key), (call.Method, call.Authorization));
        var sealedText = await w.SealedAsync();
        Assert.NotEmpty(sealedText);
        Assert.DoesNotContain(TestGoogleHub.ClientSecret, sealedText);
        Assert.Equal(0, await w.RowsAsync("google"));                                                    // never in the row of the own client
        Assert.Equal(TestGoogleHub.ClientSecret, (await w.Store.GetClientAsync(OutsideStore.HubRow("google"), Ct))!.ClientSecret);
        // the copy is used until it is due; the hub is not asked at every use
        for (var i = 0; i < 5; i++) Assert.NotNull(await w.ResolveAsync());
        w.Clock.Advance(OutsideHubClient.RefreshEvery - TimeSpan.FromMinutes(1));
        Assert.NotNull(await w.ResolveAsync());
        Assert.Single(w.Hub.Calls);
    }

    [Fact]
    public async Task A_new_version_replaces_the_copy_and_an_unchanged_one_does_not_touch_it()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        await w.ResolveAsync();
        var before = await w.SealedAsync();
        w.Clock.Advance(OutsideHubClient.RefreshEvery + TimeSpan.FromSeconds(1));
        Assert.Equal(TestGoogleHub.ClientSecret, (await w.ResolveAsync())!.Client.ClientSecret);
        Assert.Equal(2, w.Hub.Calls.Count);
        Assert.Equal(before, await w.SealedAsync());                                                     // same version: the row was not written again

        w.Hub.Version = 2; w.Hub.Id = "hub-client-2.example"; w.Hub.Secret = "SECOND-HUB-SECRET";
        w.Clock.Advance(OutsideHubClient.RefreshEvery + TimeSpan.FromSeconds(1));
        var used = (await w.ResolveAsync())!;
        Assert.Equal(("hub-client-2.example", "SECOND-HUB-SECRET"), (used.Client.ClientId, used.Client.ClientSecret));
        Assert.NotEqual(before, await w.SealedAsync());
        Assert.DoesNotContain("SECOND-HUB-SECRET", await w.SealedAsync());
        Assert.Equal(1, await w.RowsAsync("google-hub"));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task A_refusal_of_the_hub_drops_the_copy_and_waits_before_asking_again(int status)
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        Assert.NotNull(await w.ResolveAsync());
        w.Hub.Answer = (_, _) => status == 404 ? Results.Json(new { error = "not_set" }, statusCode: 404) : Results.Json(new { error = "x" }, statusCode: status);
        w.Clock.Advance(OutsideHubClient.RefreshEvery + TimeSpan.FromSeconds(1));
        Assert.Null(await w.ResolveAsync());
        Assert.Equal(2, w.Hub.Calls.Count);
        Assert.Equal(0, await w.RowsAsync("google-hub"));
        // the wait: no call at every use while the hub keeps refusing
        w.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(await w.ResolveAsync());
        Assert.Equal(2, w.Hub.Calls.Count);
        // once the owner has set it right, the next call after the wait finds the client again
        w.Hub.Answer = null;
        w.Clock.Advance(OutsideHubClient.AfterRefusal);
        Assert.NotNull(await w.ResolveAsync());
        Assert.Equal(3, w.Hub.Calls.Count);
    }

    [Fact]
    public async Task A_429_a_fault_and_a_hub_that_is_gone_keep_the_last_good_copy_and_back_off()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        Assert.NotNull(await w.ResolveAsync());
        w.Hub.Answer = (ctx, _) => { ctx.Response.Headers.RetryAfter = "60"; return Results.StatusCode(429); };
        w.Clock.Advance(OutsideHubClient.RefreshEvery + TimeSpan.FromSeconds(1));
        Assert.Equal(TestGoogleHub.ClientSecret, (await w.ResolveAsync())!.Client.ClientSecret);
        Assert.Equal(2, w.Hub.Calls.Count);
        Assert.Equal(1, await w.RowsAsync("google-hub"));
        w.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(await w.ResolveAsync());
        Assert.Equal(2, w.Hub.Calls.Count);                                                              // backing off: not asked again at once

        w.Hub.Answer = (_, _) => Results.StatusCode(503);
        w.Clock.Advance(OutsideHubClient.BackoffStart);
        Assert.NotNull(await w.ResolveAsync());
        Assert.Equal(3, w.Hub.Calls.Count);
        w.Clock.Advance(OutsideHubClient.BackoffStart);                                                  // the back-off has doubled: still waiting
        Assert.NotNull(await w.ResolveAsync());
        Assert.Equal(3, w.Hub.Calls.Count);

        await w.Hub.StopAsync();                                                                         // no answer at all
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.Equal(TestGoogleHub.ClientSecret, (await w.ResolveAsync())!.Client.ClientSecret);
        Assert.Equal(1, await w.RowsAsync("google-hub"));
    }

    [Fact]
    public async Task An_answer_that_does_not_fit_keeps_the_last_good_copy()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        Assert.NotNull(await w.ResolveAsync());
        foreach (var (body, _) in new[] { ("""{"clientId":"a b","clientSecret":"x","version":3}""", 1), ("""{"clientId":"a","clientSecret":"x"}""", 2), ("""[1]""", 3), ("not json", 4), ("""{"clientId":"a","clientSecret":"%s","version":3}""".Replace("%s", new string('s', 201)), 5) })
        {
            w.Hub.Answer = (_, _) => Results.Text(body, "application/json");
            w.Clock.Advance(OutsideHubClient.LongestWait);
            Assert.Equal(TestGoogleHub.ClientSecret, (await w.ResolveAsync())!.Client.ClientSecret);
        }
        Assert.Equal(6, w.Hub.Calls.Count);
    }

    [Fact]
    public async Task A_redirect_is_never_followed()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        w.Hub.Answer = (_, _) => Results.Redirect(w.Hub.Url + "/elsewhere");
        Assert.Null(await w.ResolveAsync());
        Assert.Equal(0, w.Hub.Elsewhere);
        Assert.Equal(0, await w.RowsAsync("google-hub"));
        // and a redirect after a good answer keeps the good one
        w.Hub.Answer = null;
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.NotNull(await w.ResolveAsync());
        w.Hub.Answer = (_, _) => Results.Redirect(w.Hub.Url + "/elsewhere");
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.NotNull(await w.ResolveAsync());
        Assert.Equal(0, w.Hub.Elsewhere);
    }

    [Fact]
    public async Task A_failed_exchange_with_the_hubs_client_allows_a_new_call_after_the_floor_but_not_before()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        var used = (await w.ResolveAsync())!;
        w.Resolver.NoteFailure(used, OutsideFailure.Unavailable);                                        // a fault of the provider says nothing about the client
        w.Resolver.NoteFailure(used, OutsideFailure.InvalidGrant);                                       // nor does a grant it refuses: only a client it does not know (Rejected) counts
        w.Clock.Advance(OutsideHubClient.Floor + TimeSpan.FromSeconds(1));
        await w.ResolveAsync();
        Assert.Single(w.Hub.Calls);
        w.Resolver.NoteFailure(used, OutsideFailure.Rejected);
        w.Clock.Advance(-TimeSpan.FromMinutes(1));                                                       // not yet: five minutes between two calls at the least
        await w.ResolveAsync();
        Assert.Single(w.Hub.Calls);
        w.Clock.Advance(TimeSpan.FromMinutes(1));
        w.Hub.Version = 2; w.Hub.Secret = "ROTATED-HUB-SECRET";
        Assert.Equal("ROTATED-HUB-SECRET", (await w.ResolveAsync())!.Client.ClientSecret);
        Assert.Equal(2, w.Hub.Calls.Count);
        // the own client is not the hub's: nothing is suspected of it
        w.Resolver.NoteFailure(new ResolvedOutsideClient(used.Client, OutsideClientSource.Own), OutsideFailure.Rejected);
        w.Clock.Advance(OutsideHubClient.Floor + TimeSpan.FromSeconds(1));
        await w.ResolveAsync();
        Assert.Equal(2, w.Hub.Calls.Count);
    }

    [Fact]
    public async Task The_secret_is_in_no_log_and_no_page()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        Assert.NotNull(await w.ResolveAsync());
        w.Hub.Answer = (_, _) => Results.StatusCode(503);
        w.Clock.Advance(OutsideHubClient.LongestWait);
        await w.ResolveAsync();
        w.Hub.Answer = (_, _) => Results.Json(new { error = "not_set" }, statusCode: 404);
        w.Clock.Advance(OutsideHubClient.LongestWait);
        await w.ResolveAsync();
        w.Hub.Answer = null;
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.NotNull(await w.ResolveAsync());
        var (res, html) = await w.Kit.VisitAsync(Page, w.Anna);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.DoesNotContain(TestGoogleHub.ClientSecret, html);
        Assert.DoesNotContain(TestGoogleHub.ClientSecret, w.Kit.Logs.All);
        Assert.DoesNotContain(TestGoogleHub.Key, w.Kit.Logs.All);
        Assert.Contains("OutsideHubClient", w.Kit.Logs.All);                                             // it did log: only fixed words
    }

    // ---- the page, the setup step and the right the app asks for ----

    [Fact]
    public async Task The_page_says_where_the_client_comes_from_and_an_own_client_stored_there_wins()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        var html = (await w.Kit.VisitAsync(Page, w.Anna)).Html;
        Assert.Contains("from JulOS", html);
        Assert.Contains(OutsideClientFile.Shorten(TestGoogleHub.ClientId), html);
        Assert.DoesNotContain("A secret is stored", html);

        var saved = await w.Kit.SendFormAsync(Page, w.Anna, ("do", "save:google"), ("google_client_id", OwnId), ("google_secret", OwnSecret), ("_confirms", "outside.client"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal(OutsideClientSource.Own, (await w.ResolveAsync())!.Source);
        html = (await w.Kit.VisitAsync(Page, w.Anna)).Html;
        Assert.DoesNotContain("from JulOS", html);
        Assert.Contains("your own", html);
        Assert.DoesNotContain(OwnSecret, html);
    }

    [Fact]
    public async Task The_page_of_an_app_without_a_link_shows_no_source_from_JulOS()
    {
        await using var w = await World.CreateAsync();
        var html = (await w.Kit.VisitAsync(Page, w.Anna)).Html;
        Assert.DoesNotContain("from JulOS", html);
        Assert.Empty(w.Hub.Calls);
    }

    [Fact]
    public async Task The_setup_step_is_done_when_a_hub_client_is_there_and_not_otherwise()
    {
        await using var w = await World.CreateAsync();
        var step = OutsideSetup.ClientStep("google");
        async Task<bool> Done() { await using var call = new SetupCall(w.Kit.App.Services, Ct, null); return await step.Done!(call); }
        Assert.False(await Done());
        await w.ConnectAsync(["signin", "google"]);
        Assert.True(await Done());
        w.Hub.Answer = (_, _) => Results.Json(new { error = "not_set" }, statusCode: 404);
        w.Clock.Advance(OutsideHubClient.RefreshEvery + TimeSpan.FromSeconds(1));
        Assert.False(await Done());
        w.Hub.Answer = null;
        w.Clock.Advance(OutsideHubClient.AfterRefusal);
        await w.Store.SetClientAsync("google", OwnId, OwnSecret, Ct);                                    // an own client counts as before
        Assert.True(await Done());
        Assert.Equal(2, w.Hub.Calls.Count);
    }

    [Fact]
    public async Task The_app_asks_for_google_only_when_it_names_the_google_provider()
    {
        await using var with = await World.CreateAsync();
        Assert.Contains("google", with.Get<PlatformDocs>().Consumes());
        Assert.Contains("google", AskRules.HubAllowed(with.Get<BaseAppOptions>()));
        var connect = (await with.Kit.VisitAsync("/settings/connect", with.Anna)).Html;
        Assert.Contains("want_hub_google", connect);

        await using var without = await World.CreateAsync(google: false);
        Assert.DoesNotContain("google", without.Get<PlatformDocs>().Consumes());
        Assert.DoesNotContain("google", AskRules.HubAllowed(without.Get<BaseAppOptions>()));
        Assert.DoesNotContain("want_hub_google", (await without.Kit.VisitAsync("/settings/connect", without.Anna)).Html);
        // the tick is on by default for an app that names the provider (the hub's owner still grants the right there)
        Assert.Matches("<input[^>]*want_hub_google[^>]*checked|<input[^>]*checked[^>]*want_hub_google", connect);
    }

    [Fact]
    public async Task A_copy_fetched_through_another_link_is_never_used_and_is_dropped()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        await w.Store.SetHubClientAsync("google", "old-hub.example", "OLD-HUB-SECRET", "another-link", Ct);        // left by an older hub or key
        w.Hub.Answer = (_, _) => Results.StatusCode(503);                                                  // the hub of now does not answer
        Assert.Null(await w.ResolveAsync());
        Assert.Equal(0, await w.RowsAsync("google-hub"));
        // the hub of now answers: its client, and only its client
        await w.Store.SetHubClientAsync("google", "old-hub.example", "OLD-HUB-SECRET", "another-link", Ct);
        w.Hub.Answer = null;
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.Equal(TestGoogleHub.ClientId, (await w.ResolveAsync())!.Client.ClientId);
        Assert.Equal(1, await w.RowsAsync("google-hub"));
    }

    [Fact]
    public async Task An_own_client_that_cannot_be_opened_is_no_client_and_the_hubs_never_stands_in()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        await w.Db.ExecAsync("insert into outside_clients (provider, client_id, secret_sealed) values ('google', 'own-client.example', 'not-a-sealed-value')");
        Assert.Null(await w.ResolveAsync());
        Assert.Empty(w.Hub.Calls);
        var html = (await w.Kit.VisitAsync(Page, w.Anna)).Html;
        Assert.Contains("cannot be read", html);
        Assert.DoesNotContain("from JulOS", html);
        Assert.Empty(w.Hub.Calls);
    }

    [Fact]
    public async Task A_fault_inside_the_base_never_breaks_the_caller_and_the_next_try_works()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "google"]);
        await w.Db.ExecAsync("alter table outside_clients add constraint no_hub_id check (client_id <> '" + TestGoogleHub.ClientId + "')");      // the write of the copy fails
        Assert.Null(await w.ResolveAsync());
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync(Page, w.Anna)).Response.StatusCode);
        await w.Db.ExecAsync("alter table outside_clients drop constraint no_hub_id");
        w.Clock.Advance(OutsideHubClient.LongestWait);
        Assert.NotNull(await w.ResolveAsync());
    }

    [Fact]
    public void A_provider_may_not_take_the_name_of_the_hubs_copy()
    {
        Assert.Contains("-hub", (Google() with { Name = "google-hub" }).Problem(false));
        Assert.Null(Google().Problem(false));
    }
}
