using System.Net;
using Base.Service;
using Base.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Base.Tests;

/// <summary>
/// The way out to another server after a post (<see cref="PageResult.RedirectOut"/>, SEC-02): the hosts are named by the code, the address must match one exactly, and the log never holds the query.
/// </summary>
public class RedirectOutTests
{
    // A few addresses are written as "https://" + host: RuleFileTests reads every address that starts with https and a host in code as a server name that must end in .example, and these hosts (upper case, a trailing dot, IPs, Unicode) are the point of the case.
    private static readonly string[] Bank = ["bank.example"];

    private static string? Check(string? address, string[]? hosts = null, bool development = false) =>
        OutRedirect.Refusal(address is null ? null : Uri.TryCreate(address, UriKind.RelativeOrAbsolute, out var u) ? u : null, hosts ?? Bank, development);

    // ---- refused ----

    [Theory]
    [InlineData("http://bank.example/auth")]                              // not https
    [InlineData("ftp://bank.example/auth")]
    [InlineData("https://evil.example/auth")]                                 // an unknown host
    [InlineData("https://bank.example.evil.example/auth")]                // the allowed host as the start of another
    [InlineData("https://evil-bank.example/auth")]                        // a longer host that ends the same
    [InlineData("https://sub.bank.example/auth")]                         // no subdomain
    [InlineData("https://example.com/auth")]                                  // no parent domain
    [InlineData("https://" + "bank.example./auth")]                            // a trailing dot is another name
    [InlineData("https://bank.example@evil.example/")]                    // the user part is the allowed host, the host is not
    [InlineData("https://bank.example:pw@bank.example/")]                     // any userinfo
    [InlineData("https://bank.example:8443/auth")]                        // not the default port
    [InlineData("https://bank.example:80/auth")]
    [InlineData("https://evil.example\\@bank.example/auth")]              // a backslash ends the host for the browser
    [InlineData("https://evil.example%2F@bank.example/auth")]
    [InlineData("https://evil.example#@bank.example/auth")]
    [InlineData("https://evil.example?@bank.example/auth")]
    [InlineData("https:/\\evil.example/auth")]
    [InlineData("//bank.example/auth")]                                   // no scheme
    [InlineData("/auth")]                                                     // relative
    [InlineData("auth")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("https://" + "bаnk.example/auth")]                             // a Cyrillic "a": another host after IDN
    public void An_address_that_is_not_exactly_an_allowed_host_over_https_is_refused(string address) =>
        Assert.NotNull(Check(address));

    [Fact]
    public void An_empty_or_missing_list_of_hosts_refuses_everything()
    {
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://bank.example/"), [], false));
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://bank.example/"), null, false));
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://bank.example/"), [""], false));
        Assert.NotNull(OutRedirect.Refusal(null, Bank, false));
    }

    [Theory]
    [InlineData("*.example.com")]
    [InlineData("*")]
    [InlineData(".example.com")]
    [InlineData("bank.example:443")]
    [InlineData("bank.example/")]
    [InlineData("https://bank.example")]
    [InlineData("user@bank.example")]
    [InlineData("bank.example.")]
    public void A_list_entry_that_is_no_plain_host_never_matches(string entry) =>
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://bank.example/auth"), [entry], false));

    // ---- allowed ----

    [Theory]
    [InlineData("https://bank.example/auth?x=1&state=abc#frag")]
    [InlineData("https://" + "BANK.EXAMPLE/auth")]                             // the host is compared without case
    [InlineData("https://bank.example:443/auth")]                         // the default port written out
    [InlineData("https://bank.example")]
    public void The_exact_host_over_https_on_the_default_port_is_allowed(string address) => Assert.Null(Check(address));

    [Fact]
    public void An_upper_case_host_in_the_list_matches_a_lower_case_address() => Assert.Null(Check("https://bank.example/", ["Bank.EXAMPLE"]));

