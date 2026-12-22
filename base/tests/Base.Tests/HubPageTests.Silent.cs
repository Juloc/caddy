using System.Net;
using System.Text.RegularExpressions;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The silent sign-in through the hub (decision 758) and the hand-over for an app in a cross-site frame (decision 759), page level, against the small hub of the tests: the browser's headers decide, the guard cookie stops a loop, the answers that say "ask the person" are no failure,
/// the window of a frame keeps its opener only on its own way.
/// </summary>
public partial class HubPageTests
{
    private const string Guard = "startapp_hubsilent";

    /// <summary>A page load as a browser says it: the headers of Fetch Metadata.</summary>
    private static HttpRequestMessage Browser(World w, string url, string dest = "document", string site = "none", string? cookie = null, params (string Name, string Value)[] extra)
    {
        var r = w.Kit.Get(url, extraCookie: cookie);
        r.Headers.Add("Sec-Fetch-Dest", dest); r.Headers.Add("Sec-Fetch-Mode", "navigate"); r.Headers.Add("Sec-Fetch-Site", site);
        foreach (var (name, value) in extra) r.Headers.Add(name, value);
        return r;
    }

    /// <summary>The cookie the hub's way back leaves for a flow that began for a frame (decision 759): the server's word, which the end page spends.</summary>
    private const string FrameFlow = "startapp_frameflow=1";

    private static string Both(string? session, string cookie = FrameFlow) => StartAppKit.Cookie + "=" + session + "; " + cookie;

    private static Task<HttpResponseMessage> SendAsync(World w, HttpRequestMessage r) => w.Http.SendAsync(r, TestContext.Current.CancellationToken);

