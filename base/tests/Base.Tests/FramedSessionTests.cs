using System.Net;
using Base.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The framed session (decision 759, AUTH-02): the cookie of an app in a cross-site frame, made only by the hand-over, read only as the rule says, renewed on a frame navigation, ended with the other.</summary>
public class FramedSessionTests
{
    private const string Framed = "startapp_fsid", SecureFramed = "__Host-startapp_fsid";

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson FramedAs)> StartAsync(TestDb db, bool https = false)
    {
        var kit = await StartAppKit.StartAsync(db, https);
        var member = await kit.AddPersonAsync("Test Person", "member");
        // the session a hand-over makes: of the same person, marked framed
        var token = await kit.Accounts.Sessions.CreateAsync(member.Id, TestAccounts.Ip, "test agent", TestContext.Current.CancellationToken, framed: true);
        var form = await db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(token));
        return (kit, member, new TestPerson(member.Id, token, form!));
    }

    private static HttpRequestMessage Frame(StartAppKit kit, string url, TestPerson who, string? site, string? dest = "iframe", string? mode = "navigate", string? cookieName = null)
    {
        var r = kit.Get(url, who.Token, cookieName ?? Framed);
        if (site is not null) r.Headers.Add("Sec-Fetch-Site", site);
        if (dest is not null) r.Headers.Add("Sec-Fetch-Dest", dest);
        if (mode is not null) r.Headers.Add("Sec-Fetch-Mode", mode);
        return r;
    }

    private static Task<HttpResponseMessage> SendAsync(StartAppKit kit, HttpRequestMessage r) => kit.Client.SendAsync(r, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_hand_over_makes_the_framed_cookie_with_none_and_partitioned_and_under_https_the_host_prefix_and_secure()
    {
        foreach (var https in new[] { false, true })
        {
            await using var db = await TestDb.CreateAsync(migrate: false);
            var (kit, member, _) = await StartAsync(db, https);
            await using var _ = kit;
            var sessionId = await db.ScalarAsync<Guid>("select id from sessions where user_id = $1 and not framed", member.Id);
            var code = (await kit.App.Services.GetRequiredService<FrameHandovers>().MakeAsync(sessionId)).Value;
            var post = await SendAsync(kit, kit.Post("/sign-in/frame", null, null, [new("code", code), new("next", "/items")]));
            Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
            Assert.Equal("/items", post.Headers.Location!.OriginalString);
            var name = https ? SecureFramed : Framed;
            var (value, header) = StartAppKit.SetCookie(post, name);
            Assert.False(string.IsNullOrEmpty(value));
            Assert.Contains("samesite=none", header!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("partitioned", header, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("domain=", header, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(https, header!.Contains("secure", StringComparison.OrdinalIgnoreCase));
            if (https) Assert.DoesNotContain("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
            // the cookie works for the frame, and the person's devices show the session as one of a window
            var request = Frame(kit, "/account", new TestPerson(member.Id, value!, ""), "cross-site", cookieName: name);
            request.Headers.Add("Accept-Language", "en");
            var visit = await SendAsync(kit, request);
            Assert.Equal(HttpStatusCode.OK, visit.StatusCode);
            Assert.Contains("in a window of the hub", await visit.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task The_framed_cookie_is_refused_on_a_cross_site_request_that_is_not_a_frame_navigation_and_without_fetch_metadata()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, framed) = await StartAsync(db);
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, Frame(kit, "/account", framed, "same-origin", "empty", "cors"))).StatusCode);        // a fetch of the frame itself
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, Frame(kit, "/account", framed, "none", "document"))).StatusCode);                    // an address typed
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, Frame(kit, "/account", framed, "cross-site", "iframe"))).StatusCode);               // the desk loads the frame
        foreach (var (site, dest, mode) in new[] { ("cross-site", "document", "navigate"), ("cross-site", "empty", "cors"), ("cross-site", "image", "no-cors"), ("same-site", "document", "navigate"), ("same-site", "empty", "cors") })
        {
            var r = await SendAsync(kit, Frame(kit, "/account", framed, site, dest, mode));
            Assert.True(r.StatusCode == HttpStatusCode.SeeOther && r.Headers.Location!.OriginalString.StartsWith("/sign-in"), $"{site} {dest}: {r.StatusCode}");
        }
        var silent = await SendAsync(kit, Frame(kit, "/account", framed, null, null, null));
        Assert.Equal(HttpStatusCode.SeeOther, silent.StatusCode);                                                                                 // a browser that says nothing
        // a post from another site is no post of the frame either: the origin check stays
        var forged = kit.Post("/preferences", framed, framed.FormToken, [new("scheme", "dark")], origin: "https://evil.example", cookieName: Framed);
        forged.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(kit, forged)).StatusCode);
    }

    [Fact]
    public async Task The_normal_cookie_is_read_first_and_a_session_that_ended_signs_the_frame_out()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, framed) = await StartAsync(db);
        await using var _ = kit;
        // a normal cookie that is not a session wins over the framed one: no fallback
        var both = kit.Get("/account", "not-a-session", StartAppKit.Cookie, Framed + "=" + framed.Token);
        both.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.SeeOther, (await SendAsync(kit, both)).StatusCode);
        // ending the framed session in the person's devices ends it like any other
        var id = await db.ScalarAsync<Guid>("select id from sessions where hash = $1", SessionTokens.Hash(framed.Token));
        await db.ExecAsync("delete from sessions where id = $1", id);
        Assert.Equal(HttpStatusCode.SeeOther, (await SendAsync(kit, Frame(kit, "/account", framed, "same-origin", "document"))).StatusCode);
    }

    [Fact]
    public async Task The_framed_cookie_is_renewed_on_a_frame_navigation_with_the_same_attributes_and_not_on_a_fetch()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, framed) = await StartAsync(db, https: true);
        await using var _ = kit;
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours' where framed");
        // a fetch of the frame does not renew (its answer may not reach the browser)
        var fetch = await SendAsync(kit, Frame(kit, "/account", framed, "same-origin", "empty", "cors", SecureFramed));
        Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
        Assert.Null(StartAppKit.SetCookie(fetch, SecureFramed).Value);
        // a frame navigation does, and writes the framed cookie again, not the normal one
        var nav = await SendAsync(kit, Frame(kit, "/account", framed, "cross-site", "iframe", "navigate", SecureFramed));
        Assert.Equal(HttpStatusCode.OK, nav.StatusCode);
        var (fresh, header) = StartAppKit.SetCookie(nav, SecureFramed);
        Assert.False(string.IsNullOrEmpty(fresh));
        Assert.NotEqual(framed.Token, fresh);
        Assert.Contains("samesite=none", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("partitioned", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", header, StringComparison.OrdinalIgnoreCase);
        Assert.Null(StartAppKit.SetCookie(nav, StartAppKit.SecureCookie).Value);
        // the renewed value works
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, Frame(kit, "/account", new TestPerson(member.Id, fresh!, ""), "cross-site", "iframe", "navigate", SecureFramed))).StatusCode);
    }

    [Fact]
    public async Task Signing_out_clears_both_cookies_and_ends_the_session_of_the_frame()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, framed) = await StartAsync(db);
        await using var _ = kit;
        var post = kit.Post("/sign-out", framed, framed.FormToken, [], cookieName: Framed, extra: ("Sec-Fetch-Site", "same-origin"));
        var r = await SendAsync(kit, post);
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        var (normal, normalHeader) = StartAppKit.SetCookie(r, StartAppKit.Cookie);
        var (framedValue, framedHeader) = StartAppKit.SetCookie(r, Framed);
        Assert.Equal("", normal);
        Assert.Equal("", framedValue);
        Assert.Contains("samesite=none", framedHeader!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("partitioned", framedHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where hash = $1", SessionTokens.Hash(framed.Token)));
        Assert.NotNull(normalHeader);
    }

    [Fact]
    public async Task The_other_readers_of_the_session_cookie_follow_the_same_rule_as_the_pages()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, framed) = await StartAsync(db);
        await using var _ = kit;
        var reader = new SessionReader(db.Data);
        var cookie = kit.App.Services.GetRequiredService<Base.Web.Auth.SessionCookie>();
        var app = new Base.Service.AppId("startapp");
        Microsoft.AspNetCore.Http.HttpRequest Request(string? normal, params (string, string)[] headers)
        {
            var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            ctx.Request.Headers.Cookie = (normal is null ? "" : "startapp_sid=" + normal + "; ") + Framed + "=" + framed.Token;
            foreach (var (n, v) in headers) ctx.Request.Headers[n] = v;
            return ctx.Request;
        }
        // the own origin, and a frame navigation: the framed session is read
        Assert.Equal(member.Id, (await reader.ResolveAsync(Request(null, ("Sec-Fetch-Site", "same-origin")), app))!.UserId);
        Assert.Equal(framed.Token, cookie.Read(Request(null, ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Site", "cross-site"))));
        // a cross-site request that is no frame, and a request that says nothing: nobody
        Assert.Null(await reader.ResolveAsync(Request(null, ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Site", "cross-site")), app));
        Assert.Null(cookie.Read(Request(null)));
        // the normal cookie comes first
        Assert.Equal("normal-value", cookie.Read(Request("normal-value", ("Sec-Fetch-Site", "same-origin"))));
    }
}
