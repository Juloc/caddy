using System.Net;
using Base.Data;
using Caddy.Gate;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The two pages of the gate on 1.0 (<c>/gate/&lt;packed&gt;</c> and <c>/gate-denied/&lt;code&gt;</c>) through the real app: where the proxy's redirect leads, the ticket a signed-in administrator gets, every refusal, and that no address or ticket
/// is ever echoed unencoded and no page is cached. The 0.x tests of the rules and of the flow (<c>GateTests</c>) stay as they were; these add what the 0.x JavaScript pages never had a test for.
/// </summary>
public class GatePageTests
{
    private const string AppUrl = "https://a.example.com", Host = "p.example.com";

    /// <summary>A protected route p.example.com that the proxy runs (a live revision), and the address people sign in at.</summary>
    private static async Task<AppKit> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('gate.appUrl', to_jsonb($1::text))", default, AppUrl);
        var domain = await kit.DomainAsync("example.com");
        await kit.RouteAsync(domain, "p", protect: true);
        await kit.RouteAsync(domain, "open", host: "up");
        var revisions = kit.App.Services.GetRequiredService<RevisionStore>();
        var rev = await revisions.InsertAsync(new NewRevision(null, "test", "", "apply", null, await kit.App.Services.GetRequiredService<ProxyStore>().SnapshotAsync(), null, "d" + Guid.NewGuid().ToString("N"), "applying", null, null), default);
        await revisions.SealAppliedAsync(rev.Id, rev.Digest, default);
        return kit;
    }

    private static string Packed(string host, string ret, string nonce) => GateRules.Pack(host, ret, nonce);
    private static string Nonce() => new('n', 40);

    private static string Ticket(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, "href=\"(https://[^\"]*__gate/accept[^\"]*)\"");
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : "";
    }

    [Fact]
    public async Task A_signed_in_administrator_gets_a_ticket_for_the_protected_host_and_the_page_leads_on_to_it_without_script()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/gate/" + Packed(Host, "/deep?x=1", Nonce()), admin);
        PageKit.Dump("gate", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains("Signed in", html);
        var url = Ticket(html);
        Assert.StartsWith("https://p.example.com/__gate/accept?t=", url);
        Assert.EndsWith("&return=%2Fdeep%3Fx%3D1", url);
        Assert.Contains("id=\"gate-go\"", html);                               // the button is the way on; the script of the page only follows it
        Assert.Contains("Continue to p.example.com", html);
        // the ticket is a real one: the protected host accepts it once with the nonce this browser holds
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        var gate = kit.App.Services.GetRequiredService<GateService>();
        Assert.True((await gate.AcceptAsync(token, Host, Nonce(), default)).Ok);
        Assert.False((await gate.AcceptAsync(token, Host, Nonce(), default)).Ok);
    }

    [Fact]
    public async Task After_a_sign_out_at_the_protected_host_the_gate_asks_and_hands_out_nothing_until_the_person_says_so()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var secret = await kit.App.Services.GetRequiredService<GateService>().SecretAsync(default);
        async Task<HttpResponseMessage> FromProxy(string path, string? cookie)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Gate-Secret", secret); request.Headers.Add("X-Gate-Host", Host); request.Headers.Add("Sec-Fetch-Site", "same-origin");
            if (cookie is not null) request.Headers.Add("Cookie", cookie);
            return await kit.Client.SendAsync(request);
        }
        var check = "/api/gate/check?route=" + await kit.Data.ScalarAsync<Guid>("select id from routes where label = 'p'", default);
        Assert.DoesNotContain("ask=1", (await FromProxy(check, null)).Headers.Location!.ToString());

        var mark = (await FromProxy("/api/gate/out", null)).Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(GateRules.OutCookie + "=1", StringComparison.Ordinal));
        var asked = (await FromProxy(check, mark.Split(';')[0])).Headers.Location!.ToString();
        Assert.EndsWith("?ask=1", asked);

        var (response, html) = await kit.VisitAsync(new Uri(asked).PathAndQuery, admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("", Ticket(html));
        Assert.DoesNotContain("id=\"gate-go\"", html);                     // nothing for the script to follow
        Assert.Equal(0, await kit.CountAsync("gate_handoffs"));
        // the way on is the same address without the mark: there the ticket is made
        var on = new Uri(asked).AbsolutePath;
        Assert.Contains("href=\"" + on + "\"", html);
        Assert.StartsWith("https://p.example.com/__gate/accept?t=", Ticket((await kit.VisitAsync(on, admin)).Html));
    }

    [Fact]
    public async Task A_visitor_without_a_session_is_led_to_the_sign_in_and_back_to_the_same_address_and_no_ticket_is_made()
    {
        await using var kit = await StartAsync();
        var path = "/gate/" + Packed(Host, "/", Nonce());
        var (response, _) = await kit.VisitAsync(path, null);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/sign-in?next=" + Uri.EscapeDataString(path), PageKit.Location(response));
        Assert.Equal(0, await kit.CountAsync("gate_handoffs"));
    }

    [Fact]
    public async Task A_person_who_is_not_an_administrator_is_refused_with_the_card_and_gets_no_ticket()
    {
        await using var kit = await StartAsync();
        var other = await kit.OtherAsync();
        var (response, html) = await kit.VisitAsync("/gate/" + Packed(Host, "/", Nonce()), other);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("This account may not open p.example.com", html);
        Assert.Contains("Not allowed here", html);
        Assert.DoesNotContain("__gate/accept", html);
        Assert.Equal(0, await kit.CountAsync("gate_handoffs"));
    }

    [Theory]
    [InlineData("evil.example.net")] [InlineData("open.example.com")] [InlineData("a.b.example.com")] [InlineData("p.example.com:8443")] [InlineData("p.example.com/x")] [InlineData("p.example.com@evil.example")]
    public async Task A_host_that_is_not_a_protected_host_of_this_installation_gets_no_ticket_and_is_not_written_into_the_page(string host)
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/gate/" + Packed(host, "/", Nonce()), admin);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest, response.StatusCode.ToString());
        Assert.DoesNotContain("__gate/accept", html);
        Assert.DoesNotContain("evil.example", html);
        Assert.Equal(0, await kit.CountAsync("gate_handoffs"));
    }

    [Theory]
    [InlineData("https://evil.example/")] [InlineData("//evil.example/x")] [InlineData("/\\evil.example")] [InlineData("javascript:alert(1)")] [InlineData("http://evil.example")]
    public async Task A_return_address_that_is_not_a_plain_path_of_the_protected_host_becomes_the_root_it_is_never_followed(string ret)
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/gate/" + Packed(Host, ret, Nonce()), admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var url = Ticket(html);
        Assert.StartsWith("https://p.example.com/__gate/accept?t=", url);      // the way on stays on the protected host
        Assert.EndsWith("&return=%2F", url);                                       // and the way after that on its root
        Assert.DoesNotContain("evil.example", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Theory]
    [InlineData("")] [InlineData("not-base64-%%")] [InlineData("e30")] [InlineData("W10")]                  // nothing, no base64, {} and []
    public async Task An_address_that_is_not_a_packed_request_is_a_bad_request_card_and_makes_no_ticket(string segment)
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/gate/" + segment, admin);
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, response.StatusCode.ToString());
        if (response.StatusCode == HttpStatusCode.BadRequest) Assert.Contains("The request is not valid", html);
        Assert.Equal(0, await kit.CountAsync("gate_handoffs"));
    }

    [Fact]
    public async Task A_nonce_that_is_too_short_or_a_page_asked_for_a_second_time_never_lets_anything_through_but_a_fresh_ticket()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (short1, html1) = await kit.VisitAsync("/gate/" + Packed(Host, "/", "short"), admin);
        Assert.Equal(HttpStatusCode.BadRequest, short1.StatusCode);
        Assert.DoesNotContain("__gate/accept", html1);
        var (_, first) = await kit.VisitAsync("/gate/" + Packed(Host, "/", Nonce()), admin);
        var (_, second) = await kit.VisitAsync("/gate/" + Packed(Host, "/", Nonce()), admin);
        Assert.NotEqual(Ticket(first), Ticket(second));                            // every visit is a ticket of its own, each works once
    }

    public static TheoryData<string, int, string> Codes => new()
    {
        { "gate.not_allowed", 403, "This account is not allowed to open that page." },
        { "gate.host_unknown", 403, "That address is not a page of this installation that needs a sign-in." },
        { "gate.ticket_invalid", 403, "The sign-in link has run out or was used already." },
        { "gate.ticket_foreign", 403, "The sign-in link was not made for this browser." },
        { "gate.bad_request", 400, "The request is not valid." },
        { "gate.too_many", 429, "Too many sign-in attempts" },
        { "gate.something_else", 403, "The sign-in did not work" },
        { "anything", 403, "The sign-in did not work" },
    };

    [Theory]
    [MemberData(nameof(Codes))]
    public async Task Every_code_of_the_gate_has_its_own_words_and_status_for_a_visitor_with_or_without_a_session(string code, int status, string words)
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        foreach (var who in new[] { null, admin })
        {
            var (response, html) = await kit.VisitAsync("/gate-denied/" + code, who);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Contains(words, System.Net.WebUtility.HtmlDecode(html));
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            Assert.DoesNotContain("<script", System.Text.RegularExpressions.Regex.Replace(html, "<script(?: type=\"module\")? src=\"/a/[^\"]*\"[^>]*></script>", ""));   // no script written into the page: the base's own files are linked from /a/ and empty
            Assert.DoesNotContain(code.Contains('.') ? "denied/" + code : "/" + code + "<", html);
        }
    }

    [Fact]
    public async Task A_run_out_link_is_a_quiet_card_and_a_refusal_for_a_person_who_is_signed_in_offers_another_account()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (_, expired) = await kit.VisitAsync("/gate-denied/gate.ticket_invalid", admin);
        Assert.Contains("Link expired", expired);
        Assert.DoesNotContain("/sign-out", expired);
        var (_, refused) = await kit.VisitAsync("/gate-denied/gate.not_allowed", admin);
        Assert.Contains("Not allowed here", refused);
        Assert.Contains("action=\"/sign-out\"", refused);                          // the way to another account is a post (a link must never sign anybody out)
        var (_, anon) = await kit.VisitAsync("/gate-denied/gate.not_allowed", null);
        Assert.DoesNotContain("/sign-out", anon);                                  // nobody to sign out
        Assert.Contains("href=\"/\"", anon);                                       // every card leads home and nowhere else
    }

    [Theory]
    [InlineData("%3Cscript%3Ealert(1)%3C%2Fscript%3E")] [InlineData("%22%3E%3Cimg%20src%3Dx%20onerror%3Dalert(1)%3E")] [InlineData("https%3A%2F%2Fevil.example%2F")] [InlineData("gate.not_allowed%0d%0aSet-Cookie%3Ax%3Dy")]
    public async Task A_code_that_is_none_is_never_written_into_the_page_or_the_headers(string code)
    {
        await using var kit = await StartAsync();
        var (response, html) = await kit.VisitAsync("/gate-denied/" + code, null);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.BadRequest);
        var decoded = Uri.UnescapeDataString(code);
        Assert.DoesNotContain(decoded, html);
        Assert.DoesNotContain("evil.example", html);
        Assert.False(response.Headers.Contains("Set-Cookie") && response.Headers.GetValues("Set-Cookie").Any(c => c.Contains("x=y")));
        if (response.StatusCode == HttpStatusCode.Forbidden) Assert.Contains("The sign-in did not work", html);
    }

    [Fact]
    public async Task The_redirects_of_the_gates_door_meet_these_pages_a_refused_ticket_ends_on_the_denied_page_of_its_code()
    {
        await using var kit = await StartAsync();
        var secret = await kit.App.Services.GetRequiredService<GateService>().SecretAsync(default);
        HttpRequestMessage Door(string path) { var r = new HttpRequestMessage(HttpMethod.Get, path); r.Headers.Add("X-Gate-Secret", secret); r.Headers.Add("X-Gate-Host", Host); r.Headers.Add("X-Forwarded-Uri", "/x"); r.Headers.Add("X-Gate-Client", "192.0.2.50"); return r; }
        // a ticket that does not exist is refused and the browser is sent to the denied page of the app
        var accept = await kit.Client.SendAsync(Door("/api/gate/accept?t=wrong"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, accept.StatusCode);
        Assert.Equal(AppUrl + "/gate-denied/gate.ticket_invalid", PageKit.Location(accept));
        var (page, html) = await kit.VisitAsync(new Uri(PageKit.Location(accept)).AbsolutePath, null);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Contains("The sign-in link has run out or was used already.", html);
        // the redirect to sign in goes to the packed address of the page, and the page reads it
        var route = await kit.Data.ScalarAsync<Guid>("select id from routes where protected", default);
        var check = await kit.Client.SendAsync(Door("/api/gate/check?route=" + route), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, check.StatusCode);
        Assert.StartsWith(AppUrl + "/gate/", PageKit.Location(check));
        var packedPath = new Uri(PageKit.Location(check)).AbsolutePath;
        var packed = GateRules.Unpack(packedPath["/gate/".Length..]);
        Assert.Equal((Host, "/x"), (packed!.Host, packed.ReturnPath));
        var admin = await kit.AdminAsync();
        // the sign-in card of this visit says where it goes on: the host is the one the server checked, found by the nonce; an address someone made up (a nonce the server never made) shows no line
        var (signIn, signInHtml) = await kit.VisitAsync("/sign-in?next=" + Uri.EscapeDataString(packedPath), null);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains("Afterwards you go on to p.example.com.", signInHtml);
        var (_, forgedHtml) = await kit.VisitAsync("/sign-in?next=" + Uri.EscapeDataString("/gate/" + Packed("evil.example.net", "/", Nonce())), null);
        Assert.DoesNotContain("Afterwards you go on", forgedHtml);
        Assert.DoesNotContain("evil.example.net", forgedHtml);
        var (_, plainHtml) = await kit.VisitAsync("/sign-in", null);
        Assert.DoesNotContain("Afterwards you go on", plainHtml);
        var (signedIn, ticketPage) = await kit.VisitAsync(packedPath, admin);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.StartsWith("https://p.example.com/__gate/accept?t=", Ticket(ticketPage));
    }

    [Fact]
    public async Task The_gates_door_reads_where_a_request_comes_from()
    {
        await using var kit = await StartAsync();
        var gate = kit.App.Services.GetRequiredService<GateService>();
        var secret = await gate.SecretAsync(default);
        var route = await kit.Data.ScalarAsync<Guid>("select id from routes where protected", default);
        var (_, html) = await kit.VisitAsync("/gate/" + Packed(Host, "/", Nonce()), await kit.AdminAsync());
        var accepted = await gate.AcceptAsync(System.Web.HttpUtility.ParseQueryString(new Uri(Ticket(html)).Query)["t"]!, Host, Nonce(), default);
        Assert.True(accepted.Ok);
        async Task<HttpStatusCode> Ask(params (string Name, string Value)[] headers)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, "/api/gate/check?route=" + route);
            r.Headers.Add("X-Gate-Secret", secret); r.Headers.Add("X-Gate-Host", Host); r.Headers.Add("X-Forwarded-Uri", "/"); r.Headers.Add("Cookie", GateRules.SessionCookie + "=" + accepted.Value.SessionToken);
            foreach (var (name, value) in headers) r.Headers.TryAddWithoutValidation(name, value);
            return (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Ask());                                                                                        // a program, a link
        Assert.Equal(HttpStatusCode.OK, await Ask(("Sec-Fetch-Site", "same-site"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Dest", "iframe")));      // a window of the desk
        Assert.Equal(HttpStatusCode.OK, await Ask(("Origin", "https://" + Host), ("Sec-Fetch-Site", "same-origin")));
        Assert.Equal(HttpStatusCode.OK, await Ask(("Origin", "https://" + Host), ("Sec-WebSocket-Key", "x")));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask(("Origin", "https://q.example.com"), ("Sec-Fetch-Site", "same-site")));
        Assert.Equal(HttpStatusCode.OK, await Ask(("Origin", "null")));                                                                      // an old browser, its own page
        Assert.Equal(HttpStatusCode.Forbidden, await Ask(("Origin", "null"), ("Sec-WebSocket-Key", "x")));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask(("Origin", "null"), ("Sec-Fetch-Mode", "websocket")));
    }

    [Fact]
    public void The_packed_request_is_read_back_whole_and_anything_else_is_nothing()
    {
        var packed = GateRules.Unpack(GateRules.Pack("p.example.com:18443", "/a?b=c", "nonce-nonce-nonce-nonce-nonce"));
        Assert.Equal(("p.example.com:18443", "/a?b=c", "nonce-nonce-nonce-nonce-nonce"), (packed!.Host, packed.ReturnPath, packed.Nonce));
        foreach (var bad in new[] { null, "", "%%%", "e30", "W10", new string('a', 5000), System.Buffers.Text.Base64Url.EncodeToString("{\"host\":1,\"n\":\"x\"}"u8), System.Buffers.Text.Base64Url.EncodeToString("{\"host\":\"h\"}"u8), System.Buffers.Text.Base64Url.EncodeToString("not json"u8) })
            Assert.Null(GateRules.Unpack(bad));
        // a return path that is missing is the root; one that is too long is the root too (the rule of the return path itself is SafeReturn)
        Assert.Equal("/", GateRules.Unpack(System.Buffers.Text.Base64Url.EncodeToString("{\"host\":\"h.example.com\",\"n\":\"x\"}"u8))!.ReturnPath);
    }
}
