using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Base.Data;
using Caddy.Apps;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// Who reaches a route an app made (TEST-01): the administrator chooses it on the route's page, the choice stays when the app puts its route again, the proxy configuration carries the sign-in or not as chosen, and no app can use
/// the choice to open a route. Through the pages, the door and the apply, with the fake proxy.
/// </summary>
public class AppRouteAccessTests
{
    private const string Host = "notes.example.com";

    private sealed class World : IAsyncDisposable
    {
        public required AppKit Kit { get; init; }
        public required TestProxy Proxy { get; init; }
        public required Person Admin { get; init; }
        public required Guid Domain { get; init; }
        public required GrantView Grant { get; init; }
        public required string Key { get; init; }

        public ValueTask DisposeAsync() => Kit.DisposeAsync();

        /// <summary>The app's PUT through its door, with its key. <paramref name="extra"/> is raw JSON added to the body.</summary>
        public async Task<(HttpStatusCode Status, JsonNode Body)> PutAsync(bool protect, string host = Host, string upstream = "notes-app:8080", string reach = "internet", string extra = "")
        {
            var json = Grant.IsInstaller
                ? $$"""{"upstream":"{{upstream}}","reach":"{{reach}}","protected":{{(protect ? "true" : "false")}}{{extra}}}"""
                : $$"""{"protected":{{(protect ? "true" : "false")}}{{extra}}}""";
            var request = new HttpRequestMessage(HttpMethod.Put, "/api/apps/v1/routes/" + host) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add("Authorization", "Bearer " + Key);
            var response = await Kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return (response.StatusCode, text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!);
        }

        public Task<Guid> IdAsync(string label = "notes") => Kit.Data.ScalarAsync<Guid>("select id from routes where domain_id = $1 and label = $2", default, Domain, label)!;
        public Task<bool> ProtectedAsync(string label = "notes") => Kit.Data.ScalarAsync<bool>("select protected from routes where domain_id = $1 and label = $2", default, Domain, label);
        public Task<bool> ChosenAsync(string label = "notes") => Kit.Data.ScalarAsync<bool>("select access_by_owner is true from routes where domain_id = $1 and label = $2", default, Domain, label);

        /// <summary>Does the proxy run the sign-in for this route?</summary>
        public async Task<bool> RunsSignInAsync(string label = "notes") => Proxy.Fake.Running!.Contains("/api/gate/check?route=" + (await IdAsync(label)).ToString("D"));

        public async Task<HttpResponseMessage> ChooseAsync(string access, string label = "notes", bool sure = false) =>
            (await Kit.PostAsync($"/routes/{await IdAsync(label)}/access" + (sure ? "?sure=1" : ""), Admin, ("access", access))).Response;

        public Task<AppRound> RoundAsync() => Kit.App.Services.GetRequiredService<AppApplier>().RunRoundAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<World> StartAsync(string kind = GrantKinds.Installer, string mode = "public")
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('gate.appUrl', to_jsonb('https://caddy.example.com'::text))", default);
        var domain = await kit.DomainAsync("example.com");
        var store = kit.App.Services.GetRequiredService<AppStore>();
        var installer = kind == GrantKinds.Installer;
        var made = await store.CreateAsync(installer
            ? new GrantInput("installer", "Installation", null, null, false, "any", [domain], [], true, 20, 20, 100, GrantKinds.Installer)
            : new GrantInput("notes", "Notes", "notes-app", 8080, false, mode, [domain], [], true, 20, 20));
        Assert.True(made.Ok, made.Error?.Code);
        return new World { Kit = kit, Proxy = proxy, Admin = admin, Domain = domain, Grant = made.Value.Grant, Key = made.Value.Key };
    }