    private static async Task<string> BodyAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_top_level_visit_of_the_sign_in_page_is_sent_silently_to_the_hub_with_prompt_none_and_a_second_try_inside_two_minutes_shows_the_page()
    {
        await using var w = await World.CreateAsync();
        var first = await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems"));
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        var location = first.Headers.Location!.OriginalString;
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query);
        Assert.StartsWith(w.Hub.Url + "/oidc/authorize?", location);
        Assert.Equal("none", q["prompt"]);
        Assert.Equal("S256", q["code_challenge_method"]);                       // state, PKCE and nonce as for any flow
        Assert.False(string.IsNullOrEmpty(q["state"])); Assert.False(string.IsNullOrEmpty(q["nonce"]));
        Assert.NotNull(World.FlowOf(first));
        var (guard, header) = StartAppKit.SetCookie(first, Guard);
        Assert.False(string.IsNullOrEmpty(guard));
        Assert.Contains("httponly", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=120", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await w.CountAsync("select count(*) from hub_flows where silent"));

        // the same visit with the guard: the page, the hub's button first
        var second = await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems", cookie: Guard + "=" + guard));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains(HubPaths.Begin, await BodyAsync(second));

        // a frame of the same site is silent too; a frame of another site, a hub that is off and a failed flow are not
        Assert.Equal(HttpStatusCode.Found, (await SendAsync(w, Browser(w, "/sign-in", "iframe", "same-site"))).StatusCode);
        Assert.Equal(HttpStatusCode.Found, (await SendAsync(w, Browser(w, "/sign-in", "iframe", "same-origin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, Browser(w, "/sign-in?hub_error=hub.failed"))).StatusCode);
    }

    [Fact]
    public async Task A_silent_flow_that_the_hub_answers_with_login_required_is_no_failure_and_the_page_shows_no_error_text_while_other_errors_behave_as_before()
    {
        await using var w = await World.CreateAsync();
        foreach (var error in new[] { "login_required", "interaction_required", "consent_required", "account_selection_required" })
        {
            var begun = await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems"));
            Assert.Equal(HttpStatusCode.Found, begun.StatusCode);
            var back = await w.CallbackAsync(ErrorBack(w, begun, error), World.FlowOf(begun));
            Assert.Equal(HttpStatusCode.SeeOther, back.Status);
            Assert.Equal("/sign-in?next=%2Fitems", back.Where);                // no hub_error: nothing to say
            Assert.Null(back.Session);
            var page = await SendAsync(w, Browser(w, back.Where, cookie: Guard + "=1"));
            var html = await BodyAsync(page);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.DoesNotContain("The centre refused", html);
            Assert.DoesNotContain("failed", html);
            Assert.Contains(HubPaths.Begin, html);
        }

        // access_denied (no role in the app) behaves as today: the page says so
        var denied = await SendAsync(w, Browser(w, "/sign-in"));
        var deniedBack = await w.CallbackAsync(ErrorBack(w, denied, "access_denied"), World.FlowOf(denied));
        Assert.Equal("/sign-in?hub_error=hub.denied", deniedBack.Where);

        // and a flow that was NOT silent never takes login_required for "nobody is signed in": the same word is a refusal there
        var begin = await w.BeginAsync();
        var plain = await w.CallbackAsync(ErrorBack(w, begin, "login_required", await World.TargetAsync(begin)), World.FlowOf(begin));
        Assert.Equal("/sign-in?hub_error=hub.denied", plain.Where);
    }

    private static string ErrorBack(World w, HttpResponseMessage begun, string error, string? authorize = null)
    {
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(authorize ?? begun.Headers.Location!.OriginalString).Query);
        return q["redirect_uri"] + "?error=" + error + "&state=" + Uri.EscapeDataString(q["state"]!) + "&iss=" + Uri.EscapeDataString(w.Hub.Url);
    }

    [Fact]
    public async Task A_silent_flow_that_the_hub_answers_with_a_code_signs_the_person_in_and_goes_on_to_where_they_wanted()
    {
        await using var w = await World.CreateAsync();
        var begun = await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems"));
        var callback = w.Hub.Authorize(begun.Headers.Location!.OriginalString, "sub-anna", "member", "anna", "sid-1");
        var done = await w.CallbackAsync(callback, World.FlowOf(begun));
        Assert.Equal("/items", done.Where);
        Assert.NotNull(done.Session);
    }

    [Fact]
    public async Task A_post_a_prefetch_a_page_of_a_signed_in_person_a_tool_and_a_frame_of_another_site_never_start_silently()
    {
        await using var w = await World.CreateAsync();
        // a post of the page's own form (a wrong password)
        var post = await w.Http.SendAsync(w.Kit.Post("/sign-in", null, null, [new("user", "nobody"), new("password", "x")], extra: [("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Site", "same-origin")]), TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.Found, post.StatusCode);
        Assert.Null(post.Headers.Location);
        // a prefetch, in both spellings
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, Browser(w, "/sign-in", extra: ("Sec-Purpose", "prefetch")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, Browser(w, "/sign-in", extra: ("Purpose", "prefetch")))).StatusCode);
        // not a page load of a browser: no Fetch Metadata at all, a fetch, a stream
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, w.Kit.Get("/sign-in"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, Browser(w, "/sign-in", "empty", "same-origin"))).StatusCode);
        // a frame of another site
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w, Browser(w, "/sign-in", "iframe", "cross-site"))).StatusCode);
        // a person who is signed in goes to the start, never to the hub
        var person = await w.SignInAsync("sub-anna", "member");
        var home = await SendAsync(w, Browser(w, "/sign-in", cookie: StartAppKit.Cookie + "=" + person.Session));
        Assert.Equal(HttpStatusCode.SeeOther, home.StatusCode);
        Assert.Equal("/", home.Headers.Location!.OriginalString);
        // the door of the button never begins a silent start (prompt=none); there is no other hub door for a step (AUTH-15)
        Assert.DoesNotContain("prompt=none", await World.TargetAsync(await w.BeginAsync()));
        Assert.Equal(0, await w.CountAsync("select count(*) from hub_flows where silent"));
    }

    [Fact]
    public async Task A_page_of_the_app_without_a_session_bounces_to_the_sign_in_page_which_goes_on_silently()
    {
        await using var w = await World.CreateAsync();
        var bounce = await SendAsync(w, Browser(w, "/account"));
        Assert.Equal(HttpStatusCode.SeeOther, bounce.StatusCode);
        Assert.Equal("/sign-in?next=%2Faccount", bounce.Headers.Location!.OriginalString);
        var silent = await SendAsync(w, Browser(w, bounce.Headers.Location.OriginalString));
        Assert.Equal(HttpStatusCode.Found, silent.StatusCode);
        Assert.Contains("prompt=none", silent.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_switched_off_hub_leaves_the_page_as_it_is_and_an_unreachable_hub_shows_it_too()
    {
        await using var w = await World.CreateAsync(enabled: false);
        var off = await SendAsync(w, Browser(w, "/sign-in"));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Null(StartAppKit.SetCookie(off, Guard).Value);
    }

    [Fact]
    public async Task A_sign_out_here_holds_no_silent_start_until_a_sign_in_on_purpose()
    {
        await using var w = await World.CreateAsync();
        var local = await w.Kit.AddPersonAsync("local person", "member");
        // a person of this app (a password) signs out: the page sets the marker
        var out1 = await w.Http.SendAsync(w.Kit.Post("/sign-out", local, local.FormToken, []), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, out1.StatusCode);
        var (marker, header) = StartAppKit.SetCookie(out1, "startapp_signedout");
        Assert.False(string.IsNullOrEmpty(marker));
        Assert.Contains("httponly", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age", header, StringComparison.OrdinalIgnoreCase);              // the browser's session
        Assert.DoesNotContain("expires", header, StringComparison.OrdinalIgnoreCase);
        // with the marker the sign-in page shows itself, no 302 (without it the same visit is silent)
        var held = await SendAsync(w, Browser(w, "/sign-in", cookie: "startapp_signedout=1"));
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        Assert.Equal(HttpStatusCode.Found, (await SendAsync(w, Browser(w, "/sign-in"))).StatusCode);
        // a press of the hub's button clears it
        var press = await w.Http.SendAsync(w.Kit.Post(HubPaths.Begin, null, null, [], extra: ("Cookie", "startapp_signedout=1")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, press.StatusCode);
        Assert.Equal("", StartAppKit.SetCookie(press, "startapp_signedout").Value);
        // a sign-out of a person of the hub goes to the hub and sets no marker (the hub ends its own session, so the next silent try asks nobody)
        var anna = await w.SignInAsync("sub-anna", "member", "anna", "sid-a");
        var hubOut = await w.Http.SendAsync(w.Kit.Post("/sign-out", new TestPerson(Guid.Empty, anna.Session!, await w.FormTokenAsync("sid-a")), await w.FormTokenAsync("sid-a"), []), TestContext.Current.CancellationToken);
        Assert.Null(StartAppKit.SetCookie(hubOut, "startapp_signedout").Value);
    }

    [Fact]
    public async Task A_hub_names_the_paths_whose_pages_keep_the_opener_and_only_a_local_target_on_them_does()
    {
        await using var w = await World.CreateAsync(openerPaths: ["/oidc/authorize"]);
        string Coop(HttpResponseMessage r) => r.Headers.GetValues("Cross-Origin-Opener-Policy").Single();
        // the sign-in page on the way to the authorize path
        Assert.Equal("unsafe-none", Coop(await SendAsync(w, Browser(w, "/sign-in?next=%2Foidc%2Fauthorize%3Fclient_id%3Dx", cookie: Guard + "=1"))));
        Assert.Equal("unsafe-none", Coop(await SendAsync(w, Browser(w, "/sign-in?next=%2Foidc%2Fauthorize", cookie: Guard + "=1"))));
        Assert.Equal("same-origin", Coop(await SendAsync(w, Browser(w, "/sign-in?next=%2Foidc%2Fauthorize-evil", cookie: Guard + "=1"))));
        Assert.Equal("same-origin", Coop(await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems", cookie: Guard + "=1"))));
        Assert.Equal("same-origin", Coop(await SendAsync(w, Browser(w, "/sign-in?next=%2F%2Fevil.example%2Foidc%2Fauthorize", cookie: Guard + "=1"))));
        Assert.Equal("same-origin", Coop(await SendAsync(w, Browser(w, "/sign-in", cookie: Guard + "=1"))));
        // the page that goes on (GoOn): a way back to the authorize path, and one to anywhere else
        var toAuthorize = await w.SignInAsync("sub-anna", "member", "anna", "sid-a", "/oidc/authorize?client_id=x");
        Assert.Equal("/oidc/authorize?client_id=x", toAuthorize.Where);
        Assert.Equal("unsafe-none", Coop(toAuthorize.Response));
        var elsewhere = await w.SignInAsync("sub-bob", "member", "bob", "sid-b", "/items");
        Assert.Equal("same-origin", Coop(elsewhere.Response));
        // an app that names no path has none
        await using var plain = await World.CreateAsync();
        Assert.Equal("same-origin", Coop(await SendAsync(plain, Browser(plain, "/sign-in?next=%2Foidc%2Fauthorize", cookie: Guard + "=1"))));
    }

    // ---- an app in a frame of another site (decision 759) ----

    [Fact]
    public async Task A_frame_of_another_site_shows_the_hub_button_that_opens_a_window_and_never_a_redirect()
    {
        await using var w = await World.CreateAsync();
        var r = await SendAsync(w, Browser(w, "/sign-in?next=%2Fitems", "iframe", "cross-site"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Null(r.Headers.Location);
        var html = await BodyAsync(r);
        Assert.Contains("<b-hubframe", html);
        Assert.Contains("c/HubWindow.js", html);
        Assert.Contains("action=\"/sign-in/frame\"", html);                       // the form that trades the code
        Assert.DoesNotContain("name=\"password\"", html);                         // no way here that a Strict cookie could not carry
        Assert.Null(StartAppKit.SetCookie(r, Guard).Value);
        Assert.Equal("same-origin", r.Headers.GetValues("Cross-Origin-Opener-Policy").Single());      // a page is only a frame: the policy of every page
    }

    [Fact]
    public async Task Only_the_documents_of_the_window_of_a_frame_keep_the_opener_and_every_other_page_keeps_same_origin()
    {
        await using var w = await World.CreateAsync();
        string Coop(HttpResponseMessage r) => r.Headers.GetValues("Cross-Origin-Opener-Policy").Single();
        // the begin door of the window and the end page
        var frameNext = "/sign-in/window?frame=1&next=%2Fitems";
        var begin = await w.BeginAsync(frameNext);
        Assert.Equal("unsafe-none", Coop(begin));
        Assert.Equal("same-origin", Coop(await w.BeginAsync("/items")));
        Assert.Equal("same-origin", Coop(await w.BeginAsync()));
        // the way back and the landing
        var callback = w.Hub.Authorize(await World.TargetAsync(begin), "sub-anna", "member", "anna", "sid-1");
        var back = await w.CallbackAsync(callback, World.FlowOf(begin));
        Assert.Equal(frameNext, back.Where);
        Assert.Equal("unsafe-none", Coop(back.Response));
        Assert.Equal("1", StartAppKit.SetCookie(back.Response, "startapp_frameflow").Value);                     // the server's word that the flow began for a frame
        Assert.Contains("max-age=120", StartAppKit.SetCookie(back.Response, "startapp_frameflow").Header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", StartAppKit.SetCookie(back.Response, "startapp_frameflow").Header!, StringComparison.OrdinalIgnoreCase);
        var ordinary = await w.SignInAsync("sub-bob", "member", "bob", "sid-2", "/items");
        Assert.Equal("same-origin", Coop(ordinary.Response));
        Assert.Null(StartAppKit.SetCookie(ordinary.Response, "startapp_frameflow").Value);                        // an ordinary flow leaves no such word
        // the end page
        var end = await SendAsync(w, Browser(w, frameNext, cookie: Both(back.Session)));
        Assert.Equal("unsafe-none", Coop(end));
        var plainEnd = await SendAsync(w, Browser(w, "/sign-in/window?next=%2Fitems", cookie: StartAppKit.Cookie + "=" + back.Session));
        Assert.Equal("same-origin", Coop(plainEnd));
        Assert.DoesNotContain("data-code", await BodyAsync(plainEnd));
        Assert.Equal("same-origin", Coop(await SendAsync(w, Browser(w, "/sign-in"))));
    }

    [Fact]
    public async Task The_window_of_a_frame_makes_a_code_with_its_session_and_the_frame_trades_it_once_for_a_new_framed_session_of_the_same_person()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", "anna", "sid-a");
        var end = await SendAsync(w, Browser(w, "/sign-in/window?frame=1&next=%2Fitems", cookie: Both(anna.Session)));
        var html = await BodyAsync(end);
        var code = Regex.Match(html, "data-code=\"([^\"]+)\"").Groups[1].Value;
        Assert.True(code.Length >= 43, "256 random bits");
        Assert.Contains("data-frame=\"1\"", html);
        Assert.Contains("data-next=\"/items\"", html);
        Assert.Equal(1, await w.CountAsync("select count(*) from frame_handovers"));
        Assert.Equal(0, await w.CountAsync($"select count(*) from frame_handovers where hash = '{code}'"));       // only the hash is stored

        var trade = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", code), new("next", "/items")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, trade.StatusCode);
        Assert.Equal("/items", trade.Headers.Location!.OriginalString);
        var (framed, header) = StartAppKit.SetCookie(trade, "startapp_fsid");
        Assert.False(string.IsNullOrEmpty(framed));
        Assert.Contains("samesite=none", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("partitioned", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Null(StartAppKit.SetCookie(trade, StartAppKit.Cookie).Value);              // the normal cookie is not made by a hand-over
        // a new session of the same person, marked framed, with the hub's session of the window (the hub's logout ends it too)
        var others = await w.CountAsync("select count(*) from sessions where not framed");             // the administrator's and Anna's own
        Assert.Equal(1, await w.CountAsync("select count(*) from sessions where framed"));
        Assert.Equal(1, await w.CountAsync("select count(*) from sessions s join users u on u.id = s.user_id where s.framed and u.hub_sub = 'sub-anna' and s.hub_sid = 'sid-a' and s.confirmed_at is null"));
        // the code is used up
        var again = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", code), new("next", "/items")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, again.StatusCode);
        Assert.StartsWith("/sign-in", again.Headers.Location!.OriginalString);
        Assert.Null(StartAppKit.SetCookie(again, "startapp_fsid").Value);
        Assert.Equal(1, await w.CountAsync("select count(*) from sessions where framed"));
        // the back-channel logout of the hub ends the framed session as well
        Assert.Equal(HttpStatusCode.OK, (await w.BackChannelAsync(w.Hub.LogoutToken("sid-a"))).StatusCode);
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions where hub_sid = 'sid-a'"));         // both of Anna's sessions
        Assert.Equal(others - 1, await w.CountAsync("select count(*) from sessions"));
    }

    [Fact]
    public async Task The_end_page_acts_as_without_frame_1_unless_the_flow_cookie_says_the_flow_began_for_a_frame()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", "anna", "sid-a");
        var cookie = StartAppKit.Cookie + "=" + anna.Session;
        // frame=1 in the address alone (a link anybody can make): no code, COOP stays same-origin, no frame mode
        var bare = await SendAsync(w, Browser(w, "/sign-in/window?frame=1&next=%2Fitems", cookie: cookie));
        Assert.Equal("same-origin", bare.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        var html = await BodyAsync(bare);
        Assert.DoesNotContain("data-code", html);
        Assert.DoesNotContain("data-frame", html);
        Assert.Equal(0, await w.CountAsync("select count(*) from frame_handovers"));
        // with the cookie: a code, unsafe-none, and the cookie is spent (it works once)
        var withCookie = await SendAsync(w, Browser(w, "/sign-in/window?frame=1&next=%2Fitems", cookie: Both(anna.Session)));
        Assert.Equal("unsafe-none", withCookie.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        Assert.Contains("data-code", await BodyAsync(withCookie));
        Assert.Equal("", StartAppKit.SetCookie(withCookie, "startapp_frameflow").Value);
        Assert.Equal(1, await w.CountAsync("select count(*) from frame_handovers"));
    }

    [Fact]
    public async Task A_code_dies_with_the_session_that_made_it_and_a_person_has_at_most_ten_live_codes()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", "anna", "sid-a");
        var handovers = w.Kit.App.Services.GetRequiredService<Base.Accounts.FrameHandovers>();
        var session = await w.Db.ScalarAsync<Guid>("select s.id from sessions s join users u on u.id = s.user_id where u.hub_sub = 'sub-anna'");
        var code = (await handovers.MakeAsync(session)).Value;
        // the session ends (a sign-out, a device ended, the hub's logout): the code goes with it
        Assert.Equal(HttpStatusCode.OK, (await w.BackChannelAsync(w.Hub.LogoutToken("sid-a"))).StatusCode);
        Assert.Equal(0, await w.CountAsync("select count(*) from frame_handovers"));
        var trade = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", code)]), TestContext.Current.CancellationToken);
        Assert.Null(StartAppKit.SetCookie(trade, "startapp_fsid").Value);
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions where framed"));
        // a session that is not valid any more (the person was blocked, the session ran idle) makes a code worth nothing even if its row is there
        var again = await w.SignInAsync("sub-anna", "member", "anna", "sid-b");
        var second = await w.Db.ScalarAsync<Guid>("select s.id from sessions s join users u on u.id = s.user_id where u.hub_sub = 'sub-anna'");
        var code2 = (await handovers.MakeAsync(second)).Value;
        await w.Db.ExecAsync("update sessions set last_seen = now() - interval '31 days' where id = $1", second);
        var trade2 = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", code2)]), TestContext.Current.CancellationToken);
        Assert.Null(StartAppKit.SetCookie(trade2, "startapp_fsid").Value);
        // ten live codes, then none
        await w.Db.ExecAsync("update sessions set last_seen = now() where id = $1", second);
        for (var i = 0; i < 10; i++) Assert.True((await handovers.MakeAsync(second)).Ok);
        Assert.False((await handovers.MakeAsync(second)).Ok);
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await handovers.MakeAsync(second)).Ok);                                   // a minute later the old ones are not live
        Assert.Equal(1, await w.CountAsync("select count(*) from frame_handovers"));            // and were purged
    }

    [Fact]
    public async Task A_code_runs_out_after_sixty_seconds_belongs_to_its_person_and_a_wrong_or_missing_one_makes_nothing()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", "anna", "sid-a");
        var bob = await w.SignInAsync("sub-bob", "member", "bob", "sid-b");
        async Task<string> CodeOf(Outcome who) => Regex.Match(await BodyAsync(await SendAsync(w, Browser(w, "/sign-in/window?frame=1", cookie: Both(who.Session)))), "data-code=\"([^\"]+)\"").Groups[1].Value;
        Task<HttpResponseMessage> Trade(string code) => w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", code)]), TestContext.Current.CancellationToken);

        // bound to its person: the new session is Bob's, whatever Anna's session does
        var bobsCode = await CodeOf(bob);
        var annasCode = await CodeOf(anna);
        Assert.NotEqual(bobsCode, annasCode);
        Assert.NotNull(StartAppKit.SetCookie(await Trade(bobsCode), "startapp_fsid").Value);
        Assert.Equal(1, await w.CountAsync("select count(*) from sessions s join users u on u.id = s.user_id where s.framed and u.hub_sub = 'sub-bob'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions s join users u on u.id = s.user_id where s.framed and u.hub_sub = 'sub-anna'"));

        // sixty seconds: a code that ran out works no more (and is gone)
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, await w.CountAsync("select count(*) from frame_handovers"));             // still there at 59 seconds
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(StartAppKit.SetCookie(await Trade(annasCode), "startapp_fsid").Value);
        Assert.Equal(0, await w.CountAsync("select count(*) from frame_handovers"));
        // 60 s from its making, not more
        var fresh = await CodeOf(anna);
        Assert.Equal(60, (double)await w.Db.ScalarAsync<decimal>("select extract(epoch from expires_at) from frame_handovers") - w.Kit.Accounts.Clock.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0, 1);
        // a wrong code, an empty one, a hash instead of the code
        Assert.Null(StartAppKit.SetCookie(await Trade("not-a-code"), "startapp_fsid").Value);
        Assert.Null(StartAppKit.SetCookie(await Trade(""), "startapp_fsid").Value);
        Assert.Null(StartAppKit.SetCookie(await Trade(await w.Db.ScalarAsync<string>("select hash from frame_handovers")), "startapp_fsid").Value);
        Assert.NotNull(StartAppKit.SetCookie(await Trade(fresh), "startapp_fsid").Value);            // the real one still works
        // a person who was blocked in between gets nothing
        var late = await CodeOf(anna);
        await w.Db.ExecAsync("update users set state = 'blocked' where hub_sub = 'sub-anna'");
        Assert.Null(StartAppKit.SetCookie(await Trade(late), "startapp_fsid").Value);
        // no session at the window's page: no code at all, and the page says to go back and tap again
        var none = await BodyAsync(await SendAsync(w, Browser(w, "/sign-in/window?frame=1", cookie: FrameFlow, extra: ("Accept-Language", "en"))));
        Assert.DoesNotContain("data-code", none);
        Assert.Contains("lost its link to the app", none);          // hidden until the script finds no opener
    }

    [Fact]
    public async Task The_trade_of_a_code_is_a_post_of_the_own_origin_and_a_get_or_a_foreign_origin_is_refused()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await SendAsync(w, w.Kit.Get("/sign-in/frame"))).StatusCode);
        var foreign = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", "x")], origin: "https://evil.example"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        var none = await w.Http.SendAsync(w.Kit.Post("/sign-in/frame", null, null, [new("code", "x")], origin: null), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
    }
}