    [Fact]
    public void An_international_host_in_Unicode_in_the_list_matches_its_punycode_in_the_address()
    {
        Assert.Null(Check("https://xn--bcher-kva.example/auth", ["bücher.example"]));
        Assert.Null(Check("https://" + "bücher.example/auth", ["xn--bcher-kva.example"]));
        Assert.Null(Check("https://" + "BÜCHER.example/auth", ["bücher.example"]));
        Assert.NotNull(Check("https://xn--bcher-kva.example/auth", ["bucher.example"]));
    }

    [Fact]
    public void Any_one_of_several_hosts_may_match() => Assert.Null(Check("https://auth.example/", ["bank.example", "auth.example"]));

    // ---- development: a loopback provider ----

    [Theory]
    [InlineData("http://localhost:5199/authorize?code=1", "localhost")]
    [InlineData("http://127.0.0.1:5199/authorize", "127.0.0.1")]
    [InlineData("http://[::1]:5199/authorize", "::1")]
    [InlineData("http://" + "LOCALHOST/authorize", "localhost")]
    [InlineData("https://localhost:5199/authorize", "localhost")]
    public void In_Development_a_loopback_address_in_the_list_may_use_http_and_any_port(string address, string host) =>
        Assert.Null(Check(address, [host], development: true));

    [Theory]
    [InlineData("http://localhost:5199/authorize", "localhost")]
    [InlineData("http://127.0.0.1:5199/authorize", "127.0.0.1")]
    [InlineData("http://[::1]:5199/authorize", "::1")]
    [InlineData("https://localhost:5199/authorize", "localhost")]
    [InlineData("http://localhost/authorize", "localhost")]
    public void Outside_Development_a_loopback_address_gets_no_exception(string address, string host) =>
        Assert.NotNull(Check(address, [host], development: false));

    [Theory]
    [InlineData("http://bank.example/authorize")]
    [InlineData("http://bank.example:5199/authorize")]
    [InlineData("https://bank.example:5199/authorize")]
    [InlineData("http://" + "192.0.2.7:5199/authorize")]
    [InlineData("http://" + "127.0.0.2:5199/authorize")]                           // only the three loopback names, not the whole 127 range
    [InlineData("http://localhost.evil.example:5199/authorize")]
    public void In_Development_a_host_that_is_not_loopback_still_needs_https_and_the_default_port(string address) =>
        Assert.NotNull(Check(address, ["bank.example", "192.0.2.7", "127.0.0.2", "localhost.evil.example"], development: true));

    [Fact]
    public void In_Development_a_loopback_address_must_still_be_in_the_list()
    {
        Assert.NotNull(Check("http://localhost:5199/authorize", Bank, development: true));
        Assert.NotNull(Check("http://localhost:5199/authorize", ["127.0.0.1"], development: true));
        Assert.NotNull(Check("http://" + "user@localhost:5199/authorize", ["localhost"], development: true));
    }

    // ---- the log ----

    [Fact]
    public void What_may_be_logged_is_the_host_and_the_path_and_nothing_else()
    {
        var line = OutRedirect.ForLog(new Uri("https://" + "BANK.EXAMPLE/auth/start?code=secret-1&state=secret-2#secret-3"));
        Assert.Equal("bank.example/auth/start", line);
        Assert.Equal("(not absolute)", OutRedirect.ForLog(new Uri("/auth?q=secret", UriKind.Relative)));
        Assert.DoesNotContain("secret", OutRedirect.Refusal(new Uri("https://evil.example/x?code=secret"), Bank, false));
    }

    // ---- through a page ----

    [Page("/probe-out", Permissions.Session)]
    public sealed class ProbeOut : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

        public override ValueTask<PageResult> Post(PageContext c, FormData form) =>
            ValueTask.FromResult(Uri.TryCreate(form.Get("to"), UriKind.RelativeOrAbsolute, out var to)
                ? PageResult.RedirectOut(to, form.Get("hosts") == "none" ? [] : ["bank.example", "localhost"])      // the hosts are fixed here, in the code
                : PageResult.Fail(Base.Core.Error.Invalid("invalid", "no address")));

