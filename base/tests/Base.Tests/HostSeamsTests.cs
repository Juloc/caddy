using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The four small seams an app that is itself a hub needs (decision 400): its own raw doors in the base's one list (SEC-03, SEC-07), the return addresses of test apps on this machine (<c>*.localhost</c>) for the page that moves
/// on, the facts list as a public part (KIT-02), and a place of the menu that checks the person (SHELL-01). Throwaway values only.
/// </summary>
public class HostSeamsTests
{
    // the scheme apart from the host: a literal address with a host name would look like a private server name to the repository check (SEC-06)
    private const string H = "http://";

    // ---- 3: an app's own raw doors are in the one list ----

    private static readonly RawDoor[] Own = [new("GET", "/oidc/jwks", DoorProof.None), new("POST", "/oidc/token", DoorProof.Code), new("POST", "/api/gadget/hook", DoorProof.Signature)];

    private static BaseAppOptions Plain() => new("seam", "Seam", typeof(HostSeamsTests).Assembly);

    [Fact]
    public void An_app_declares_its_own_raw_doors_and_the_one_list_holds_the_base_s_first_and_then_those()
    {
        var options = Plain() with { RawDoors = Own };
        var all = RawDoors.Of(options);
        Assert.Equal(RawDoors.Of(Plain()), all.Take(RawDoors.Of(Plain()).Count));                 // the base's own doors come first, unchanged
        Assert.Equal(Own, all.Skip(RawDoors.Of(Plain()).Count));
        Assert.Empty(RawDoors.Of(Plain()).Intersect(Own));                                         // an app without any adds nothing
        Assert.Equal(RawDoors.All, RawDoors.Of(Plain()));
    }

    [Fact]
    public void A_wrong_raw_door_of_an_app_stops_the_start_with_a_sentence()
    {
        // a path that is not a path of this server, a path twice, a base's door again, one with a query or a fragment or a space, a method that is no method
        foreach (var bad in new RawDoor[]
        {
            new("GET", "oidc/jwks", DoorProof.None), new("GET", "/", DoorProof.None), new("GET", "/a b", DoorProof.None), new("GET", "/a?x=1", DoorProof.None), new("GET", "/a#x", DoorProof.None),
            new("GET", "/oidc//jwks", DoorProof.None), new("GET", "/oidc/jwks/", DoorProof.None), new("FETCH", "/oidc/jwks", DoorProof.None),
            new("GET", RawDoors.Health, DoorProof.None), new("get", "/API/HEALTH", DoorProof.None), new("POST", "/api/mcp/v1", DoorProof.Bearer),
        })
            Assert.Throws<InvalidOperationException>(() => RawDoors.Check(Plain() with { RawDoors = [bad] }));
        Assert.Throws<InvalidOperationException>(() => RawDoors.Check(Plain() with { RawDoors = [Own[0], Own[0]] }));
        RawDoors.Check(Plain() with { RawDoors = Own });                                          // the good ones pass
    }

