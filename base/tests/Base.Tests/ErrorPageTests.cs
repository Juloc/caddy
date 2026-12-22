using System.Net;
using Base.Core;
using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The pages that say something went wrong (403, 404, 413, 429, 500) in the look of the door's cards: for a browser a page, for anything else the plain text, and always the same status.</summary>
public class ErrorPageTests
{
    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Viewer)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"));
    }

    private static HttpRequestMessage Html(HttpRequestMessage request, string accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8")
    {
        request.Headers.Add("Accept", accept);
        return request;
    }

    [Fact]
    public async Task A_browser_gets_a_page_for_403_and_a_script_keeps_the_plain_text_with_the_same_status()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, viewer) = await StartAsync(db);
        await using var _ = kit;

        var page = await kit.Client.SendAsync(Html(kit.Get("/items/new", viewer.Token)));
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Equal("text/html; charset=utf-8", page.Content.Headers.ContentType!.ToString());
        Assert.Equal("no-store", page.Headers.CacheControl!.ToString());
        var html = await StartAppKit.Html(page);
        Assert.Contains("<main class=\"auth\"><div class=\"auth-card\"><div class=\"state\" role=\"alert\"><span class=\"state-mark danger\">", html);
        Assert.Contains("<h1 class=\"auth-title\">Not allowed</h1>", html);                          // in the language of the person (the viewer reads English)
        Assert.Contains("<a class=\"btn\" href=\"/\">Back to the start</a>", html);
        Assert.Contains("<title>Not allowed · Start App</title>", html);
        Assert.Contains("Content-Security-Policy", string.Join(' ', page.Headers.Select(h => h.Key)));

        foreach (var accept in new[] { null, "application/json", "*/*", "text/plain" })
        {
            var req = kit.Get("/items/new", viewer.Token);
            if (accept is not null) req.Headers.Add("Accept", accept);
            var plain = await kit.Client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
            Assert.Equal("text/plain; charset=utf-8", plain.Content.Headers.ContentType!.ToString());
            Assert.Equal("403 Not allowed.", await plain.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task An_unknown_address_and_an_entry_that_is_not_yours_are_the_same_404_page_and_name_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db);
        await using var _ = kit;

        foreach (var who in new[] { null, member.Token })
        {
            var response = await kit.Client.SendAsync(Html(kit.Get("/no/such/page", who)));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var html = await StartAppKit.Html(response);
            Assert.Contains("<h1 class=\"auth-title\">", html);
            Assert.DoesNotContain("/no/such/page", html);
        }
        var german = await StartAppKit.Html(await kit.Client.SendAsync(Html(kit.Get("/nope", member.Token))));
        Assert.Contains("Seite nicht gefunden", german);
        Assert.Contains("<html lang=\"de\" data-radius=", german);
        // without Accept the answer is as short as it was
        var plain = await kit.Client.GetAsync("/no/such/page");
        Assert.Equal(HttpStatusCode.NotFound, plain.StatusCode);
        Assert.Equal("", await plain.Content.ReadAsStringAsync());
        // a file under the build id that is not there is a 404 of the files, not a page
        var file = await kit.Client.SendAsync(Html(new HttpRequestMessage(HttpMethod.Get, "/a/0000000000000000/x.css")));
        Assert.Equal(HttpStatusCode.NotFound, file.StatusCode);
        Assert.Equal("", await file.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Html(kit.Get($"/items/{Guid.NewGuid()}", viewer.Token)))).StatusCode);
    }

    [Fact]
    public async Task A_body_that_is_too_large_is_a_413_page_for_a_browser_and_a_short_text_for_a_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        var big = Html(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x", new string('n', 70 * 1024))));
        var response = await kit.Client.SendAsync(big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("Zu groß", await StartAppKit.Html(response));
        var plain = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x", new string('n', 70 * 1024))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, plain.StatusCode);
        Assert.Equal("413 The request is too large.", await plain.Content.ReadAsStringAsync());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items"));
    }

    [Fact]
    public async Task A_failure_of_the_server_is_a_500_page_without_a_trace_or_a_message_and_one_line_in_the_log()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("drop table sk_items");                                              // the list can no longer be read: an exception nobody expected

        var response = await kit.Client.SendAsync(Html(kit.Get("/", member.Token)));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var html = await StartAppKit.Html(response);
        Assert.Contains("<h1 class=\"auth-title\">Etwas ist schiefgegangen</h1>", html);
        foreach (var leak in new[] { "sk_items", "Npgsql", "relation", "Exception", "   at ", "42P01", "select " }) Assert.DoesNotContain(leak, html);
        Assert.Equal(1, kit.Logs.Lines.Count(l => l.Contains("Unexpected error in GET /")));
        var plain = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal("500 Something went wrong on the server.", await plain.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_429_says_how_long_to_wait_and_sets_the_header()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _) = await StartAsync(db);
        await using var _ = kit;
        var errors = kit.App.Services.GetRequiredService<ErrorPages>();

        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.Accept = "text/html";
        ctx.Request.Headers.AcceptLanguage = "en";
        ctx.Response.Body = new MemoryStream();
        await errors.WriteAsync(ctx, Error.TooMany(42));
        ctx.Response.Body.Position = 0;
        var html = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        Assert.Equal(429, ctx.Response.StatusCode);
        Assert.Equal("42", ctx.Response.Headers.RetryAfter.ToString());
        Assert.Contains("Too many attempts. Please try again in 42 seconds.", html);
        Assert.Contains("<span class=\"state-mark\">", html);                                      // not red: waiting is not a fault

        var script = new DefaultHttpContext();
        script.Response.Body = new MemoryStream();
        await errors.WriteAsync(script, Error.TooMany(7));
        script.Response.Body.Position = 0;
        Assert.Equal("429 Too many attempts. Try again later.", await new StreamReader(script.Response.Body).ReadToEndAsync());
    }

    [Fact]
    public async Task Every_status_the_pages_can_answer_has_texts_in_both_languages()
    {
        var texts = Texts.Load(typeof(Page).Assembly);
        foreach (var language in Texts.Languages)
            foreach (var status in new[] { "400", "401", "403", "404", "405", "413", "429", "500", "other" })
                foreach (var part in new[] { "title", "text" })
                    Assert.True(texts[language].Has($"error.{status}.{part}"), $"error.{status}.{part} in {language}");
        await Task.CompletedTask;
    }
}
