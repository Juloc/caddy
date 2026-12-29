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
        public Task<bool> ChosenAsync(string label = "notes") => Kit.Data.ScalarAsync<bool>("select count(*) > 0 from app_access_choices where domain_id = $1 and label = $2", default, Domain, label);

        /// <summary>The app takes its route away and the apply makes it go.</summary>
        public async Task DeleteByAppAsync(string host = Host)
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, "/api/apps/v1/routes/" + host);
            request.Headers.Add("Authorization", "Bearer " + Key);
            var response = await Kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            await RoundAsync();
            Assert.Equal(0L, await Kit.Data.ScalarAsync<long>("select count(*) from routes r join domains d on d.id = r.domain_id where r.label || '.' || d.name = $1", default, host));
        }

        /// <summary>Does the proxy run the sign-in for this route?</summary>
        public async Task<bool> RunsSignInAsync(string label = "notes") => Proxy.Fake.Running!.Contains("/api/gate/check?route=" + (await IdAsync(label)).ToString("D"));

        public async Task<HttpResponseMessage> ChooseAsync(string access, string label = "notes", bool sure = false) =>
            (await Kit.PostAsync($"/routes/{await IdAsync(label)}/access" + (sure ? "?sure=1" : ""), Admin, ("access", access))).Response;

        /// <summary>The owner's own apply: everything that is saved.</summary>
        public async Task FirstApplyAsync() => Assert.True((await Kit.App.Services.GetRequiredService<ApplyRunner>().StartAsync(null, "test", new StartApplyIn(null), default)).Ok);

        public Task<AppRound> RoundAsync() => Kit.App.Services.GetRequiredService<AppApplier>().RunRoundAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<World> StartAsync(string kind = GrantKinds.Installer, string mode = "public")
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('gate.appUrl', to_jsonb('https://caddy.example.com'::text))", default);
        var domain = await kit.DomainAsync("example.com");
        await kit.App.Services.GetRequiredService<ApplyRunner>().StartAsync(null, "test", new StartApplyIn(null), default);   // the domain runs: a later save finds nothing else waiting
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
        // the choice stands first, and the access is said once
        Assert.True(html.IndexOf("name=\"access\"", StringComparison.Ordinal) < html.IndexOf("notes.example.com", html.IndexOf("class=\"sheet-body\"", StringComparison.Ordinal), StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(PageKit.Plain(html), @"\bAccess\b"));
        var words = PageKit.Plain(html);
        foreach (var word in new[] { "Sign-in required", "Open to all", "Switch off", "Delete", "Close", "Save", "belong to the app" }) Assert.Contains(word, words);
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
        // another port is another target: a chosen sign-in stays, an "Alle" goes and the app's word counts
        Assert.True(await w.ProtectedAsync());
        Assert.Equal(keep, await w.ChosenAsync());
        Assert.Equal(AppRound.Applied, await w.RoundAsync());
        Assert.Contains("notes-app:9000", w.Proxy.Fake.Running);
        Assert.True(await w.RunsSignInAsync());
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
        // for the installer the first new host of that target is a move: it gets the sign-in too, never an open door
        var (_, body) = await w.PutAsync(false, host: "moved.example.com");
        Assert.Null(body["reason"]);
        Assert.True(await w.ProtectedAsync("moved"));
        // with two it is no move any more, and an open third one is refused as before
        (_, body) = await w.PutAsync(false, host: "back-door.example.com");
        Assert.Equal("gated_target", (string)body["reason"]!);
        Assert.Equal(2L, await w.Kit.CountAsync("routes"));
    }

    [Theory]
    [InlineData("login", false, true)]   // closed stays closed whatever the app asks
    [InlineData("login", true, true)]
    [InlineData("open", false, false)]   // "Alle": the same app may come back open
    [InlineData("open", true, true)]     // but an app that asks for the sign-in outright after its delete gets it, and the "Alle" goes
    public async Task The_choice_after_the_app_deletes_its_route_and_puts_it_again(string choice, bool asked, bool expected)
    {
        await using var w = await StartAsync();
        await w.PutAsync(choice != "login");
        await w.ChooseAsync(choice, sure: true);
        await w.DeleteByAppAsync();
        var (status, body) = await w.PutAsync(asked);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Null(body["reason"]);
        Assert.Equal(expected, (bool)body["protected"]!);
        Assert.Equal(expected, await w.ProtectedAsync());
        Assert.Equal(choice == "login", await w.ChosenAsync());   // a route that is new after a delete starts without an "Alle"
        await w.RoundAsync();
        Assert.Equal(expected, await w.RunsSignInAsync());
    }

    [Fact]
    public async Task Another_app_that_takes_the_same_host_gets_the_choice_too()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        await w.DeleteByAppAsync();
        var other = await w.Kit.App.Services.GetRequiredService<AppStore>().CreateAsync(new GrantInput("pages", "Pages", "pages-app", 8081, false, "public", [w.Domain], [], true, 20, 20));
        Assert.True(other.Ok, other.Error?.Code);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/apps/v1/routes/" + Host) { Content = new StringContent("{\"protected\":false}", Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + other.Value.Key);
        Assert.True((await w.Kit.Client.SendAsync(request, TestContext.Current.CancellationToken)).IsSuccessStatusCode);
        Assert.True(await w.ProtectedAsync());
        Assert.Equal("pages-app", await w.Kit.Data.ScalarAsync<string>("select upstream_host from routes where id = $1", default, await w.IdAsync()));
    }

    [Fact]
    public async Task A_move_takes_the_sign_in_to_the_new_host()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var (status, body) = await w.PutAsync(false, host: "mitschriften.example.com");
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Null(body["reason"]);
        Assert.True(await w.ProtectedAsync("mitschriften"));
        Assert.True(await w.ChosenAsync("mitschriften"));
        await w.RoundAsync();
        Assert.True(await w.RunsSignInAsync("mitschriften"));
        // the old host goes, the new one keeps the choice
        await w.DeleteByAppAsync();
        await w.PutAsync(false, host: "mitschriften.example.com");
        Assert.True(await w.ProtectedAsync("mitschriften"));
    }

    [Fact]
    public async Task A_move_does_not_take_alle_to_the_new_host()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        var (status, body) = await w.PutAsync(true, host: "mitschriften.example.com");
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Null(body["reason"]);
        Assert.True(await w.ProtectedAsync("mitschriften"));
        Assert.False(await w.ChosenAsync("mitschriften"));
        Assert.False(await w.ProtectedAsync());
    }

    [Fact]
    public async Task The_administrators_delete_takes_the_choice_with_it_and_its_undo_brings_it_back()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var id = await w.IdAsync();
        await w.Kit.PostAsync($"/routes/{id}/delete", w.Admin);
        Assert.False(await w.ChosenAsync());
        await w.Kit.PostAsync($"/routes/restore/{id}", w.Admin);
        Assert.True(await w.ChosenAsync());
        Assert.True(await w.ProtectedAsync());
        await w.Kit.PostAsync($"/routes/{id}/delete", w.Admin);
        await w.PutAsync(false);
        Assert.False(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    [Fact]
    public async Task A_chosen_alle_does_not_let_an_installer_open_a_way_to_a_protected_app_after_a_delete()
    {
        await using var w = await StartAsync();
        await w.Kit.RouteAsync(w.Domain, "vault", host: "vault-app", port: 80, protect: true);
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        await w.DeleteByAppAsync();
        var (_, body) = await w.PutAsync(true, upstream: "vault-app:80");
        Assert.Equal("gated_target", (string)body["reason"]!);
        Assert.Equal(1L, await w.Kit.CountAsync("routes"));
    }

    private static async Task<HttpStatusCode> OtherPutAsync(World w, string mode, bool protect)
    {
        var other = await w.Kit.App.Services.GetRequiredService<AppStore>().CreateAsync(new GrantInput("pages", "Pages", "pages-app", 8081, false, mode, [w.Domain], [], true, 20, 20));
        Assert.True(other.Ok, other.Error?.Code);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/apps/v1/routes/" + Host) { Content = new StringContent(protect ? "{\"protected\":true}" : "{\"protected\":false}", Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + other.Value.Key);
        return (await w.Kit.Client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    // 1: back to an earlier state never runs a chosen sign-in open

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Back_to_an_open_state_keeps_a_chosen_sign_in_in_the_proxy_and_the_tables(bool tool)
    {
        await using var w = await StartAsync();
        w.Proxy.Fake.Probes["locked.example.com"] = new HttpProbe(true, 200);
        await w.Kit.RouteAsync(w.Domain, "wiki", host: "wiki-up");
        await w.Kit.Data.ExecAsync("insert into instance_settings (key, value) values ('proxy.lockedHosts', '[\"locked.example.com\"]'::jsonb)", default);
        var runner = w.Kit.App.Services.GetRequiredService<ApplyRunner>();
        Assert.True((await runner.StartAsync(null, "test", new StartApplyIn(null), default)).Ok);
        await w.PutAsync(false);
        Assert.Equal(AppRound.Applied, await w.RoundAsync());
        var open = await w.Kit.Data.ScalarAsync<Guid>("select id from revisions order by id desc limit 1", default);
        await w.ChooseAsync("login");
        Assert.True(await w.RunsSignInAsync());
        // something else changes too, so that going back has something to load
        await w.Kit.Data.ExecAsync("update routes set upstream_port = 9100 where label = 'wiki'", default);
        Assert.True((await runner.StartAsync(null, "test", new StartApplyIn(null), default)).Ok);

        var id = await w.IdAsync();
        var back = tool ? await runner.StartToolAsync(null, "tool", "rollback", null, open, default) : await runner.StartAsync(null, "test", new StartApplyIn(null, Back: open), default);
        Assert.True(back.Ok, back.Error?.Code);
        Assert.Equal(ApplyState.Applied, back.Value.Done!.State);
        Assert.Contains("/api/gate/check?route=" + id.ToString("D"), w.Proxy.Fake.Running);
        Assert.True(await w.ProtectedAsync());
    }

    [Fact]
    public async Task What_only_stages_never_writes_a_chosen_sign_in_open_and_drops_an_alle_that_the_state_overrides()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var revisions = w.Kit.App.Services.GetRequiredService<RevisionStore>();
        var withLogin = (await revisions.LiveDataAsync(default))!;
        var open = withLogin with { Routes = [.. withLogin.Routes.Select(r => r with { Protected = false })] };
        Assert.True((await revisions.RestoreDataAsync(open, default)).Ok);
        Assert.True(await w.ProtectedAsync());
        Assert.True(await w.ChosenAsync());
        await w.ChooseAsync("open", sure: true);
        Assert.True((await revisions.RestoreDataAsync(withLogin, default)).Ok);
        Assert.True(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    // 2: the choice goes with the domain, not with its name

    [Fact]
    public async Task A_renamed_domain_keeps_its_choices_an_old_name_brings_none_back_and_a_deleted_domain_takes_them_with_it()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        await w.DeleteByAppAsync();
        await w.Kit.Data.ExecAsync("update domains set name = 'example.net' where id = $1", default, w.Domain);
        var (_, body) = await w.PutAsync(false, host: "notes.example.net");
        Assert.True((bool)body["protected"]!);
        // the old name, now another domain: nothing of the choice
        var other = await w.Kit.DomainAsync("example.com");
        await w.Kit.Data.ExecAsync("insert into app_grant_domains (grant_id, domain_id) values ($1, $2)", default, w.Grant.Id, other);
        (_, body) = await w.PutAsync(false, host: Host, upstream: "other-app:80");
        Assert.False((bool)body["protected"]!);
        await w.Kit.Data.ExecAsync("delete from routes", default);
        await w.Kit.Data.ExecAsync("delete from app_grant_domains where domain_id = $1", default, w.Domain);
        await w.Kit.Data.ExecAsync("delete from domains where id = $1", default, w.Domain);
        Assert.Equal(0L, await w.Kit.CountAsync("app_access_choices"));
    }

    // 3: "Alle" counts for the app it was chosen for

    [Theory]
    [InlineData("public", false)]
    [InlineData("protected", true)]
    public async Task Another_app_on_the_host_does_not_get_the_alle_of_the_first(string mode, bool protect)
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        await w.DeleteByAppAsync();
        await OtherPutAsync(w, mode, protect);
        Assert.Equal(protect, await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    // 4: the page says where the same service is still open

    [Fact]
    public async Task The_page_says_where_the_same_service_is_reachable_without_the_sign_in()
    {
        await using var w = await StartAsync();
        await w.PutAsync(false);
        var id = await w.IdAsync();
        const string words = "also reachable without a sign-in";
        await w.Kit.RouteAsync(w.Domain, "locked", host: "notes-app", port: 8080, protect: true);
        await w.Kit.RouteAsync(w.Domain, "off", host: "notes-app", port: 8080, enabled: false);
        await w.Kit.RouteAsync(w.Domain, "elsewhere", host: "notes-app", port: 9999);
        Assert.DoesNotContain(words, PageKit.Plain((await w.Kit.VisitAsync($"/routes/{id}", w.Admin)).Html));
        var twin = await w.Kit.RouteAsync(w.Domain, "second", host: "Notes-App", port: 8080);
        var html = (await w.Kit.VisitAsync($"/routes/{id}", w.Admin)).Html;
        Assert.Contains(words, PageKit.Plain(html));
        Assert.Contains($"href=\"/routes/{twin}\"", html);
        Assert.True(html.IndexOf(words, StringComparison.Ordinal) < html.IndexOf("name=\"access\"", StringComparison.Ordinal));
    }

    // 5: a choice does not stop an app with a fixed target from adding open sites

    [Fact]
    public async Task An_app_with_a_fixed_target_may_add_open_hosts_after_one_was_closed()
    {
        await using var w = await StartAsync(GrantKinds.App);
        await w.PutAsync(false);
        await w.ChooseAsync("login");
        var (_, body) = await w.PutAsync(false, host: "second.example.com");
        Assert.Null(body["reason"]);
        Assert.False(await w.ProtectedAsync("second"));
        Assert.True(await w.ProtectedAsync());
    }

    // 6: never "protected required" to an ask that says protected

    [Fact]
    public async Task An_ask_with_the_sign_in_is_not_refused_as_needing_it()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        await w.PutAsync(true, host: "vault.example.com", upstream: "vault-app:80");
        var (_, body) = await w.PutAsync(true, upstream: "vault-app:80");
        Assert.Null(body["reason"]);
        Assert.True(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
    }

    // 7: "Alle" is for one target; another target gets what is asked

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // the app's delete is still waiting: the row is only marked
    public async Task An_alle_does_not_keep_another_target_open_that_asks_for_the_sign_in(bool removing)
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        if (removing) await w.Kit.Data.ExecAsync("update routes set removal_asked = true", default);
        var (_, body) = await w.PutAsync(true, upstream: "other-app:80");
        Assert.True((bool)body["protected"]!);
        Assert.True(await w.ProtectedAsync());
        Assert.False(await w.ChosenAsync());
        await w.RoundAsync();
        Assert.True(await w.RunsSignInAsync());
    }

    [Fact]
    public async Task An_app_that_keeps_its_target_keeps_alle_and_a_new_target_loses_it_for_good()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        await w.PutAsync(true, reach: "home");
        Assert.False(await w.ProtectedAsync());
        Assert.True(await w.ChosenAsync());
        await w.PutAsync(false, upstream: "other-app:80");
        Assert.False(await w.ChosenAsync());
        await w.PutAsync(true, upstream: "other-app:80");
        Assert.True(await w.ProtectedAsync());
    }

    [Fact]
    public async Task An_alle_does_not_reach_a_target_the_route_got_after_a_delete()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        await w.ChooseAsync("open", sure: true);
        await w.DeleteByAppAsync();
        await w.PutAsync(false, upstream: "other-app:80");
        await w.PutAsync(true, upstream: "other-app:80");
        Assert.True(await w.ProtectedAsync());
    }

    // 8: until the proxy runs the sign-in, the pages say that the address is still open

    private const string StillOpen = "This address is still open";

    private static async Task<(string Page, string List)> LookAsync(World w)
    {
        var page = PageKit.Plain((await w.Kit.VisitAsync($"/routes/{await w.IdAsync()}", w.Admin)).Html);
        return (page, PageKit.Plain((await w.Kit.VisitAsync("/routes", w.Admin)).Html));
    }

    private static string Cookies(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var all) ? string.Join('\n', all) : "";

    [Fact]
    public async Task A_sign_in_that_waits_behind_many_changes_is_shown_as_still_open()
    {
        await using var w = await StartAsync();
        await w.FirstApplyAsync();
        await w.PutAsync(false);
        await w.RoundAsync();
        foreach (var label in new[] { "a", "b", "c" }) await w.Kit.RouteAsync(w.Domain, label);
        var saved = await w.ChooseAsync("login");
        Assert.Equal("/apply", PageKit.Location(saved));
        Assert.Contains("route.still_open", Cookies(saved));
        var id = await w.IdAsync();
        var html = (await w.Kit.VisitAsync($"/routes/{id}", w.Admin)).Html;
        Assert.Contains(StillOpen, PageKit.Plain(html));
        Assert.Contains("href=\"/apply\"", html);
        Assert.True(html.IndexOf(StillOpen, StringComparison.Ordinal) < html.IndexOf("name=\"access\"", StringComparison.Ordinal));
        Assert.Contains("still open", (await LookAsync(w)).List);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("removing")]
    public async Task A_sign_in_that_the_proxy_does_not_run_yet_is_shown_as_still_open_and_the_hint_goes_with_the_apply(string why)
    {
        await using var w = await StartAsync();
        await w.FirstApplyAsync();
        await w.PutAsync(false);
        await w.RoundAsync();
        Assert.DoesNotContain("still open", (await LookAsync(w)).List);
        // a delete the app asked for that is still waiting, with a proxy that cannot take it either
        if (why == "removing") await w.Kit.Data.ExecAsync("update routes set removal_asked = true", default);
        w.Proxy.Fake.Reachable = false;
        var saved = await w.ChooseAsync("login");
        if (why == "refused") Assert.Contains("route.still_open", Cookies(saved));
        var (page, list) = await LookAsync(w);
        Assert.Contains(StillOpen, page);
        Assert.Contains("still open", list);
        if (why == "removing") return;
        w.Proxy.Fake.Reachable = true;
        var runner = w.Kit.App.Services.GetRequiredService<ApplyRunner>();
        Assert.True((await runner.StartAsync(null, "test", new StartApplyIn(null), default)).Ok);
        (page, list) = await LookAsync(w);
        Assert.DoesNotContain(StillOpen, page);
        Assert.DoesNotContain("still open", list);
    }

    [Fact]
    public async Task An_address_the_proxy_never_served_is_not_called_open()
    {
        await using var w = await StartAsync();
        await w.PutAsync(true);
        var (page, list) = await LookAsync(w);
        Assert.DoesNotContain(StillOpen, page);
        Assert.DoesNotContain("still open", list);
    }

    // 9: a domain deleted and made again under its name has other numbers: the choice still closes the address

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // the new domain goes with going back: the choice moves to the old one
    public async Task Back_to_a_state_of_the_deleted_domain_keeps_the_sign_in_chosen_for_the_address(bool grantKeeps)
    {
        await using var w = await StartAsync();
        var runner = w.Kit.App.Services.GetRequiredService<ApplyRunner>();
        Assert.True((await runner.StartAsync(null, "test", new StartApplyIn(null), default)).Ok);
        await w.PutAsync(false);
        Assert.Equal(AppRound.Applied, await w.RoundAsync());
        var open = await w.Kit.Data.ScalarAsync<Guid>("select id from revisions order by id desc limit 1", default);
        var oldRoute = await w.IdAsync();
        await w.Kit.Data.ExecAsync("delete from routes", default);
        await w.Kit.Data.ExecAsync("delete from app_grant_domains where domain_id = $1", default, w.Domain);
        await w.Kit.Data.ExecAsync("delete from domains where id = $1", default, w.Domain);
        await w.FirstApplyAsync();   // the owner applies the deletion: the name is free again
        var made = await w.Kit.DomainAsync("example.com");
        await w.Kit.Data.ExecAsync("insert into app_grant_domains (grant_id, domain_id) values ($1, $2)", default, w.Grant.Id, made);
        Assert.Equal(HttpStatusCode.Created, (await w.PutAsync(false)).Status);
        await w.FirstApplyAsync();
        var id = await w.Kit.Data.ScalarAsync<Guid>("select id from routes where domain_id = $1", default, made);
        await w.Kit.PostAsync($"/routes/{id}/access", w.Admin, ("access", "login"));
        Assert.Contains("/api/gate/check?route=" + id.ToString("D"), w.Proxy.Fake.Running);
        if (!grantKeeps) await w.Kit.Data.ExecAsync("delete from app_grant_domains where domain_id = $1", default, made);
        var back = await runner.StartAsync(null, "test", new StartApplyIn(null, Back: open), default);
        Assert.True(back.Ok, back.Error?.Code);
        Assert.Equal(ApplyState.Applied, back.Value.Done!.State);
        Assert.Contains("/api/gate/check?route=" + oldRoute.ToString("D"), w.Proxy.Fake.Running);
        if (grantKeeps) return;   // the tables could not be written back (the name is taken); what runs is closed
        Assert.True(await w.Kit.Data.ScalarAsync<bool>("select protected from routes where id = $1", default, oldRoute));
        Assert.Equal(1L, await w.Kit.CountAsync("app_access_choices"));
    }
}