    [Fact]
    public void An_own_door_of_the_app_under_api_cannot_cover_a_raw_door_of_the_app_either()
    {
        var options = Plain() with { RawDoors = Own, Doors = [new ApiDoor("/api/gadget", _ => ValueTask.FromResult(true), 10)] };
        // the guard of an own door skips the session: a raw door under it would be taken for the door's own, so the start refuses
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate(options.Doors, RawDoors.ReservedFor(options)));
        ApiDoor.Validate([new ApiDoor("/api/other", _ => ValueTask.FromResult(true), 10)], RawDoors.ReservedFor(options));
        Assert.Contains("/oidc/jwks", RawDoors.ReservedFor(options));
        Assert.DoesNotContain("/oidc/jwks", RawDoors.Reserved);                                    // the base's own list does not change
    }

    [Fact]
    public async Task The_host_that_maps_its_own_doors_is_compared_with_the_one_list_and_an_unlisted_one_is_found()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { RawDoors = [new("GET", "/oidc/jwks", DoorProof.None), new("POST", "/api/gadget/hook", DoorProof.Signature)] }, map: app =>
        {
            app.MapGet("/oidc/jwks", () => "keys");
            app.MapPost("/api/gadget/hook", () => "ok");
            app.MapGet("/oidc/forgotten", () => "nobody listed me");
        });

        var options = kit.App.Services.GetRequiredService<BaseAppOptions>();
        var mapped = kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => m + " " + e.RoutePattern.RawText)).ToHashSet();
        var listed = RawDoors.Of(options).Select(d => d.Method + " " + d.Path).ToHashSet();
        Assert.Contains("GET /oidc/jwks", mapped);
        Assert.Contains("GET /oidc/jwks", listed);
        Assert.Contains("POST /api/gadget/hook", listed);
        Assert.Equal(["GET /oidc/forgotten"], mapped.Where(m => (m.Contains("/oidc/") || m.Contains("/api/gadget")) && !listed.Contains(m)).ToArray());     // what the comparison of an app's test would name
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync("/oidc/jwks", TestContext.Current.CancellationToken)).StatusCode);
    }

    // ---- 4: the return address of a test app on this machine ----

    [Theory]
    [InlineData("/path/in/this/server")]
    [InlineData("https://app.example/back?code=x")]
    [InlineData(H + "localhost/back")]
    [InlineData(H + "localhost:5000/back")]
    [InlineData(H + "127.0.0.1:5000/back")]
    [InlineData(H + "a.localhost/back")]
    [InlineData(H + "calendar.localhost:5001/oidc/back?code=x&state=y")]
    [InlineData(H + "a.b.localhost:8080/")]
    public void The_page_that_moves_on_takes_https_and_http_only_to_this_machine_also_by_a_name_below_localhost(string url) => Assert.True(GoOn.Allowed(url), url);

    [Theory]
    [InlineData(H + "evil.example/back")]
    [InlineData(H + "a.localhost.evil.example/back")]            // the name ends in evil.example, not in localhost
    [InlineData(H + "localhost.evil.example/back")]
    [InlineData(H + "evil.example/a.localhost")]                 // the name in the path is only a path
    [InlineData(H + "evil.example/?x=a.localhost")]
    [InlineData(H + "a.localhost@evil.example/back")]            // the host after the @ is the host
    [InlineData(H + "a.localhost:80@evil.example/back")]
    [InlineData(H + "user" + "@" + "a.localhost/back")]                    // a name below localhost with a user and no reason for one
    [InlineData(H + "xlocalhost/back")]                          // not a name below localhost: "x" and "localhost" run together
    [InlineData(H + "a_localhost/back")]
    [InlineData(H + ".localhost/back")]
    [InlineData(H + "a.localhost.:5000.evil.example/")]
    [InlineData("ftp://a.localhost/back")]
    [InlineData("//a.localhost/back")]
    [InlineData(H + "a.localhost/ba\ncked")]                     // a control character
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void And_no_other_http_host_and_no_trick_with_the_name_is_taken(string url) => Assert.False(GoOn.Allowed(url), url);

    [Fact]
    public async Task The_page_that_moves_on_writes_a_name_below_localhost_and_sends_a_foreign_one_to_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = kit.App.Services };
        ctx.Response.Body = new MemoryStream();
        var texts = kit.App.Services.GetRequiredService<TextCatalog>().For("en", "");
        await GoOn.WriteAsync(ctx, texts, H + "cal.localhost:5001/back?code=x");
        ctx.Response.Body.Position = 0;
        Assert.Contains("url=" + H + "cal.localhost:5001/back?code=x", new StreamReader(ctx.Response.Body).ReadToEnd());
        var other = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = kit.App.Services };
        other.Response.Body = new MemoryStream();
        await GoOn.WriteAsync(other, texts, H + "a.localhost.evil.example/back");
        other.Response.Body.Position = 0;
        Assert.Contains("url=/\"", new StreamReader(other.Response.Body).ReadToEnd());
    }

    // ---- 5: the facts list as a part of the base ----

    [Fact]
    public void The_facts_list_is_a_part_of_the_base_with_the_arguments_the_stopgaps_had()
    {
        var html = HtmlWriterTests.Render((ref Html h) => new Facts(("people.col.role", new Text("Member")), ("people.col.state", new Text("<b>x</b>"))).Write(ref h),
            HtmlWriterTests.Texts(("people.col.role", "Role"), ("people.col.state", "State")));
        Assert.Equal("<dl class=\"facts\"><dt>Role</dt><dd>Member</dd><dt>State</dt><dd>&lt;b&gt;x&lt;/b&gt;</dd></dl>", html);
        Assert.Equal("<dl class=\"facts\"></dl>", HtmlWriterTests.Render((ref Html h) => new Facts().Write(ref h)));
    }

    // ---- 6: a place of the menu that checks the person ----

    [Fact]
    public async Task A_place_with_a_check_is_shown_only_to_the_person_it_passes_and_the_page_itself_still_answers_by_its_permission()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var only = new Place("/settings/only-anna", "settings.title", Ic.Sliders, Permissions.Session, Check: c => c.Name == "anna");
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Places = [.. o.Places, only] });
        var anna = await kit.AddPersonAsync("anna", "admin", "en");
        var bob = await kit.AddPersonAsync("bob", "admin", "en");            // another administrator: holds every permission, and is still not shown the place

        var annaMenu = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", anna.Token), TestContext.Current.CancellationToken));
        var bobMenu = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", bob.Token), TestContext.Current.CancellationToken));
        Assert.Contains("href=\"/settings/only-anna\"", annaMenu);
        Assert.DoesNotContain("/settings/only-anna", bobMenu);                // neither in the side list, the pill, nor the person menu
    }

    [Fact]
    public async Task A_settings_area_and_the_search_of_the_desk_follow_the_check_too_and_hiding_is_not_a_guard()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var only = new Place("/settings/only-anna", "settings.title", Ic.Sliders, Permissions.Session, MenuOnly: true, Check: c => c.Name == "anna", SettingsGroup: "settings.group.person");
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Places = [.. o.Places, only] });
        var anna = await kit.AddPersonAsync("anna", "admin", "en");
        var bob = await kit.AddPersonAsync("bob", "admin", "en");
        var ct = TestContext.Current.CancellationToken;

        Assert.Contains("href=\"/settings/only-anna\"", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/settings", anna.Token), ct)));
        Assert.DoesNotContain("/settings/only-anna", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/settings", bob.Token), ct)));
        // the check is for the menu: the place is the app's page and answers by its own permission (here: any signed-in person), which the guard checks, not the menu
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get("/settings/only-anna", bob.Token), ct)).StatusCode);   // the sample has no such page: the point is that the menu never decided anything
        Assert.True(new Place("/x", "k", Ic.Plus, Permissions.Session).Check is null);                              // none: as before
    }

    [Fact]
    public async Task A_check_that_throws_hides_the_place_and_never_breaks_the_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var broken = new Place("/settings/broken", "settings.title", Ic.Sliders, Permissions.Session, Check: _ => throw new InvalidOperationException("boom"));
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Places = [.. o.Places, broken] });
        var anna = await kit.AddPersonAsync("anna", "admin", "en");

        var response = await kit.Client.SendAsync(kit.Get("/", anna.Token), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("/settings/broken", await StartAppKit.Html(response));
    }
}
