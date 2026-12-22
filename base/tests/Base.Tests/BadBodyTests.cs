using System.Net;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// SEC-04: a body that is no form (no Content-Type, a type that is not a form's, or no body at all) is refused like every other refused request: a calm 400 with a code, never a 500 (found by the pilot: reading the form of such a body
/// threw). The page, the door's own page, the raw door and the service endpoint answer alike.
/// </summary>
public class BadBodyTests
{
    private static HttpRequestMessage Bare(string url, HttpContent? content, string? origin, string? cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if (origin is not null) req.Headers.Add("Origin", origin);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        req.Headers.Add("Accept-Language", "en");
        return req;
    }

    /// <summary>A body without any Content-Type header.</summary>
    private static ByteArrayContent Untyped(string text)
    {
        var c = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
        c.Headers.ContentType = null;
        return c;
    }

    [Fact]
    public async Task A_post_to_a_page_without_a_form_is_a_400_never_a_500()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("mia", "member");
        var cookie = StartAppKit.Cookie + "=" + member.Token;

        foreach (var url in new[] { "/items/new", "/sign-in" })
        {
            var who = url == "/sign-in" ? null : cookie;
            HttpContent?[] bodies = [Untyped("title=x"), Untyped(""), null, new StringContent("title=x", System.Text.Encoding.UTF8, "text/plain"), new StringContent("{}", System.Text.Encoding.UTF8, "application/json")];
            foreach (var body in bodies)
            {
                var response = await kit.Client.SendAsync(Bare(url, body, kit.Origin, who), TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sk_items"));
    }

    [Fact]
    public async Task A_raw_door_without_a_form_answers_the_same()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var response = await kit.Client.SendAsync(Bare(HubPaths.Begin, Untyped("x=1"), kit.Origin, null), TestContext.Current.CancellationToken);
        Assert.True((int)response.StatusCode is >= 400 and < 500, response.StatusCode.ToString());
        response = await kit.Client.SendAsync(Bare(HubPaths.BackChannelLogout, Untyped("x=1"), null, null), TestContext.Current.CancellationToken);
        Assert.True((int)response.StatusCode is >= 400 and < 500, response.StatusCode.ToString());
    }

    [Fact]
    public async Task A_service_endpoint_without_json_answers_400_with_its_code()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("mia", "member");
        var cookie = StartAppKit.Cookie + "=" + member.Token;
        HttpContent?[] bodies = [Untyped("title=x"), Untyped(""), null, new StringContent("title=x", System.Text.Encoding.UTF8, "text/plain")];
        foreach (var body in bodies)
        {
            var req = Bare("/api/v1/items", body, kit.Origin, cookie);
            req.Headers.Add("X-Base", "1");
            var response = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("\"error\":\"invalid\"", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }
}