    [Fact]
    public async Task A_person_without_the_right_cannot_change_who_reaches_an_apps_route()
    {
        await using var w = await StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await w.PutAsync(true)).Status);
        var id = await w.IdAsync();
        var other = await w.Kit.OtherAsync();
        foreach (var url in new[] { $"/routes/{id}", $"/routes/{id}/access" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(url, other)).Response.StatusCode);
            var anon = (await w.Kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
        }
        foreach (var url in new[] { $"/routes/{id}/access", $"/routes/{id}/access?sure=1" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.PostAsync(url, other, ("access", "open"))).Response.StatusCode);
            var anon = (await w.Kit.PostAsync(url, null, ("access", "open"))).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
        }
        Assert.True(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    [Fact]
    public async Task The_administrators_choice_is_applied_as_saving_a_route_does_and_opening_asks_first()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        var saved = await w.ChooseAsync("login");
        Assert.Equal("/routes", PageKit.Location(saved));
        Assert.True(await w.ProtectedAsync());
        Assert.True(await w.ChosenAsync());
        Assert.True(await w.RunsSignInAsync());

        // opening: the question first, nothing changes before it is answered
        var asked = await w.ChooseAsync("open");
        var id = await w.IdAsync();
        Assert.Equal($"/routes/{id}/access", PageKit.Location(asked));
        Assert.True(await w.ProtectedAsync());
        var question = PageKit.Plain((await w.Kit.VisitAsync($"/routes/{id}/access", w.Admin)).Html);
        Assert.Contains(Host, question);
        Assert.Contains("own sign-in", question);
        Assert.Equal("/routes", PageKit.Location(await w.ChooseAsync("open", sure: true)));
        Assert.False(await w.ProtectedAsync());
        Assert.False(await w.RunsSignInAsync());
        // the history of applies says it in words
        var history = PageKit.Plain((await w.Kit.VisitAsync("/routes/history", w.Admin)).Html);
        Assert.Contains("Test Admin", history);
        Assert.Contains("changed: login", PageKit.Plain((await w.Kit.VisitAsync("/apply/" + await w.Kit.Data.ScalarAsync<Guid>("select id from revisions order by id desc limit 1", default), w.Admin)).Html));
    }

    [Fact]
    public async Task A_post_that_does_not_say_open_or_login_changes_nothing_and_a_hand_route_is_not_reached_by_it()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        foreach (var value in new[] { "", "public", "0", "Open" })
        {
            await w.ChooseAsync(value, sure: true);
            Assert.True(await w.ProtectedAsync());
            Assert.False(await w.ChosenAsync());
        }
        var hand = await w.Kit.RouteAsync(w.Domain, "wiki", host: "wiki-up", protect: true);
        var (response, _) = await w.Kit.PostAsync($"/routes/{hand}/access?sure=1", w.Admin, ("access", "open"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(await w.ProtectedAsync("wiki"));
        Assert.False(await w.ChosenAsync("wiki"));
    }

    [Fact]
    public async Task The_page_of_an_apps_route_shows_the_choice_and_the_keys_with_their_words()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        var id = await w.IdAsync();
        var html = (await w.Kit.VisitAsync($"/routes/{id}", w.Admin)).Html;
        PageKit.Dump("app-route", html);
        Assert.Contains($"action=\"/routes/{id}/access\"", html);
        Assert.Contains("value=\"open\"", html);
        Assert.Contains("value=\"login\"", html);
        Assert.DoesNotContain("name=\"upstreamHost\"", html);
        var words = PageKit.Plain(html);
        foreach (var word in new[] { "Sign-in required", "Everyone", "Switch off", "Delete", "Close", "Save", "belong to the app" }) Assert.Contains(word, words);
        Assert.DoesNotContain("btn ghost fold", html);
        Assert.DoesNotContain(" fold\" type=\"submit\"", html);
    }

    [Fact]
    public async Task Without_the_administrators_choice_a_put_of_the_app_works_as_before()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        var (status, body) = await w.PutAsync(true);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(body["reason"]);
        Assert.True(await w.ProtectedAsync());
        // and as before the installer cannot take the sign-in of its own route away while the target stays (the rule of the second door)
        (_, body) = await w.PutAsync(false);
        Assert.Equal("gated_target", (string)body["reason"]!);
        Assert.True(await w.ProtectedAsync());
        // with another target it can, as before
        (_, body) = await w.PutAsync(false, upstream: "notes-app:9000");
        Assert.Null(body["reason"]);
        Assert.False(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    [Theory]
    [InlineData("login")]
    [InlineData("open")]
    public async Task A_put_of_the_installer_after_the_choice_changes_the_other_fields_and_not_the_sign_in(string choice)
    {
        await using var w = await StartAsync();
        var keep = choice == "login";
        await w.PutAsync(!keep);
        await w.ChooseAsync(choice, sure: true);
        Assert.Equal(keep, await w.RunsSignInAsync());

        var (status, body) = await w.PutAsync(!keep, extra: ",\"access_by_owner\":false,\"accessByOwner\":false");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(body["reason"]);
        Assert.Equal(keep, (bool)body["protected"]!);
        Assert.Equal(keep, await w.ProtectedAsync());

        // the rest works as today: another port and, where the ask may say it (never together with "protected"), only at home
        var home = keep;
        (status, body) = await w.PutAsync(!keep, upstream: "notes-app:9000", reach: home ? "home" : "internet");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(body["reason"]);
        Assert.Equal((9000, home), (await w.Kit.Data.ScalarAsync<int>("select upstream_port from routes where id = $1", default, await w.IdAsync()), await w.Kit.Data.ScalarAsync<bool>("select home_only from routes where id = $1", default, await w.IdAsync())));
        Assert.Equal(keep, await w.ProtectedAsync());
        Assert.True(await w.ChosenAsync());
        Assert.Equal(AppRound.Applied, await w.RoundAsync());
        Assert.Contains("notes-app:9000", w.Proxy.Fake.Running);
        Assert.Equal(keep, await w.RunsSignInAsync());
    }

    [Theory]
    [InlineData("public", "login")]
    [InlineData("protected", "open")]
    public async Task A_put_of_an_app_after_the_choice_is_answered_without_a_refusal_and_changes_nothing(string mode, string choice)
    {
        await using var w = await StartAsync(GrantKinds.App, mode);
        var keep = choice == "login";
        await w.PutAsync(!keep);
        await w.ChooseAsync(choice, sure: true);
        var (status, body) = await w.PutAsync(!keep);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(body["reason"]);
        Assert.NotEqual("refused", (string)body["state"]!);
        Assert.Equal(keep, await w.ProtectedAsync());
        Assert.Equal(keep, await w.RunsSignInAsync());
        // switched off by the administrator, asked again by the app: it comes back with the administrator's choice
        await w.Kit.PostAsync($"/routes/{await w.IdAsync()}/active", w.Admin, ("active", "0"));
        await w.PutAsync(!keep);
        Assert.True(await w.Kit.Data.ScalarAsync<bool>("select enabled from routes where id = $1", default, await w.IdAsync()));
        Assert.Equal(keep, await w.ProtectedAsync());
    }

    [Fact]
    public async Task The_choice_does_not_let_an_installer_open_a_way_to_a_protected_app()
    {
        await using var w = await StartAsync();
        await w.Kit.RouteAsync(w.Domain, "vault", host: "vault-app", port: 80, protect: true);
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        // the installer asks "protected", which would pass the rule of the second door: the route would stay open and lead to the vault
        var (_, body) = await w.PutAsync(true, upstream: "vault-app:80");
        Assert.Equal("gated_target", (string)body["reason"]!);
        Assert.Equal("notes-app", await w.Kit.Data.ScalarAsync<string>("select upstream_host from routes where id = $1", default, await w.IdAsync()));
        Assert.False(await w.ProtectedAsync());
    }

    [Fact]
    public async Task A_second_route_to_the_target_of_a_route_that_got_the_sign_in_is_still_refused()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var (_, body) = await w.PutAsync(false, host: "back-door.example.com");
        Assert.Equal("gated_target", (string)body["reason"]!);
        Assert.Equal(1L, await w.Kit.CountAsync("routes"));
    }

    [Fact]
    public async Task Back_to_an_earlier_state_keeps_the_choice_only_where_the_sign_in_is_the_chosen_one()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var revisions = w.Kit.App.Services.GetRequiredService<RevisionStore>();
        var withLogin = (await revisions.LiveDataAsync(default))!;
        Assert.True((await revisions.RestoreDataAsync(withLogin, default)).Ok);
        Assert.True(await w.ChosenAsync());
        var open = withLogin with { Routes = [.. withLogin.Routes.Select(r => r with { Protected = false })] };
        Assert.True((await revisions.RestoreDataAsync(open, default)).Ok);
        Assert.False(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }
}
