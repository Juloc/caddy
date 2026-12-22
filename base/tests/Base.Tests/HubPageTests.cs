using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// "Sign in through the hub" in the 1.0 host (step 6b, AUTH-13, AUTH-14, AUTH-15), page level, against the small hub of the tests (<see cref="TestHub"/>): the same flow and the same ways to fail as <see cref="HubSignInTests"/> proves for
/// 0.x, now through the sign-in page, the callback door and the sign-out. The flow's own code is unchanged and its proof is that suite; this one proves that the 1.0 pages and doors use it right. Throwaway values only, no real hub.
/// </summary>
public partial class HubPageTests
{
    private const string FlowCookie = "startapp_hubflow";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestHub Hub;
        public required RealPerson Admin;

        public HttpClient Http => Kit.Client;

        public static async Task<World> CreateAsync(bool configure = true, bool enabled = true, bool embeddable = true, bool connect = false, bool withAdmin = true, bool dock = false, string[]? openerPaths = null)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => { o = o with { Embeddable = embeddable, Dock = dock }; if (openerPaths is not null) o = o with { OpenerPaths = openerPaths }; return connect ? o with { Connect = new Base.Accounts.ConnectOptions { Scopes = [new("demo.read", "connect.scope.demo")] } } : o; });
            var hub = await TestHub.StartAsync();
            var w = new World { Db = db, Kit = kit, Hub = hub, Admin = withAdmin ? await kit.AddRealPersonAsync("root", "admin") : null! };
            if (configure) await w.ConfigureAsync(enabled);
            return w;
        }

        /// <summary>What the connections page does when it saves (step 6b, next commit), as the store: the address, the client id, the secret, the switch and the name the hub gives itself.</summary>
        public async Task ConfigureAsync(bool enabled = true, string? secret = TestHub.Secret)
        {
            var ct = TestContext.Current.CancellationToken;
            var store = Kit.App.Services.GetRequiredService<HubSettingsStore>();
            await store.SaveAsync(Hub.Url, TestHub.ClientId, secret, enabled, ct);
            Kit.App.Services.GetRequiredService<HubDirectory>().Forget();
            await store.SetNameAsync(await Kit.App.Services.GetRequiredService<HubDirectory>().ReadNameAsync(Hub.Url, ct), ct);
        }

        public Task<long> CountAsync(string sql) => Db.ScalarAsync<long>(sql);

        /// <summary>The button's form as a browser posts it: the own origin, no session (the sign-in page has none).</summary>
        public Task<HttpResponseMessage> BeginAsync(string? next = null) =>
            Http.SendAsync(Kit.Post(HubPaths.Begin, null, null, next is null ? [] : [new("next", next)]), TestContext.Current.CancellationToken);

        /// <summary>Where an answer sends the browser on: the address of a redirect, or the one a page that moves on goes to.</summary>
        public static async Task<string> TargetAsync(HttpResponseMessage r) =>
            r.StatusCode == HttpStatusCode.SeeOther ? r.Headers.Location!.OriginalString
            : WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), "http-equiv=\"refresh\" content=\"0;url=([^\"]*)").Groups[1].Value);

        public static string FlowOf(HttpResponseMessage r) => StartAppKit.SetCookie(r, FlowCookie).Value ?? throw new InvalidOperationException("no flow cookie");

        /// <summary>The browser's part: begin at the page, go to the hub, come back with the code. Where the app sends the browser afterwards and the new session cookie, if any.</summary>
        public async Task<Outcome> SignInAsync(string sub = "sub-anna", string? role = "member", string? name = "anna", string sid = "sid-1", string? next = null,
            Action<Dictionary<string, object>>? tamper = null, ECDsa? signWith = null, string? alg = null, Func<string, string>? changeCallback = null, bool sendFlowCookie = true)
        {
            var begin = await BeginAsync(next);
            Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
            var callback = Hub.Authorize((await World.TargetAsync(begin)), sub, role, name, sid, tamper, signWith, alg);
            if (changeCallback is not null) callback = changeCallback(callback);
            return await CallbackAsync(callback, sendFlowCookie ? FlowOf(begin) : null);
        }

        public async Task<Outcome> CallbackAsync(string callbackUrl, string? flowCookie)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, new Uri(callbackUrl).PathAndQuery);
            if (flowCookie is not null) req.Headers.Add("Cookie", FlowCookie + "=" + flowCookie);
            return await Outcome.OfAsync(await Http.SendAsync(req, TestContext.Current.CancellationToken));
        }

        /// <summary>As the hub's server sends it: a form with the logout token, no cookie, no header of the app's own pages.</summary>
        public Task<HttpResponseMessage> BackChannelAsync(string? logoutToken) =>
            Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, HubPaths.BackChannelLogout)
            { Content = new FormUrlEncodedContent(logoutToken is null ? [] : [new KeyValuePair<string, string>("logout_token", logoutToken)]) }, TestContext.Current.CancellationToken);

        public TestPerson Cookie(string session) => new(Guid.Empty, session, "");

        /// <summary>Whether the cookie is a session: the account page answers 200, anything else goes to the sign-in.</summary>
        public async Task<bool> AliveAsync(string session) => (await Kit.VisitAsync("/account", Cookie(session))).Response.StatusCode == HttpStatusCode.OK;

        public Task<string> FormTokenAsync(string sid) => Db.ScalarAsync<string>("select form_token from sessions where hub_sid = $1", sid);

        public async ValueTask DisposeAsync() { await Hub.DisposeAsync(); await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    /// <summary>What the callback answered: where the browser goes on (the address of a redirect, or the one the landing page moves on to) and the session cookie it set.</summary>
    private sealed partial record Outcome(HttpStatusCode Status, string Where, string? Session, string Body, HttpResponseMessage Response)
    {
        [GeneratedRegex("""http-equiv="refresh" content="0;url=([^"]*)""")]
        private static partial Regex Refresh();

        public static async Task<Outcome> OfAsync(HttpResponseMessage r)
        {
            var body = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var where = r.StatusCode == HttpStatusCode.SeeOther ? (await World.TargetAsync(r)) : WebUtility.HtmlDecode(Refresh().Match(body).Groups[1].Value);
            var session = StartAppKit.SetCookie(r, StartAppKit.Cookie).Value;
            return new Outcome(r.StatusCode, where, string.IsNullOrEmpty(session) ? null : session, body, r);
        }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---- the flow ----

    [Fact]
    public async Task The_hub_s_name_is_read_from_its_sign_in_metadata_first_and_from_about_only_when_that_has_none()
    {
        // JulOS answers /api/about with 401 without a session and publishes julos_display_name in its sign-in metadata (found by the connect run against JulOS 0.35.0)
        await using var w = await World.CreateAsync(configure: false);
        var directory = w.Kit.App.Services.GetRequiredService<HubDirectory>();
        var ct = TestContext.Current.CancellationToken;
        w.Hub.AboutName = null; w.Hub.DisplayName = "JulOS";
        Assert.Equal("JulOS", await directory.ReadNameAsync(w.Hub.Url, ct));
        w.Hub.AboutName = "Old Name";
        Assert.Equal("JulOS", await directory.ReadNameAsync(w.Hub.Url, ct));                     // the metadata wins
        w.Hub.DisplayName = null;
        Assert.Equal("Old Name", await directory.ReadNameAsync(w.Hub.Url, ct));                  // a hub without the field: about, as before
        w.Hub.DisplayName = "Evil\u202EemaN";
        Assert.Equal("Old Name", await directory.ReadNameAsync(w.Hub.Url, ct));                  // a format character is refused, the next place is asked
        w.Hub.AboutName = null; w.Hub.DisplayName = null;
        Assert.Null(await directory.ReadNameAsync(w.Hub.Url, ct));
    }


    [Fact]
    public async Task The_sign_in_page_offers_the_hub_only_while_it_is_on_and_nobody_is_signed_in_and_the_own_form_is_always_there()
    {
        await using var w = await World.CreateAsync(configure: false);
        var (plain, plainHtml) = await w.Kit.VisitAsync("/sign-in", null);
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.DoesNotContain(HubPaths.Begin, plainHtml);                                  // no hub: no button
        Assert.Contains("name=\"user\"", plainHtml);

        await w.ConfigureAsync(enabled: false);
        Assert.DoesNotContain(HubPaths.Begin, (await w.Kit.VisitAsync("/sign-in", null)).Html);       // set up but switched off: no button

        await w.ConfigureAsync(enabled: true);
        var (response, html) = await w.Kit.VisitAsync("/sign-in", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // the button carries the name the hub gave itself, in a form to the begin door, above "or" and the own form; the page knows nothing of the address, the client id or the secret
        Assert.Contains($"action=\"{HubPaths.Begin}\"", html);
        Assert.Contains("Sign in with Test Hub", StartAppKit.Plain(html));
        Assert.Contains("class=\"auth-or\"", html);
        Assert.Contains("name=\"user\"", html);
        Assert.DoesNotContain(w.Hub.Url, html);
        Assert.DoesNotContain(TestHub.ClientId, html);
        Assert.DoesNotContain(TestHub.Secret, html);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/(kit\.js|c/HubWindow\.js)"")", html);      // the kit's file for the eye (1.3.1) and the hub's window of an installed app (decision 749) are the only scripts of the door

        // the next stop travels with the button
        var next = await w.Kit.VisitAsync("/sign-in?next=%2Fitems%2Fnew", null);
        Assert.Contains("name=\"next\" value=\"/items/new\"", next.Html);

        // somebody who is signed in does not see the door at all
        Assert.Equal("/", StartAppKit.Location((await w.Kit.VisitAsync("/sign-in", w.Admin.Who)).Response));
    }

    [Fact]
    public async Task A_person_of_the_hub_signs_in_through_the_button_and_the_callback_gets_their_own_session_and_the_role_of_the_hub()
    {
        await using var w = await World.CreateAsync();
        var begin = await w.BeginAsync("/items/new");
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        Assert.Equal("no-store", begin.Headers.CacheControl?.ToString());
        var authorize = new Uri((await World.TargetAsync(begin)));
        var q = System.Web.HttpUtility.ParseQueryString(authorize.Query);
        Assert.Equal(w.Hub.Url + "/oidc/authorize", authorize.GetLeftPart(UriPartial.Path));
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Null(q["prompt"]);                                                          // a plain sign-in, never a new one asked for
        Assert.Null(q["max_age"]);
        var flowHeader = begin.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(FlowCookie + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", flowHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", flowHeader, StringComparison.OrdinalIgnoreCase);       // Lax on purpose: the hub sends the browser back with a top-level GET from another site

        var callback = w.Hub.Authorize(authorize.ToString(), "sub-anna", "member");
        var done = await w.CallbackAsync(callback, World.FlowOf(begin));
        // the callback signs in and answers with a tiny page that moves on to the stop the person asked for; a redirect right after a visit from another site would withhold the SameSite=Strict cookie
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.Equal("/items/new", done.Where);
        Assert.Contains("<a href=\"/items/new\">", done.Body);
        Assert.Equal("no-store", done.Response.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("<script", done.Body);
        Assert.NotNull(done.Session);
        var cookie = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Header!;
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        // the person is in as a member: the list answers 200, what only an administrator may see answers 403
        var me = w.Cookie(done.Session!);
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync("/", me)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync("/items/new", me)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync("/people", me)).Response.StatusCode);

        // what was kept: the own session with the sid of the hub, the sub on the person. No token of the hub, the flow is gone.
        Assert.Equal("sid-1", await w.Db.ScalarAsync<string>("select s.hub_sid from sessions s join users u on u.id = s.user_id where u.name = 'anna'"));
        Assert.Equal("sub-anna", await w.Db.ScalarAsync<string>("select hub_sub from users where name = 'anna'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from hub_flows"));
        Assert.Equal(w.Hub.LastIdToken, await w.Db.ScalarAsync<string>("select hub_hint from sessions where hub_sid = 'sid-1'"));      // of the hub's tokens only the ID token stays, as the hint for its sign-out
        // the session cookie is the app's own: random, and only its hash is in the table
        Assert.DoesNotContain(done.Session!, await w.Db.ScalarAsync<string>("select string_agg(hash, ',') from sessions") ?? "");
        var posted = Assert.Single(w.Hub.TokenRequests);
        Assert.Equal("authorization_code", posted["grant_type"]);
        Assert.True(posted["code_verifier"].Length >= 43);
        Assert.Equal("http://localhost" + HubPaths.Callback, posted["redirect_uri"]);
        Assert.DoesNotContain("client_secret", posted.Keys);                              // the secret travels in the header, not in the body
        Assert.Contains("hub.login", string.Join(' ', await w.Db.Data.QueryAsync("select event from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task A_fresh_app_takes_only_a_person_with_the_role_admin_as_its_first_and_makes_that_person_the_administrator()
    {
        await using var w = await World.CreateAsync(withAdmin: false);
        // nobody administers this app yet: the hub's installer linked it, and the first central sign-in decides who does (AUTH-09)
        var member = await w.SignInAsync("sub-mia", "member", "mia");
        Assert.Equal(HttpStatusCode.SeeOther, member.Status);
        Assert.Equal("/sign-in?hub_error=hub.failed", member.Where);                       // the page shows its general text, as for any failure the person cannot mend
        Assert.Null(member.Session);
        Assert.Equal(0, await w.CountAsync("select count(*) from users"));
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions"));
        Assert.Contains("no administrator exists yet", w.Kit.Logs.All);

        var owner = await w.SignInAsync("sub-owner", "admin", "owner", sid: "sid-2");
        Assert.NotNull(owner.Session);
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync("/people", w.Cookie(owner.Session!))).Response.StatusCode);            // the administrator of this app
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub = 'sub-owner' and 'admin' = any(roles) and state = 'active'"));

        // now the people the owner gave a role come in with it
        var later = await w.SignInAsync("sub-mia", "member", "mia", sid: "sid-3");
        Assert.NotNull(later.Session);
        Assert.Equal(2, await w.CountAsync("select count(*) from users"));
    }

    [Fact]
    public async Task The_role_comes_from_the_hub_at_every_sign_in_and_an_unknown_role_means_no_access_and_creates_nobody()
    {
        await using var w = await World.CreateAsync();
        var first = await w.SignInAsync("sub-anna", "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync("/items/new", w.Cookie(first.Session!))).Response.StatusCode);       // a viewer may not write
        var second = await w.SignInAsync("sub-anna", "admin", sid: "sid-2");
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync("/people", w.Cookie(second.Session!))).Response.StatusCode);                 // an admin of the hub administers this app too
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub = 'sub-anna'"));                                           // the same person, not a second one

        var before = await w.CountAsync("select count(*) from users");
        foreach (var role in new string?[] { "superuser", "Admin ", "", null })
        {
            var refused = await w.SignInAsync("sub-x", role);
            Assert.Equal("/sign-in?hub_error=hub.no_access", refused.Where);
            Assert.Equal(HttpStatusCode.SeeOther, refused.Status);                         // a failure is a plain redirect to the sign-in page
            Assert.Null(refused.Session);
        }
        Assert.Equal(before, await w.CountAsync("select count(*) from users"));
        // the sign-in page says why, in words
        var (_, html) = await w.Kit.VisitAsync("/sign-in?hub_error=hub.no_access", null);
        Assert.Contains("No access: the centre gave you no role in this app", StartAppKit.Plain(html));
        // a code that has no text is shown as nothing, and a text of the page is never made from the address
        var odd = await w.Kit.VisitAsync("/sign-in?hub_error=" + Uri.EscapeDataString("<b>x</b>"), null);
        Assert.DoesNotContain("<b>x</b>", odd.Html);
        Assert.DoesNotContain("class=\"auth-note\"", odd.Html);
    }

    [Fact]
    public async Task A_wrong_state_a_missing_cookie_and_a_repeated_callback_sign_nobody_in()
    {
        await using var w = await World.CreateAsync();
        var forged = await w.SignInAsync(changeCallback: u => Regex.Replace(u, "state=[^&]+", "state=forged"));
        Assert.Equal("/sign-in?hub_error=hub.state", forged.Where);
        Assert.Null(forged.Session);
        // another browser: the cookie that bound the flow to the browser that began is missing (login CSRF: a code of somebody else)
        var lost = await w.SignInAsync(sendFlowCookie: false);
        Assert.Equal("/sign-in?hub_error=hub.state", lost.Where);
        Assert.Null(lost.Session);
        // the cookie of another flow does not do either
        var begin = await w.BeginAsync();
        var other = await w.CallbackAsync(w.Hub.Authorize((await World.TargetAsync(begin)), "sub-anna", "member"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        Assert.Equal("/sign-in?hub_error=hub.state", other.Where);
        Assert.Null(other.Session);
        // the right browser, once: works; the same address again (a replay, a reload): refused
        var begin2 = await w.BeginAsync();
        var url2 = w.Hub.Authorize((await World.TargetAsync(begin2)), "sub-anna", "member", sid: "sid-2");
        Assert.NotNull((await w.CallbackAsync(url2, World.FlowOf(begin2))).Session);
        var replay = await w.CallbackAsync(url2, World.FlowOf(begin2));
        Assert.Equal("/sign-in?hub_error=hub.state", replay.Where);
        Assert.Null(replay.Session);
        // a flow that ran out is refused
        var begin3 = await w.BeginAsync();
        var url3 = w.Hub.Authorize((await World.TargetAsync(begin3)), "sub-anna", "member", sid: "sid-3");
        await w.Db.ExecAsync("update hub_flows set expires_at = now() - interval '1 minute'");
        Assert.Equal("/sign-in?hub_error=hub.state", (await w.CallbackAsync(url3, World.FlowOf(begin3))).Where);
        Assert.Equal(0, await w.CountAsync("select count(*) from users where hub_sub is not null and name <> 'anna'"));
    }

    [Fact]
    public async Task A_token_that_is_not_exactly_right_and_an_answer_with_an_error_sign_nobody_in()
    {
        await using var w = await World.CreateAsync();
        var cases = new (string Why, Action<Dictionary<string, object>>? Tamper, ECDsa? Key, string? Alg)[]
        {
            ("another nonce", c => c["nonce"] = "not-the-nonce-of-this-flow", null, null),
            ("another issuer", c => c["iss"] = "http://127.0.0.1:1", null, null),
            ("another audience", c => c["aud"] = "another-app", null, null),
            ("expired", c => { c["iat"] = Now() - 900; c["exp"] = Now() - 600; }, null, null),
            ("no subject", c => c.Remove("sub"), null, null),
            ("signed with another key", null, w.Hub.OtherKey, null),
            ("not signed at all", null, null, "none"),
        };
        foreach (var (why, tamper, key, alg) in cases)
        {
            var r = await w.SignInAsync("sub-anna", "member", sid: "sid-" + why.Length, tamper: tamper, signWith: key, alg: alg);
            Assert.True(r.Where == "/sign-in?hub_error=hub.failed" && r.Session is null, $"{why}: {r.Where}");
        }
        Assert.Equal(0, await w.CountAsync("select count(*) from users where hub_sub is not null"));
        Assert.Equal(cases.Length, w.Hub.TokenRequests.Count);                              // each one really got as far as the token check
        var issuer = await w.SignInAsync(changeCallback: u => Regex.Replace(u, "iss=[^&]+", "iss=http%3A%2F%2F127.0.0.1%3A1"));
        Assert.Equal("/sign-in?hub_error=hub.failed", issuer.Where);
        var denied = await w.SignInAsync(changeCallback: u => Regex.Replace(u, "code=[^&]+", "error=access_denied"));
        Assert.Equal("/sign-in?hub_error=hub.denied", denied.Where);
        Assert.Equal(cases.Length, w.Hub.TokenRequests.Count);                              // the hub said no: nothing else was tried
    }

    [Fact]
    public async Task A_person_of_the_hub_is_never_joined_to_a_local_account_by_name_and_a_blocked_one_gets_no_session()
    {
        await using var w = await World.CreateAsync();
        var jul = await w.SignInAsync("sub-root", "admin", name: "root");                 // the local administrator is called "root"
        Assert.NotNull(jul.Session);
        Assert.Equal(2, await w.CountAsync("select count(*) from users"));
        Assert.Equal(1, await w.CountAsync("select count(*) from users where hub_sub is null and name = 'root'"));
        Assert.True(await w.AliveAsync(w.Admin.Token));                                    // the local account did not become reachable through the hub
        // such a person has no password here
        var login = await w.Kit.SendFormAsync("/sign-in", null, ("user", await w.Db.ScalarAsync<string>("select name from users where hub_sub = 'sub-root'")), ("password", TestAccounts.Password), ("code", "123456"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, login.Response.StatusCode);

        var anna = await w.SignInAsync("sub-anna", "member");
        var id = await w.Db.ScalarAsync<Guid>("select id from users where hub_sub = 'sub-anna'");
        var block = await w.Kit.SendFormAsync($"/people/{id}/block", w.Admin.Who);
        Assert.Equal(HttpStatusCode.SeeOther, block.Response.StatusCode);
        Assert.False(await w.AliveAsync(anna.Session!));
        var again = await w.SignInAsync("sub-anna", "member", sid: "sid-9");
        Assert.Equal("/sign-in?hub_error=hub.no_access", again.Where);
        Assert.Null(again.Session);
    }

    // ---- the hub is away ----

    [Fact]
    public async Task When_the_hub_is_away_the_button_says_so_in_words_the_own_form_still_works_and_health_says_degraded()
    {
        await using var w = await World.CreateAsync();
        var begin = await w.BeginAsync();
        var callback = w.Hub.Authorize((await World.TargetAsync(begin)), "sub-anna", "member");
        await w.Hub.StopAsync();

        // the button asks the hub itself, so a hub that went away is said in words and the person is not sent to a dead address
        var again = await w.BeginAsync();
        Assert.Equal(HttpStatusCode.SeeOther, again.StatusCode);
        Assert.Equal("/sign-in?hub_error=hub.unreachable", (await World.TargetAsync(again)));
        var (_, page) = await w.Kit.VisitAsync((await World.TargetAsync(again)), null);
        Assert.Contains("The centre cannot be reached. The own form still works.", StartAppKit.Plain(page));
        Assert.DoesNotContain("Exception", page);
        Assert.Contains("name=\"user\"", page);

        var back = await w.CallbackAsync(callback, World.FlowOf(begin));
        Assert.Equal("/sign-in?hub_error=hub.unreachable", back.Where);
        Assert.Null(back.Session);
        var health = JsonDocument.Parse(await (await w.Http.GetAsync("/api/health", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("degraded", health.RootElement.GetProperty("status").GetString());

        // every session that exists, and the own form, go on as if nothing happened
        Assert.True(await w.AliveAsync(w.Admin.Token));
        w.Kit.Accounts.NextStep();
        var signedIn = await w.Kit.SignInAsync("root", TestAccounts.Password, w.Kit.Accounts.Code(w.Admin.Secret));
        Assert.Equal(HttpStatusCode.SeeOther, signedIn.Response.StatusCode);
        Assert.Equal("/", StartAppKit.Location(signedIn.Response));
        Assert.NotNull(StartAppKit.SetCookie(signedIn.Response, StartAppKit.Cookie).Value);
    }

    [Fact]
    public async Task A_hub_that_is_off_cannot_begin_and_a_callback_then_signs_nobody_in()
    {
        await using var w = await World.CreateAsync(enabled: false);
        var begin = await w.BeginAsync();
        Assert.Equal("/sign-in?hub_error=hub.off", (await World.TargetAsync(begin)));
        var late = await w.CallbackAsync("http://localhost" + HubPaths.Callback + "?code=a&state=b", null);
        Assert.Equal("/sign-in?hub_error=hub.off", late.Where);
        Assert.Null(late.Session);
        // a hub whose description names another issuer is not accepted
        await w.ConfigureAsync(enabled: true);
        w.Hub.ReportedIssuer = "http://127.0.0.1:1";
        w.Kit.App.Services.GetRequiredService<HubDirectory>().Forget();
        var wrong = await w.BeginAsync();
        Assert.Equal("/sign-in?hub_error=hub.failed", (await World.TargetAsync(wrong)));
    }

    // ---- the doors: what the guard knows as what it is ----

    [Fact]
    public async Task The_endpoints_that_are_not_pages_are_exactly_the_list_of_raw_doors()
    {
        await using var w = await World.CreateAsync();
        var mapped = w.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api", StringComparison.Ordinal))      // the doors of the outside accounts lie outside /api and have their own test (OutsideDoorTests)
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => m + " " + e.RoutePattern.RawText))
            .Order().ToArray();
        // the ONE list: the raw doors, and the services that carry [ServiceEndpoint] (a System service is never on it, a mapped one never missing)
        var declared = ServiceEndpoints.Declared(w.Kit.App.Services, w.Kit.App.Services.GetRequiredService<BaseAppOptions>().Doors).Select(d => d.Method + " " + d.Path);
        Assert.Equal(RawDoors.Of(w.Kit.App.Services.GetRequiredService<BaseAppOptions>()).Where(d => d.Path.StartsWith("/api", StringComparison.Ordinal)).Select(d => d.Method + " " + d.Path).Concat(declared).Concat(w.Kit.App.Services.GetRequiredService<LiveStreams>().Mapped.Select(m => m.Method + " " + m.Path)).Order().ToArray(), mapped);
        // the hub's three paths are the ones 0.x had: the hub knows them
        Assert.Equal("/api/auth/hub/begin", HubPaths.Begin);
        Assert.Equal("/api/auth/hub/callback", HubPaths.Callback);
        Assert.Equal("/api/auth/hub/backchannel-logout", HubPaths.BackChannelLogout);
        Assert.Equal(DoorProof.Signature, RawDoors.All.Single(d => d.Path == HubPaths.BackChannelLogout).Proof);
        Assert.Equal(DoorProof.State, RawDoors.All.Single(d => d.Path == HubPaths.Callback).Proof);
    }

    [Fact]
    public async Task The_begin_door_wants_the_own_origin_and_every_door_answers_only_its_own_method()
    {
        await using var w = await World.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        HttpRequestMessage Form(string? origin, params (string, string)[] headers)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, HubPaths.Begin) { Content = new FormUrlEncodedContent([]) };
            if (origin is not null) r.Headers.Add("Origin", origin);
            foreach (var (n, v) in headers) r.Headers.Add(n, v);
            return r;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(Form(null), ct)).StatusCode);                                    // no origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(Form("https://evil.example"), ct)).StatusCode);                   // a foreign one
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(Form("null"), ct)).StatusCode);                                  // null alone is not enough
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(Form("http://localhost", ("Sec-Fetch-Site", "cross-site")), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Http.SendAsync(Form("null", ("Sec-Fetch-Site", "same-origin")), ct)).StatusCode);   // what a browser sends under no-referrer
        Assert.Equal(HttpStatusCode.OK, (await w.Http.SendAsync(Form("http://localhost"), ct)).StatusCode);
        // a body that is too large is refused before it is read
        var big = new HttpRequestMessage(HttpMethod.Post, HubPaths.Begin) { Content = new FormUrlEncodedContent([new("next", new string('a', 6000))]) };
        big.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await w.Http.SendAsync(big, ct)).StatusCode);

        // each door answers its own method only
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Http.GetAsync(HubPaths.Begin, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Http.PostAsync(HubPaths.Callback, new FormUrlEncodedContent([]), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Http.GetAsync(HubPaths.BackChannelLogout, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.GetAsync("/api/auth/hub/confirm", ct)).StatusCode);            // the confirm door is gone (AUTH-15)
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.GetAsync("/api/auth/hub/anything-else", ct)).StatusCode);
    }

    [Fact]
    public async Task The_logout_of_the_hub_ends_the_matching_sessions_a_token_works_once_and_needs_no_form_token()
    {
        await using var w = await World.CreateAsync();
        var a1 = (await w.SignInAsync("sub-anna", "member", sid: "sid-A")).Session!;
        var a2 = (await w.SignInAsync("sub-anna", "member", sid: "sid-B")).Session!;
        var b1 = (await w.SignInAsync("sub-ben", "member", name: "ben", sid: "sid-A2")).Session!;

        // no cookie, no Origin, no form token: the signed token is the proof
        var token = w.Hub.LogoutToken("sid-A", "sub-anna", jti: "jti-1");
        Assert.Equal(HttpStatusCode.OK, (await w.BackChannelAsync(token)).StatusCode);
        Assert.False(await w.AliveAsync(a1));                       // that central session is over here
        Assert.True(await w.AliveAsync(a2));                        // another session of the same person goes on
        Assert.True(await w.AliveAsync(b1));

        // the same token again: refused, and it ends nothing more (here: a session that later gets the same sid)
        var a3 = (await w.SignInAsync("sub-anna", "member", sid: "sid-A")).Session!;
        var replay = await w.BackChannelAsync(token);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("hub.token", JsonDocument.Parse(await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("error").GetString());
        Assert.True(await w.AliveAsync(a3));

        // by person only (no sid): every session of that person, not of others; and the person can sign in again afterwards
        Assert.Equal(HttpStatusCode.OK, (await w.BackChannelAsync(w.Hub.LogoutToken(null, "sub-anna"))).StatusCode);
        Assert.False(await w.AliveAsync(a2)); Assert.False(await w.AliveAsync(a3));
        Assert.True(await w.AliveAsync(b1));
        Assert.NotNull((await w.SignInAsync("sub-anna", "member", sid: "sid-C")).Session);
        // a sid that belongs to another person ends nothing; local sessions are never touched by the hub
        Assert.Equal(HttpStatusCode.OK, (await w.BackChannelAsync(w.Hub.LogoutToken("sid-A2", "sub-anna"))).StatusCode);
        Assert.True(await w.AliveAsync(b1));
        Assert.True(await w.AliveAsync(w.Admin.Token));
        Assert.Contains("hub.logout", string.Join(' ', await w.Db.Data.QueryAsync("select event from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task A_logout_token_that_is_not_exactly_right_ends_nothing_and_the_ordinary_rule_stays_everywhere_else()
    {
        await using var w = await World.CreateAsync();
        var session = (await w.SignInAsync("sub-anna", "member", sid: "sid-A")).Session!;
        var cases = new (string Why, string? Token)[]
        {
            ("no token", null),
            ("not a token", "garbage"),
            ("another key", w.Hub.LogoutToken("sid-A", "sub-anna", signWith: w.Hub.OtherKey)),
            ("another issuer", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => c["iss"] = "http://127.0.0.1:1")),
            ("another audience", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => c["aud"] = "another-app")),
            ("expired", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => { c["iat"] = Now() - 900; c["exp"] = Now() - 600; })),
            ("no event", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => c.Remove("events"))),
            ("with a nonce (an ID token is no logout token)", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => c["nonce"] = "n")),
            ("no jti", w.Hub.LogoutToken("sid-A", "sub-anna", tamper: c => c.Remove("jti"))),
            ("neither sid nor sub", w.Hub.LogoutToken(null, null)),
        };
        foreach (var (why, token) in cases)
        {
            var r = await w.BackChannelAsync(token);
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{why}: {r.StatusCode}");
            Assert.True(await w.AliveAsync(session), why);
        }
        // a body that is no form is not accepted either, and a body that is too large is cut off
        var json = await w.Http.PostAsync(HubPaths.BackChannelLogout, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
        var big = await w.BackChannelAsync(new string('a', 6000));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.True(await w.AliveAsync(session));
        // the paths of the hub are no way round the guard of anything else: a plain post to a page still needs its origin and its token
        var plain = await w.Http.PostAsync("/sign-out", new FormUrlEncodedContent([]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
    }

    // ---- sign out ----

    [Fact]
    public async Task Signing_out_goes_on_to_the_sign_out_of_the_hub_for_its_people_only()
    {
        await using var w = await World.CreateAsync();
        var session = (await w.SignInAsync()).Session!;
        var who = new TestPerson(Guid.Empty, session, await w.FormTokenAsync("sid-1"));
        var out1 = await w.Kit.SendFormAsync("/sign-out", who);
        Assert.Equal(HttpStatusCode.OK, out1.Response.StatusCode);
        // with the ID token as the hint and the app's own address to come back to: the hub then signs out without asking and returns the person here
        var url = new Uri(await World.TargetAsync(out1.Response));
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(w.Hub.Url + "/oidc/end-session", url.GetLeftPart(UriPartial.Path));
        Assert.Equal(TestHub.ClientId, q["client_id"]);
        Assert.Equal(w.Hub.LastIdToken, q["id_token_hint"]);
        Assert.Equal("http://localhost/", q["post_logout_redirect_uri"]);
        Assert.False(await w.AliveAsync(session));
        Assert.Contains("max-age=0", StartAppKit.SetCookie(out1.Response, StartAppKit.Cookie).Header!, StringComparison.OrdinalIgnoreCase);

        // a person of the own form signs out as before, to the sign-in page, and the hub is not asked
        var local = await w.Kit.SendFormAsync("/sign-out", w.Admin.Who);
        Assert.Equal("/sign-in", StartAppKit.Location(local.Response));
        // and when the hub went away, the person is signed out here all the same and goes to the sign-in page
        var again = (await w.SignInAsync(sid: "sid-2")).Session!;
        var token = await w.FormTokenAsync("sid-2");
        await w.Hub.StopAsync();
        w.Kit.App.Services.GetRequiredService<HubDirectory>().Forget();                    // (the description is kept for ten minutes; a hub that is gone and not remembered has no sign-out to go to)
        var gone = await w.Kit.SendFormAsync("/sign-out", new TestPerson(Guid.Empty, again, token));
        Assert.Equal("/sign-in", StartAppKit.Location(gone.Response));
        Assert.False(await w.AliveAsync(again));
    }

    // ---- the account of a person of the hub ----

    [Fact]
    public async Task A_person_of_the_hub_has_no_password_and_authenticator_cards_but_keeps_devices_and_history()
    {
        await using var w = await World.CreateAsync();
        var session = (await w.SignInAsync()).Session!;
        var (response, html) = await w.Kit.VisitAsync("/account", w.Cookie(session));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = StartAppKit.Plain(html);
        Assert.Contains("signed in through the central sign-in", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"/account/password\"", html);
        Assert.DoesNotContain("href=\"/account/authenticator\"", html);
        Assert.Contains("Devices", text);
        Assert.Contains("This device", text);
        Assert.Contains("Security history", text);
        Assert.Contains("Signed in through the centre", text);
        Assert.Equal("calls=2, trips=3, statements=10", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
    }

    // ---- AUTH-15: a person of the hub asks "Really?" on the same page, never the hub again ----

    [Fact]
    public async Task A_critical_step_of_a_hub_person_asks_Really_on_the_same_page_and_never_sends_her_to_the_hub_again()
    {
        await using var w = await World.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        // there is no confirm door of the hub and no confirm page any more: both answer as no door
        var mia = await w.Kit.AddPersonAsync("mia", "member");
        var owner = await w.SignInAsync("sub-owner", "admin", "owner", sid: "sid-2");
        Assert.NotNull(owner.Session);
        var who = new TestPerson(Guid.Empty, owner.Session!, await w.FormTokenAsync("sid-2"));
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.GetAsync("/api/auth/hub/confirm", ct)).StatusCode);
        Assert.True((await w.Kit.SendFormAsync("/api/auth/hub/confirm", who, ("purpose", "people.delete"), ("next", "/people"))).Response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync("/confirm?purpose=people.delete&next=%2Fpeople", who)).Response.StatusCode);

        // her critical step posted without the press asks "Really?" on the same page: nothing changes, no redirect, no hub
        var url = $"/people/{mia.Id}/delete";
        var asked = await w.Kit.SendFormAsync(url, who);
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Equal(1, await w.CountAsync($"select count(*) from users where id = '{mia.Id}'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from hub_flows"));                  // the hub was not asked

        // the press runs the step at once, with the same session (nothing signs her in again)
        var done = await w.Kit.PressReallyAsync(who, asked.Html);
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/people", StartAppKit.Location(done.Response));
        Assert.Equal(0, await w.CountAsync($"select count(*) from users where id = '{mia.Id}'"));
        Assert.True(await w.AliveAsync(owner.Session!));
        Assert.Equal(0, await w.CountAsync("select count(*) from hub_flows"));
    }

    [Fact]
    public async Task A_way_back_that_leaves_the_server_is_dropped_before_it_is_stored_and_the_begin_door_never_asks_for_a_new_sign_in()
    {
        await using var w = await World.CreateAsync();
        var begin = await w.BeginAsync("https://evil.example/");
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(await World.TargetAsync(begin)).Query);
        Assert.Null(q["prompt"]);                                                              // never "login": the hub asks nobody again (AUTH-15)
        Assert.Null(q["max_age"]);
        Assert.Equal("/", await w.Db.ScalarAsync<string>("select coalesce(back, '/') from hub_flows"));
        Assert.Null(HubSignIn.SafePath("https://example.com/"));
        Assert.Null(HubSignIn.SafePath("//example.com"));
        Assert.Null(HubSignIn.SafePath("/a\"><b>"));
        Assert.Null(HubSignIn.SafePath("/" + new string('a', 250)));
        Assert.Equal("/items/3?tab=x", HubSignIn.SafePath("/items/3?tab=x"));
    }

    // ---- SEC-01, SEC-02, CONTRACT-02: only the connected hub frames an app that allows it ----

    [Fact]
    public async Task An_embeddable_app_lets_only_the_connected_hub_frame_it_and_about_says_so()
    {
        await using var w = await World.CreateAsync(embeddable: true);
        var ct = TestContext.Current.CancellationToken;
        foreach (var url in new[] { "/sign-in", "/", "/offline.html", "/no-such-page" })
        {
            var page = await w.Http.SendAsync(w.Kit.Get(url, w.Admin.Token), ct);
            Assert.Contains("frame-ancestors " + w.Hub.Url + ";", page.Headers.GetValues("Content-Security-Policy").Single());
            Assert.False(page.Headers.Contains("X-Frame-Options"), url);
        }
        async Task<bool> EmbedAsync() => JsonDocument.Parse(await (await w.Http.GetAsync("/api/about", ct)).Content.ReadAsStringAsync(ct)).RootElement.GetProperty("embed").GetProperty("hub").GetBoolean();
        Assert.True(await EmbedAsync());

        await w.ConfigureAsync(enabled: false);                                            // switched off: back to no framing at all
        var off = await w.Http.SendAsync(w.Kit.Get("/", w.Admin.Token), ct);
        Assert.Contains("frame-ancestors 'none'", off.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", off.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(await EmbedAsync());
    }

    [Fact]
    public async Task An_app_with_the_dock_names_the_origin_of_its_hub_for_dock_js_and_every_other_app_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        async Task<string> PageAsync(World w) { var r = await w.Http.SendAsync(w.Kit.Get("/", w.Admin.Token), ct); r.EnsureSuccessStatusCode(); return await r.Content.ReadAsStringAsync(ct); }
        await using (var w = await World.CreateAsync(embeddable: true, dock: true))
        {
            var html = await PageAsync(w);
            Assert.Contains("<meta name=\"base-desk\" content=\"" + w.Hub.Url + "\">", html);          // the hub the app is connected to: the origin it lets frame it
            var src = System.Text.RegularExpressions.Regex.Match(html, @"<script type=""module"" src=""(/a/[^/""]+/dock\.js)""></script>");
            Assert.True(src.Success);
            Assert.True(html.IndexOf(src.Value, StringComparison.Ordinal) < html.IndexOf("</head>", StringComparison.Ordinal));          // in the head, before the page's own modules
            Assert.True((await w.Http.GetAsync(src.Groups[1].Value, ct)).IsSuccessStatusCode);
            var cutoff = await w.Http.SendAsync(w.Kit.Get("/sign-in", null), ct);
            Assert.DoesNotContain("base-desk", await cutoff.Content.ReadAsStringAsync(ct));               // nobody signed in: no helper
        }
        await using (var w = await World.CreateAsync(embeddable: true))                                    // embeddable, but no dock
        {
            var html = await PageAsync(w);
            Assert.DoesNotContain("base-desk", html);
            Assert.DoesNotContain("dock.js", html);
        }
        await using (var w = await World.CreateAsync(embeddable: true, dock: true, enabled: false))         // the hub switched off: nothing to name
        {
            var html = await PageAsync(w);
            Assert.DoesNotContain("base-desk", html);
        }
    }

    [Fact]
    public async Task An_app_with_the_default_options_is_framed_by_the_connected_hub_alone_and_by_nobody_without_a_hub()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);                    // not a line about Embeddable: on by default
        Assert.True(kit.App.Services.GetRequiredService<BaseAppOptions>().Embeddable);
        var admin = await kit.AddRealPersonAsync("root", "admin");
        var none = await kit.Client.SendAsync(kit.Get("/", admin.Token), ct);       // no hub linked: nobody frames
        Assert.Contains("frame-ancestors 'none'", none.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", none.Headers.GetValues("X-Frame-Options").Single());
        await using var w = await World.CreateAsync();                             // a hub linked: it alone
        var page = await w.Http.SendAsync(w.Kit.Get("/", w.Admin.Token), ct);
        Assert.Contains("frame-ancestors " + w.Hub.Url + ";", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(page.Headers.Contains("X-Frame-Options"));
    }

    [Fact]
    public async Task About_tells_the_hub_how_the_app_wants_to_be_connected_exactly_as_its_connect_page_asks()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { HubScopes = ["vault", "hosts"] });
        var about = JsonDocument.Parse(await kit.Client.GetStringAsync("/api/about", TestContext.Current.CancellationToken)).RootElement.GetProperty("connect");
        Assert.Equal("/connect/back", about.GetProperty("back").GetString());
        Assert.Equal(BeginConnectAsk.ReturnPath, about.GetProperty("back").GetString());
        var roles = kit.App.Services.GetRequiredService<Base.Accounts.AppRoles>().All.Select(r => r.Key);
        Assert.Equal(roles, about.GetProperty("roles").EnumerateArray().Select(e => e.GetString()));          // the list the connect page sends as signin_roles
        Assert.Equal(["ai", "signin", "notify", "report", "vault", "hosts"], about.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(3, about.EnumerateObject().Count());                                                       // nothing beyond back, roles and scopes
    }

    [Fact]
    public async Task An_app_that_does_not_allow_it_is_never_framed_even_with_a_hub()
    {
        await using var w = await World.CreateAsync(embeddable: false);
        var page = await w.Http.SendAsync(w.Kit.Get("/", w.Admin.Token), TestContext.Current.CancellationToken);
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", page.Headers.GetValues("X-Frame-Options").Single());
        var about = JsonDocument.Parse(await (await w.Http.GetAsync("/api/about", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(about.RootElement.GetProperty("embed").GetProperty("hub").GetBoolean());
    }

    [Fact]
    public async Task The_consent_page_of_connect_is_never_framed_even_by_the_hub_of_an_embeddable_app()
    {
        await using var w = await World.CreateAsync(embeddable: true, connect: true);
        var ct = TestContext.Current.CancellationToken;
        // the app is framed by its hub on every page ...
        Assert.Contains("frame-ancestors " + w.Hub.Url + ";", (await w.Http.SendAsync(w.Kit.Get("/", w.Admin.Token), ct)).Headers.GetValues("Content-Security-Policy").Single());
        // ... except the consent page of connect: a button that hands out a key is never shown in a frame (SEC-01, CONTRACT-03), in the page, in its post and in the bounce
        var challenge = Base.Accounts.ConnectRules.S256(new string('v', 43));
        var url = "/connect?app=Calendar&return=" + Uri.EscapeDataString("https://cal.example/back") + "&want=demo.read&state=state-of-the-asking-app-0001&code_challenge=" + challenge + "&code_challenge_method=S256";
        var page = await w.Http.SendAsync(w.Kit.Get(url, w.Admin.Token), ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, page.StatusCode);
        void NotFramed(HttpResponseMessage r)
        {
            Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
            Assert.DoesNotContain(w.Hub.Url, r.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("DENY", r.Headers.GetValues("X-Frame-Options").Single());
        }
        NotFramed(page);
        var bounce = w.Kit.Get(url);
        bounce.Headers.Add("Sec-Fetch-Site", "cross-site");
        NotFramed(await w.Http.SendAsync(bounce, ct));
        var posted = await w.Http.SendAsync(w.Kit.Post(url, w.Admin.Who, w.Admin.Who.FormToken, [new("do", "deny")]), ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, posted.StatusCode);
        NotFramed(posted);
    }
}
