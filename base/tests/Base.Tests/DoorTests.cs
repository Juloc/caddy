using System.Net;
using System.Text.Json;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// SEC-07: an own door under /api that the app protects itself (a bearer key, no cookie, no Origin), on the host of 1.0. The door guard is the code of the guard of 0.x, moved; a request outside
/// every door goes on to the pages and the app's own routes, which guard themselves (SEC-03). The paths the 0.x guard also answered with 401 (the JSON endpoints of the base) are gone with it:
/// what is left to prove is that a key opens nothing but its own door, and that a session opens no door.
/// </summary>
public class DoorTests
{
    private const string Key = "Bearer test-key-0001";

    private static ValueTask<bool> KeyOk(HttpContext ctx) => ValueTask.FromResult(ctx.Request.Headers.Authorization == Key);

    /// <summary>The routes the app of a test adds: two under the door, one outside it. The handler says whether anybody resolved who is asking.</summary>
    internal static void MapRoutes(WebApplication app)
    {
        app.MapMethods("/api/dev/assets/{id}", ["GET", "POST", "PUT", "PATCH", "DELETE"], async (string id, HttpContext ctx) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            return Results.Json(new { id, identity = ctx.RequestServices.GetRequiredService<Base.Service.RequestScope>().Caller is not null, length = body.Length });
        });
        app.MapGet("/api/dev10/x", () => "outside");
    }

    private static Task<StartAppKit> StartAsync(TestDb db, params ApiDoor[] doors) => StartAppKit.StartAsync(db, options: o => o with { Doors = doors }, map: MapRoutes);

    private static HttpRequestMessage Door(HttpMethod method, string url = "/api/dev/assets/7", string? key = Key, string? cookie = null, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, url) { Content = content };
        if (key is not null) req.Headers.TryAddWithoutValidation("Authorization", key);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return req;                                   // no X-Base, no Origin
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();

    private static readonly HttpMethod[] Methods = [HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete];

    [Fact]
    public async Task A_door_answers_401_without_a_passing_check_for_every_method()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1024));
        foreach (var m in Methods)
        {
            foreach (var key in new string?[] { null, "Bearer wrong", "Bearer" })
            {
                var r = await kit.Client.SendAsync(Door(m, key: key));
                Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
                Assert.Equal("auth.none", (await Json(r)).GetProperty("error").GetString());   // the base's error shape
            }
        }
    }

    [Fact]
    public async Task A_passing_check_needs_neither_the_header_nor_the_origin_and_sets_no_identity()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1024));
        foreach (var m in Methods)
        {
            var r = await kit.Client.SendAsync(Door(m, content: m == HttpMethod.Get ? null : new StringContent("abc")));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var json = await Json(r);
            Assert.Equal("7", json.GetProperty("id").GetString());
            Assert.False(json.GetProperty("identity").GetBoolean());
            Assert.Equal("no-store", r.Headers.CacheControl!.ToString());                      // the rest of the pipeline still applies
            Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Fact]
    public async Task A_valid_session_cookie_alone_never_opens_a_door_and_is_not_read_inside_one()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1024));
        var cookie = StartAppKit.Cookie + "=" + (await kit.AddPersonAsync("jul", "admin")).Token;
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Door(HttpMethod.Get, "/", key: null, cookie: cookie))).StatusCode);   // the cookie is good: a page opens

        foreach (var m in Methods)
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Door(m, key: null, cookie: cookie))).StatusCode);

        // with the key and the cookie: the key opens it, the cookie is ignored (nobody is resolved, no rotated cookie sent back)
        var both = await kit.Client.SendAsync(Door(HttpMethod.Get, cookie: cookie));
        Assert.Equal(HttpStatusCode.OK, both.StatusCode);
        Assert.False((await Json(both)).GetProperty("identity").GetBoolean());
        Assert.False(both.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Another_spelling_of_the_path_is_still_the_door()
    {
        // Routing ignores case, so /api/V1/... reaches the same endpoint. The door must cover it too: otherwise a session cookie would be all it takes.
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1024));
        var cookie = StartAppKit.Cookie + "=" + (await kit.AddPersonAsync("jul", "admin")).Token;

        foreach (var url in new[] { "/api/DEV/assets/7", "/API/dev/assets/7", "/Api/Dev/Assets/7" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Door(HttpMethod.Get, url, key: null, cookie: cookie))).StatusCode);
            var browser = Door(HttpMethod.Post, url, key: null, cookie: cookie);                         // with the header and the Origin of a browser
            browser.Headers.Add("X-Base", "1"); browser.Headers.Add("Origin", kit.Origin);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(browser)).StatusCode);
            var withKey = await kit.Client.SendAsync(Door(HttpMethod.Get, url, cookie: cookie));
            Assert.Equal(HttpStatusCode.OK, withKey.StatusCode);
            Assert.False((await Json(withKey)).GetProperty("identity").GetBoolean());
        }
    }

    [Fact]
    public async Task A_passed_check_reaches_nothing_outside_the_door()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1024));
        // whole segments: /api/dev10 is not under /api/dev, so the door does not ask its check there (the route is the app's own and answers by itself)
        Assert.Equal("outside", await (await kit.Client.SendAsync(Door(HttpMethod.Get, "/api/dev10/x", key: null))).Content.ReadAsStringAsync());
        // the key is worth nothing to the pages of the base: they still want a session (a page) or the token and the origin (a post)
        foreach (var url in new[] { "/", "/people", "/account", "/settings/installation" })
        {
            var page = await kit.Client.SendAsync(Door(HttpMethod.Get, url));
            Assert.Equal(HttpStatusCode.SeeOther, page.StatusCode);
            Assert.StartsWith("/sign-in", page.Headers.Location!.OriginalString);
        }
        var post = Door(HttpMethod.Post, "/sign-out", content: new FormUrlEncodedContent([]));          // the key, but neither the header, the origin nor a session
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(post)).StatusCode);
        // another spelling of a path outside is not the door either
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Door(HttpMethod.Get, "/api/DEV10/x", key: null))).StatusCode);
    }

    [Fact]
    public async Task A_body_over_the_limit_of_the_door_is_refused_declared_and_while_reading()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using (var kit = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 10)))
        {
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Door(HttpMethod.Post, content: new StringContent("0123456789")))).StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(Door(HttpMethod.Post, content: new StringContent("0123456789X")))).StatusCode);
            // no declared length: cut off while the body is read
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(Door(HttpMethod.Post, content: new Unsized(new string('x', 500))))).StatusCode);
        }
        // the limit is the door's own, not the 64 KiB of the rest
        await using var wide = await StartAsync(db, new ApiDoor("/api/dev", KeyOk, 1 << 20));
        Assert.Equal(HttpStatusCode.OK, (await wide.Client.SendAsync(Door(HttpMethod.Post, content: new StringContent(new string('x', 200_000))))).StatusCode);
    }

    [Fact]
    public async Task A_check_that_fails_lets_nobody_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/dev", _ => throw new InvalidOperationException("boom"), 1024));
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Door(HttpMethod.Get))).StatusCode);
    }

    [Fact]
    public async Task An_app_without_doors_behaves_as_before()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        // no door: the base reads no key anywhere, and the route is the app's own, answered without anybody resolved
        var ok = await kit.Client.SendAsync(Door(HttpMethod.Get));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.False((await Json(ok)).GetProperty("identity").GetBoolean());
        // a key means nothing to a page, and the base's own pages still guard themselves
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(Door(HttpMethod.Get, "/"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Door(HttpMethod.Post, "/sign-out", content: new FormUrlEncodedContent([])))).StatusCode);
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/")]
    [InlineData("/v1")]
    [InlineData("/api/v1/")]
    [InlineData("/api//v1")]
    [InlineData("/api/v 1")]
    [InlineData("/api/v1/../auth")]
    [InlineData("/api/{id}")]
    [InlineData("/API/v1")]
    [InlineData("/api/auth")]
    [InlineData("/api/auth/hub")]
    [InlineData("/api/setup")]
    [InlineData("/api/invite")]
    [InlineData("/api/account")]
    [InlineData("/api/account/x")]
    [InlineData("/api/health")]
    [InlineData("/api/about")]
    [InlineData("/api/people")]
    [InlineData("/api/people/x")]
    [InlineData("/api/settings")]
    [InlineData("/api/instance-settings")]
    [InlineData("/api/hub-settings")]
    public void A_door_cannot_sit_on_the_base_or_be_malformed(string prefix)
    {
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor(prefix, KeyOk, 10)], RawDoors.All.Select(d => d.Path)));
    }

    [Fact]
    public void A_door_needs_a_check_and_may_not_cover_a_path_the_base_serves_or_another_door()
    {
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/dev", null!, 10)], []));
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/dev", KeyOk, 10)], ["/api/dev/open"]));
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/dev", KeyOk, 10), new ApiDoor("/api/dev/x", KeyOk, 10)], []));
        ApiDoor.Validate([new ApiDoor("/api/dev", KeyOk, 10), new ApiDoor("/api/dev10", KeyOk, 10), new ApiDoor("/api/devices/v2", KeyOk, 10)], RawDoors.All.Select(d => d.Path));   // fine
    }

    [Fact]
    public async Task The_start_refuses_a_wrong_door()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(db, new ApiDoor("/api/auth", KeyOk, 10)));
    }

    internal sealed class Unsized(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text)).AsTask();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
