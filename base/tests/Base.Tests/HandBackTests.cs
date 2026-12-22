using System.Net;
using System.Text.RegularExpressions;
using Base.Service;
using Base.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Base.Tests;

/// <summary>
/// A sign-in handed back to a native app (decision 587, <see cref="PageResult.HandBack"/>): only a scheme the app named, the query encoded, status 200 with <c>Refresh</c> and a visible link, no script, and the code never in the log.
/// </summary>
public class HandBackTests
{
    [Page("/probe-hand", Permissions.Session)]
    public sealed class ProbeHand : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

        public override ValueTask<PageResult> Post(PageContext c, FormData form) =>
            ValueTask.FromResult(PageResult.HandBack(form.Get("scheme"), "paired", [("code", form.Get("code")), ("state", form.Get("state"))]));

        public override void Define(PageBody page)
        {
            page.Title("settings.title");
            page.Add(new Form("/probe-hand", Button.Primary("settings.title")));
        }
    }

    private static Task<StartAppKit> StartAsync(TestDb db, params string[] schemes) => StartAppKit.StartAsync(db,
        options: o => o with { HandBackSchemes = schemes },
        map: app => app.MapPages(t => t == typeof(ProbeHand), typeof(HandBackTests).Assembly));

    private static Task<(HttpResponseMessage Response, string Html)> SendAsync(StartAppKit kit, TestPerson who, string scheme, string code, string state = "s1") =>
        kit.SendFormAsync("/probe-hand", who, ("scheme", scheme), ("code", code), ("state", state));

    [Fact]
    public async Task An_allowed_scheme_answers_200_with_refresh_and_a_visible_link_with_the_same_address_and_no_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "junotes");
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, "junotes", "abc123", "xyz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0; url=junotes://paired?code=abc123&state=xyz", response.Headers.GetValues("Refresh").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var href = Regex.Match(html, "<a [^>]*href=\"(junotes://[^\"]*)\"").Groups[1].Value;
        Assert.Equal("junotes://paired?code=abc123&amp;state=xyz", href);                        // the same address, as an attribute
        Assert.Contains("Open the app", StartAppKit.Plain(html));
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);                                 // no inline script
        Assert.DoesNotMatch(@"\son[a-z]+=", html);
        Assert.DoesNotContain("abc123", kit.Logs.All);                                         // the code never reaches the log
    }

    [Fact]
    public async Task The_words_follow_the_language_of_the_person()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "junotes");
        var who = await kit.AddPersonAsync("Test Person", "member", "de");
        var (_, html) = await SendAsync(kit, who, "junotes", "abc");
        Assert.Contains("App öffnen", StartAppKit.Plain(html));
    }

    [Fact]
    public async Task Values_with_an_ampersand_an_equals_sign_and_a_hash_are_encoded_and_cannot_add_a_parameter_or_end_the_address()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "junotes");
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, "junotes", "a&b=c#d \"e\" <f> ü", "s&admin=1");
        var refresh = response.Headers.GetValues("Refresh").Single();
        Assert.Equal("0; url=junotes://paired?code=a%26b%3Dc%23d%20%22e%22%20%3Cf%3E%20%C3%BC&state=s%26admin%3D1", refresh);
        Assert.DoesNotContain("<f>", html);
        Assert.Contains("code=a%26b%3Dc%23d%20%22e%22%20%3Cf%3E%20%C3%BC&amp;state=s%26admin%3D1", html);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("junotes2")]
    public async Task A_scheme_that_is_not_on_the_list_is_a_500_with_no_refresh_and_no_address_in_the_log(string scheme)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "junotes");
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, scheme, "top-secret-code");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Refresh"));
        Assert.DoesNotContain("top-secret-code", html);
        Assert.Contains("not in HandBackSchemes", kit.Logs.All);
        Assert.DoesNotContain("top-secret-code", kit.Logs.All);
    }

    [Fact]
    public async Task An_app_without_a_list_hands_nothing_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var who = await kit.AddPersonAsync("Test Person", "member", "en");
        var (response, _) = await SendAsync(kit, who, "junotes", "abc");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Refresh"));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("javascript")]
    [InlineData("data")]
    [InlineData("file")]
    [InlineData("ms-msdt")]
    [InlineData("search-ms")]
    [InlineData("shell")]
    [InlineData("jar")]
    [InlineData("resource")]
    [InlineData("chrome-extension")]
    [InlineData("moz-extension")]
    [InlineData("ssh")]
    [InlineData("smb")]
    [InlineData("ldap")]
    [InlineData("market")]
    [InlineData("itms-services")]
    [InlineData("JunoTes")]
    [InlineData("juno notes")]
    [InlineData("1juno")]
    [InlineData("")]
    public void A_scheme_on_the_short_list_of_web_and_dangerous_ones_or_of_the_wrong_shape_throws_at_the_call_and_can_never_be_on_the_list(string scheme)
    {
        Assert.Throws<ArgumentException>(() => PageResult.HandBack(scheme, "paired", []));
        Assert.Throws<InvalidOperationException>(() => new HandBackSchemes([scheme]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a@b")]
    [InlineData("a:80")]
    [InlineData("a?b")]
    public void A_host_that_is_no_plain_name_throws_at_the_call(string host) => Assert.Throws<ArgumentException>(() => PageResult.HandBack("junotes", host, []));

    [Fact]
    public void A_query_without_a_name_or_a_very_long_one_throws_at_the_call()
    {
        Assert.Throws<ArgumentException>(() => PageResult.HandBack("junotes", "paired", [("", "x")]));
        Assert.Throws<ArgumentException>(() => PageResult.HandBack("junotes", "paired", [("code", new string('x', 3000))]));
        PageResult.HandBack("junotes", "paired", []);                                          // no query is fine
    }
    [Fact]
    public async Task A_value_with_a_line_break_cannot_split_the_header_or_the_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "junotes");
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, "junotes", "a\r\nSet-Cookie: x=1\r\n\r\n<b>x</b>", "s\nt");
        var refresh = Assert.Single(response.Headers.GetValues("Refresh"));
        Assert.Equal("0; url=junotes://paired?code=a%0D%0ASet-Cookie%3A%20x%3D1%0D%0A%0D%0A%3Cb%3Ex%3C%2Fb%3E&state=s%0At", refresh);
        Assert.False(response.Headers.Contains("Set-Cookie") && response.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith("x=")));
        Assert.DoesNotContain("<b>x</b>", html);
        Assert.Matches("href=\"junotes://paired\\?code=a%0D%0ASet-Cookie%3A%20x%3D1[^\"]*\"", html);
    }

    [Fact]
    public void An_empty_query_gives_scheme_and_host_and_nothing_more()
    {
        var result = PageResult.HandBack("junotes", "paired", []);
        Assert.Equal("junotes://paired", result.To);
    }
}
