using System.Net;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// SEC-04: the body a request may carry is limited, and a larger limit is declared where it applies and opens nothing. 0.x declared it on an endpoint (<c>WithMaxBody</c>, only behind a session); on
/// 1.0 a page declares it (<c>PageAttribute.MaxBody</c>: 64 KiB, the door's pages 4 KiB; proved in <see cref="PageGuardTests"/> and <see cref="DoorPageTests"/>) and an own door declares it
/// (<see cref="ApiDoor.MaxBodyBytes"/>, SEC-07), which these tests prove: declared and chunked, larger than the default and not leaking to a neighbour, and no way in for anybody.
/// </summary>
public class BodyLimitTests
{
    private const string Key = "Bearer test-key-0001";
    private const int Limit = 1000;

    private static ValueTask<bool> KeyOk(HttpContext ctx) => ValueTask.FromResult(ctx.Request.Headers.Authorization == Key);

    private static async Task<IResult> ReadBody(HttpContext ctx) => Results.Json(new { length = (await new StreamReader(ctx.Request.Body).ReadToEndAsync()).Length });

    private static Task<StartAppKit> StartAsync(TestDb db, params ApiDoor[] doors) =>
        StartAppKit.StartAsync(db, options: o => o with { Doors = doors }, map: app => { app.MapPut("/api/sites/{id}/files/{**path}", (Delegate)ReadBody); app.MapPut("/api/big/{id}", (Delegate)ReadBody); });

    private static HttpRequestMessage Put(string url, HttpContent content, string? key = Key)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = content };
        if (key is not null) req.Headers.TryAddWithoutValidation("Authorization", key);
        return req;
    }

    [Fact]
    public async Task An_endpoint_takes_the_body_it_declares_declared_and_chunked_and_not_more()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/sites", KeyOk, Limit));
        const string url = "/api/sites/abc/files/css/site/main.css";
        var c = kit.Client;

        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Put(url, new StringContent(new string('x', Limit))))).StatusCode);          // just under (exactly)
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Put(url, new DoorTests.Unsized(new string('x', Limit))))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put(url, new StringContent(new string('x', Limit + 1))))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put(url, new DoorTests.Unsized(new string('x', Limit + 1))))).StatusCode);
        // far above the default of 64 KiB is refused too, since the declared limit replaces the default in both directions
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put(url, new StringContent(new string('x', 70_000))))).StatusCode);
    }

    [Fact]
    public async Task A_larger_limit_than_the_default_is_possible_and_a_neighbour_keeps_the_default()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/big", KeyOk, 5 << 20));
        var c = kit.Client;

        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Put("/api/big/1", new StringContent(new string('x', 1 << 20))))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Put("/api/big/1", new DoorTests.Unsized(new string('x', 1 << 20))))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put("/api/big/1", new StringContent(new string('x', 6 << 20))))).StatusCode);

        // the neighbours keep their own: a page of the app takes 64 KiB and the pages of the door 4 KiB, whatever a door beside them declares
        var member = await kit.AddPersonAsync("mia", "member");
        var pageBody = new FormUrlEncodedContent([new("title", new string('x', 70_000)), new("_token", member.FormToken)]);
        var page = new HttpRequestMessage(HttpMethod.Post, "/items/new") { Content = pageBody };
        page.Headers.Add("Cookie", StartAppKit.Cookie + "=" + member.Token); page.Headers.Add("Origin", kit.Origin);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(page)).StatusCode);
        var signIn = new HttpRequestMessage(HttpMethod.Post, "/sign-in") { Content = new FormUrlEncodedContent([new("user", "jul"), new("password", new string('x', 5000))]) };
        signIn.Headers.Add("Origin", kit.Origin);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(signIn)).StatusCode);
    }

    [Fact]
    public async Task The_declared_limit_needs_a_session_and_the_usual_header()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, new ApiDoor("/api/sites", KeyOk, Limit));
        const string url = "/api/sites/abc/files/a.css";
        var c = kit.Client;

        // a door's limit opens nothing: without a passing check the answer is 401 whatever the size inside the limit
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Put(url, new StringContent("x"), key: null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Put(url, new StringContent(new string('x', 500)), key: "Bearer nonsense"))).StatusCode);
        // a page's limit counts only behind its guard: a post without a session is 401, one without the token is 403, whatever the size
        var member = await kit.AddPersonAsync("mia", "member");
        var big = () => new FormUrlEncodedContent([new("title", "x")]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/items/new") { Content = big() }.WithOrigin(kit.Origin))).StatusCode);
        var noToken = new HttpRequestMessage(HttpMethod.Post, "/items/new") { Content = big() }.WithOrigin(kit.Origin);
        noToken.Headers.Add("Cookie", StartAppKit.Cookie + "=" + member.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(noToken)).StatusCode);
    }

    // ---- a session endpoint that declares a larger body (found by the finance app, 1.0.1) ----

    private static int _ran;

    [ServiceEndpoint("POST", "/api/upload/probe", MaxBody = 1_000_000)]
    private sealed class BigPost : Service<Note, int>
    {
        public override ServiceInfo Info => new(Op.Execute, "items.write");
        protected override ValueTask<Result<int>> Run(Call<Note> c) { Interlocked.Increment(ref _ran); return ValueTask.FromResult<Result<int>>(c.In.Text.Length); }
    }

    public sealed record Note(string Text);

    private static HttpRequestMessage Post(string url, TestPerson? who, int chars, bool chunked = false)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, url);
        if (who is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
        r.Headers.Add("Origin", "http://localhost"); r.Headers.Add("X-Base", "1");
        var json = "{\"text\":\"" + new string('a', chars) + "\"}";
        r.Content = chunked ? new DoorTests.Unsized(json) : new StringContent(json);
        r.Content.Headers.ContentType = new("application/json");
        return r;
    }

    [Fact]
    public async Task A_service_endpoint_takes_its_declared_larger_body_only_for_an_allowed_caller()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, configure: b =>
        {
            b.Services.AddSingleton<BigPost>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<BigPost>());
        });
        var c = kit.Client;
        var member = await kit.AddPersonAsync("mia", "member");          // items.write
        var viewer = await kit.AddPersonAsync("vic", "viewer");          // items.read only
        const string url = "/api/upload/probe";

        _ran = 0;
        var ok = await c.SendAsync(Post(url, member, 200 * 1024));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, _ran);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Post(url, member, 200 * 1024, chunked: true))).StatusCode);
        Assert.Equal(2, _ran);

        // over the declared limit: refused, the service does not run
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Post(url, member, 1_100_000))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Post(url, member, 1_100_000, chunked: true))).StatusCode);

        // nobody and no permission: the larger limit opens nothing, and the service never runs
        var anon = await c.SendAsync(Post(url, null, 200 * 1024));
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        var denied = await c.SendAsync(Post(url, viewer, 200 * 1024));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(2, _ran);
    }

    [Fact]
    public void A_bad_limit_is_refused_when_the_endpoint_is_declared()
    {
        foreach (var bad in new long[] { -1, long.MinValue })
            Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/x", KeyOk, bad)], []));
        ApiDoor.Validate([new ApiDoor("/api/y", KeyOk, 1L << 30)], []);        // a large limit is the door's own to declare
        ApiDoor.Validate([new ApiDoor("/api/z", KeyOk, 1)], []);
    }
}

internal static class RequestExtensions
{
    public static HttpRequestMessage WithOrigin(this HttpRequestMessage request, string origin)
    {
        request.Headers.Add("Origin", origin);
        return request;
    }
}