        public override void Define(PageBody page)
        {
            page.Title("settings.title");
            page.Add(new Form("/probe-out", new FormControl("to", "settings.title", Form), Button.Primary("settings.title")));
        }
    }

    private static Task<StartAppKit> StartAsync(TestDb db, bool development) => StartAppKit.StartAsync(db,
        configure: b => { if (development) b.Environment.EnvironmentName = "Development"; },
        map: app => app.MapPages(t => t == typeof(ProbeOut), typeof(RedirectOutTests).Assembly));

    private static async Task<(HttpResponseMessage Response, string Html)> SendAsync(StartAppKit kit, TestPerson who, string to, params (string, string)[] more) =>
        await kit.SendFormAsync("/probe-out", who, [("to", to), .. more]);

    [Fact]
    public async Task A_page_that_answers_with_an_allowed_address_moves_on_with_no_store_and_the_security_headers_and_logs_no_query()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, development: false);
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, "https://bank.example/authorize?client=abc&state=top-secret#frag");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);                           // a page that moves on: a 303 from a form is refused by form-action (decision 239)
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("form-action 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.False(response.Headers.Contains("Set-Cookie") && response.Headers.GetValues("Set-Cookie").Any(c => c.Contains("max-age=0", StringComparison.OrdinalIgnoreCase)));
        var target = System.Text.RegularExpressions.Regex.Match(html, "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"").Groups[1].Value;
        Assert.Equal("https://bank.example/authorize?client=abc&amp;state=top-secret#frag", target);
        Assert.Contains("redirects out to bank.example/authorize", kit.Logs.All);
        Assert.DoesNotContain("top-secret", kit.Logs.All);
        Assert.DoesNotContain("client=abc", kit.Logs.All);
        Assert.DoesNotContain("#frag", kit.Logs.All);
    }

    [Theory]
    [InlineData("http://bank.example/authorize?state=top-secret")]
    [InlineData("https://evil.example/authorize?state=top-secret")]
    [InlineData("https://bank.example.evil.example/authorize?state=top-secret")]
    [InlineData("https://bank.example@evil.example/authorize?state=top-secret")]
    [InlineData("/authorize?state=top-secret")]
    [InlineData("https://bank.example:8443/authorize?state=top-secret")]
    [InlineData("http://localhost:5199/authorize?state=top-secret")]
    public async Task A_refused_address_is_a_500_with_nothing_sent_to_the_browser_and_the_log_has_no_query(string address)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, development: false);
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, address);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.DoesNotContain("refresh", html);
        Assert.DoesNotContain("evil.example", html);
        Assert.Contains("refused", kit.Logs.All);
        Assert.DoesNotContain("top-secret", kit.Logs.All);
    }

    [Fact]
    public async Task A_page_that_names_no_host_cannot_leave()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, development: false);
        var who = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await SendAsync(kit, who, "https://bank.example/authorize", ("hosts", "none"));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("refresh", html);
    }

    [Fact]
    public async Task Loopback_http_with_a_port_is_allowed_in_Development_and_refused_in_Production()
    {
        await using var devDb = await TestDb.CreateAsync(migrate: false);
        await using (var dev = await StartAsync(devDb, development: true))
        {
            var who = await dev.AddPersonAsync("Test Person", "member", "en");
            var (ok, html) = await SendAsync(dev, who, "http://localhost:5199/authorize?state=top-secret");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Contains("url=http://localhost:5199/authorize?state=top-secret", html);
            // a host that is not loopback gets no exception in Development either
            var (bad, _) = await SendAsync(dev, who, "http://bank.example:5199/authorize");
            Assert.Equal(HttpStatusCode.InternalServerError, bad.StatusCode);
            var (plain, _) = await SendAsync(dev, who, "http://bank.example/authorize");
            Assert.Equal(HttpStatusCode.InternalServerError, plain.StatusCode);
        }
        await using var prodDb = await TestDb.CreateAsync(migrate: false);
        await using var prod = await StartAsync(prodDb, development: false);
        var person = await prod.AddPersonAsync("Test Person", "member", "en");
        var (refused, _) = await SendAsync(prod, person, "http://localhost:5199/authorize?state=top-secret");
        Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
    }
}
