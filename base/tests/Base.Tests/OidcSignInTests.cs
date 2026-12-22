using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Base.Tests;

/// <summary>
/// "Sign in through an outside OpenID Connect provider" (AUTH-19), page level, against the small provider of the tests (<see cref="TestOidcProvider"/>, its own throwaway keys): the flow is single-use and bound to the browser, every wrong token is refused, a person is
/// found by (issuer, sub) and never by name or e-mail, the role claim maps, the back-channel logout needs everything right and works once, and without a hub link the sign-in page names neither JulOS nor the hub. Throwaway values only, no real provider.
/// </summary>
public partial class OidcSignInTests
{
    private const string FlowCookie = "startapp_oidcflow";
    private const string Auto = "startapp_oidcauto";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestOidcProvider Provider;
        public required RealPerson Admin;

        public HttpClient Http => Kit.Client;

        public static async Task<World> CreateAsync(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder, TestOidcProvider>? configure = null, Action<TestOidcProvider>? tuneProvider = null, bool off = false)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var provider = await TestOidcProvider.StartAsync();
            tuneProvider?.Invoke(provider);
            var kit = await StartAppKit.StartAsync(db, configure: b =>
            {
                if (configure is not null) configure(b, provider);
                else if (!off)
                {
                    b.Configuration["OIDC_AUTHORITY"] = provider.Issuer;
                    b.Configuration["OIDC_CLIENT_ID"] = TestOidcProvider.ClientId;
                    b.Configuration["OIDC_CLIENT_SECRET"] = TestOidcProvider.Secret;
                    b.Configuration["OIDC_NAME"] = "Test Provider";
                }
            });
            return new World { Db = db, Kit = kit, Provider = provider, Admin = await kit.AddRealPersonAsync("root", "admin") };
        }

        public Task<long> CountAsync(string sql) => Db.ScalarAsync<long>(sql);

        /// <summary>A page load as a browser says it: the headers of Fetch Metadata.</summary>
        public HttpRequestMessage Browser(string url, string dest = "document", string site = "none", string? cookie = null)
        {
            var r = Kit.Get(url, extraCookie: cookie);
            r.Headers.Add("Sec-Fetch-Dest", dest); r.Headers.Add("Sec-Fetch-Mode", "navigate"); r.Headers.Add("Sec-Fetch-Site", site);
            r.Headers.Add("Accept-Language", "en");
            return r;
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage r) => Http.SendAsync(r, TestContext.Current.CancellationToken);

        /// <summary>The form of the button, as a browser posts it: the own origin, no session.</summary>
        public Task<HttpResponseMessage> BeginAsync(string? next = null) =>
            Http.SendAsync(Kit.Post(OidcPaths.Begin, null, null, next is null ? [] : [new("next", next)]), TestContext.Current.CancellationToken);

        /// <summary>Where an answer sends the browser on: the address of a redirect, or the one a page that moves on goes to.</summary>
        public static async Task<string> TargetAsync(HttpResponseMessage r) =>
            r.StatusCode is HttpStatusCode.SeeOther or HttpStatusCode.Found ? r.Headers.Location!.OriginalString
            : WebUtility.HtmlDecode(Regex.Match(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), "http-equiv=\"refresh\" content=\"0;url=([^\"]*)").Groups[1].Value);

        public static string FlowOf(HttpResponseMessage r) => StartAppKit.SetCookie(r, FlowCookie).Value ?? throw new InvalidOperationException("no flow cookie");

        public async Task<Outcome> CallbackAsync(string callbackUrl, string? flowCookie)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, new Uri(callbackUrl).PathAndQuery);
            if (flowCookie is not null) req.Headers.Add("Cookie", FlowCookie + "=" + flowCookie);
            return await Outcome.OfAsync(await Http.SendAsync(req, TestContext.Current.CancellationToken));
        }

        /// <summary>The browser's part: begin at the button, go to the provider, come back with the code.</summary>
        public async Task<Outcome> SignInAsync(string sub = "sub-anna", string? role = "member", string? name = "anna", string? sid = "sid-1", string? next = null,
            Action<Dictionary<string, object>>? tamper = null, SigningCredentials? credentials = null, bool unsigned = false, bool sendFlowCookie = true)
        {
            var begin = await BeginAsync(next);
            Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
            var callback = Provider.Authorize(await TargetAsync(begin), sub, role, name, sid, tamper, credentials, unsigned);
            return await CallbackAsync(callback, sendFlowCookie ? FlowOf(begin) : null);
        }

        public TestPerson Cookie(string session) => new(Guid.Empty, session, "");

        /// <summary>Whether the cookie is a session: the account page answers 200, anything else goes to the sign-in.</summary>
        public async Task<bool> AliveAsync(string session) => (await Kit.VisitAsync("/account", Cookie(session))).Response.StatusCode == HttpStatusCode.OK;

        public Task<string> RoleOfAsync(string sub) => Db.ScalarAsync<string>("select roles[1] from users where oidc_sub = $1", sub);

        public async ValueTask DisposeAsync() { await Provider.DisposeAsync(); await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    private sealed partial record Outcome(HttpStatusCode Status, string Where, string? Session, string Body, HttpResponseMessage Response)
    {
        [GeneratedRegex("""http-equiv="refresh" content="0;url=([^"]*)""")]
        private static partial Regex Refresh();

        public static async Task<Outcome> OfAsync(HttpResponseMessage r)
        {
            var body = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var where = r.StatusCode == HttpStatusCode.SeeOther ? r.Headers.Location!.OriginalString : WebUtility.HtmlDecode(Refresh().Match(body).Groups[1].Value);
            var session = StartAppKit.SetCookie(r, StartAppKit.Cookie).Value;
            return new Outcome(r.StatusCode, where, string.IsNullOrEmpty(session) ? null : session, body, r);
        }
    }

    // ---- the flow ----

    [Fact]
    public async Task The_state_the_nonce_and_the_verifier_are_single_use_ten_minutes_and_bound_to_the_browser_that_began()
    {
        await using var w = await World.CreateAsync();
        var begin = await w.BeginAsync("/items/new");
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        Assert.Equal("no-store", begin.Headers.CacheControl?.ToString());
        var authorize = await World.TargetAsync(begin);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(authorize).Query);
        Assert.StartsWith(w.Provider.Issuer + "/authorize?", authorize);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("openid profile email roles", q["scope"]);                       // no offline_access: nothing here keeps a refresh token
        Assert.DoesNotContain("offline_access", authorize);
        Assert.Equal(43, q["state"]!.Length); Assert.Equal(43, q["nonce"]!.Length);        // 256 random bits each
        Assert.Equal("http://localhost" + OidcPaths.Callback, q["redirect_uri"]);
        var flowHeader = begin.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(FlowCookie + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", flowHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", flowHeader, StringComparison.OrdinalIgnoreCase);       // Lax on purpose: the provider sends the browser back with a top-level GET from another site
        Assert.Contains("max-age=600", flowHeader, StringComparison.OrdinalIgnoreCase);        // ten minutes
        // only the hash of the state is stored, the verifier only encrypted
        Assert.Equal(0, await w.CountAsync("select count(*) from oidc_flows where state_hash = '" + q["state"] + "'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from oidc_flows"));

        var callback = w.Provider.Authorize(authorize, "sub-anna", "member");
        // a browser that is not the one that began (no cookie, another cookie): refused, and the flow is used up by the look
        var foreign = await w.CallbackAsync(callback, "another-browser-0000000000000000000000000000");
        Assert.Equal("/sign-in?oidc_error=oidc.state", foreign.Where);
        Assert.Null(foreign.Session);
        Assert.Equal(0, await w.CountAsync("select count(*) from oidc_flows"));
        var again = await w.CallbackAsync(callback, World.FlowOf(begin));
        Assert.Equal("/sign-in?oidc_error=oidc.state", again.Where);
        Assert.Equal(0, await w.CountAsync("select count(*) from users where oidc_sub is not null"));

        // one that is right works once; the same answer again is a used state
        var second = await w.BeginAsync("/items/new");
        var good = w.Provider.Authorize(await World.TargetAsync(second), "sub-anna", "member");
        var done = await w.CallbackAsync(good, World.FlowOf(second));
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.Equal("/items/new", done.Where);                                           // a page that moves on (the SameSite=Strict cookie must come with the next request)
        Assert.NotNull(done.Session);
        var sessionCookie = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Header!;
        Assert.Contains("samesite=strict", sessionCookie, StringComparison.OrdinalIgnoreCase);
        var replay = await w.CallbackAsync(good, World.FlowOf(second));
        Assert.Equal("/sign-in?oidc_error=oidc.state", replay.Where);
        Assert.Null(replay.Session);
        // the exchange carried the verifier and the redirect address
        var token = w.Provider.TokenRequests.Last().Form;
        Assert.Equal("authorization_code", token["grant_type"]);
        Assert.Equal(43, token["code_verifier"].Length);

        // a flow older than ten minutes is gone
        var late = await w.BeginAsync();
        await w.Db.ExecAsync("update oidc_flows set expires_at = now() - interval '1 minute'");
        var lateBack = await w.CallbackAsync(w.Provider.Authorize(await World.TargetAsync(late), "sub-late", "member"), World.FlowOf(late));
        Assert.Equal("/sign-in?oidc_error=oidc.state", lateBack.Where);
        // an error of the provider signs nobody in and says so
        var denied = await w.BeginAsync();
        var dq = System.Web.HttpUtility.ParseQueryString(new Uri(await World.TargetAsync(denied)).Query);
        var deniedBack = await w.CallbackAsync(dq["redirect_uri"] + "?error=access_denied&state=" + Uri.EscapeDataString(dq["state"]!), World.FlowOf(denied));
        Assert.Equal("/sign-in?oidc_error=oidc.denied", deniedBack.Where);
    }

    [Fact]
    public async Task A_token_with_the_wrong_issuer_audience_algorithm_signature_expiry_issue_time_or_nonce_is_refused_each_by_itself()
    {
        await using var w = await World.CreateAsync();
        var cases = new (string Name, Action<Dictionary<string, object>>? Tamper, Func<TestOidcProvider, SigningCredentials?> Sign, bool Unsigned)[]
        {
            ("issuer", c => c["iss"] = "https://other.example", p => p.Ec(), false),
            ("issuer with a path cut off", c => c["iss"] = w.Provider.Url, p => p.Ec(), false),
            ("audience", c => c["aud"] = "someone-else", p => p.Ec(), false),
            ("audience list without us", c => c["aud"] = new[] { "a", "b" }, p => p.Ec(), false),
            ("two audiences, azp not us", c => c["aud"] = new[] { TestOidcProvider.ClientId, "b" }, p => p.Ec(), false),
            ("alg none", null, p => null, true),
            ("alg HS256", null, p => p.Hs256(), false),
            ("another key", null, p => p.Other(), false),
            ("expired", c => c["exp"] = TestOidcProvider.Now() - 3600, p => p.Ec(), false),
            ("no expiry", c => c.Remove("exp"), p => p.Ec(), false),
            ("issued in the future", c => { c["iat"] = TestOidcProvider.Now() + 3600; c["exp"] = TestOidcProvider.Now() + 7200; }, p => p.Ec(), false),
            ("no iat", c => c.Remove("iat"), p => p.Ec(), false),
            ("nonce", c => c["nonce"] = "not-the-one", p => p.Ec(), false),
            ("no nonce", c => c.Remove("nonce"), p => p.Ec(), false),
            ("no sub", c => c.Remove("sub"), p => p.Ec(), false),
        };
        foreach (var (name, tamper, sign, unsigned) in cases)
        {
            var outcome = await w.SignInAsync("sub-bad", "member", tamper: tamper, credentials: sign(w.Provider), unsigned: unsigned);
            Assert.True(outcome.Where == "/sign-in?oidc_error=oidc.failed", name + ": " + outcome.Where);
            Assert.True(outcome.Session is null, name);
        }
        Assert.Equal(0, await w.CountAsync("select count(*) from users where oidc_sub is not null"));
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions where oidc_hint is not null"));

        // two audiences are fine when the token says it was issued to us (azp); RS256 is as good as ES256
        var ok = await w.SignInAsync("sub-two", "member", tamper: c => { c["aud"] = new[] { TestOidcProvider.ClientId, "b" }; c["azp"] = TestOidcProvider.ClientId; }, credentials: w.Provider.Rsa());
        Assert.NotNull(ok.Session);
        // an issuer with a trailing slash is the same issuer
        var slash = await w.SignInAsync("sub-slash", "member", tamper: c => c["iss"] = w.Provider.Issuer + "/");
        Assert.NotNull(slash.Session);
    }

    [Fact]
    public async Task An_issuer_in_the_description_that_is_not_the_authority_is_refused_with_or_without_a_trailing_slash_accepted()
    {
        await using var w = await World.CreateAsync(tuneProvider: p => p.ReportedIssuer = "https://elsewhere.example/realm");
        var begin = await w.BeginAsync();
        Assert.Equal("/sign-in?oidc_error=oidc.failed", await World.TargetAsync(begin));          // the description vouches for another provider: no flow starts
        await using var slash = await World.CreateAsync(configure: (b, p) =>
        {
            p.ReportedIssuer = p.Issuer + "/";
            b.Configuration["OIDC_AUTHORITY"] = p.Issuer + "/"; b.Configuration["OIDC_CLIENT_ID"] = TestOidcProvider.ClientId; b.Configuration["OIDC_CLIENT_SECRET"] = TestOidcProvider.Secret;
        });
        Assert.NotNull((await slash.SignInAsync()).Session);
    }

    [Fact]
    public async Task An_address_of_the_description_that_is_not_the_provider_s_own_is_refused_before_a_code_or_a_secret_goes_there()
    {
        await using var evil = await TestOidcProvider.StartAsync();
        foreach (var name in new[] { "token_endpoint", "authorization_endpoint", "jwks_uri" })
        {
            await using var w = await World.CreateAsync(tuneProvider: p => p.Override[name] = evil.Url + "/realm/x");
            Assert.Equal("/sign-in?oidc_error=oidc.failed", await World.TargetAsync(await w.BeginAsync()));      // no flow starts
            Assert.Empty(evil.TokenRequests);                                                                     // the secret went nowhere
            Assert.Equal(0, evil.JwksRequests);
        }
        // a token endpoint of the same host on another port is another origin too, and so is one with a user in it
        await using (var w = await World.CreateAsync(tuneProvider: p => p.Override["token_endpoint"] = p.Url.Replace("127.0.0.1:", "127.0.0.1:1") + "/realm/token"))
            Assert.Equal("/sign-in?oidc_error=oidc.failed", await World.TargetAsync(await w.BeginAsync()));
        // an end-session address elsewhere is left out: the person is signed out here only and the browser is never sent there
        await using var other = await World.CreateAsync(tuneProvider: p => p.Override["end_session_endpoint"] = evil.Url + "/realm/logout");
        var outcome = await other.SignInAsync("sub-o", "member", sid: "sid-out");
        Assert.NotNull(outcome.Session);
        var form = await other.Db.ScalarAsync<string>("select form_token from sessions where oidc_sid = 'sid-out'");
        var signOut = await other.Http.SendAsync(other.Kit.Post("/sign-out", new TestPerson(Guid.Empty, outcome.Session!, form), form, []), TestContext.Current.CancellationToken);
        Assert.Equal("/sign-in", await World.TargetAsync(signOut));
    }

    [Fact]
    public void An_address_must_have_the_origin_of_the_authority_or_the_internal_address_and_may_not_be_plain_http_when_the_authority_is_https()
    {
        static string? Ask(string address, string authority = "https://id.example.com/realm", string inner = "http://idp.internal.example.com:8080/realm")
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { ["e"] = address }));
            return OidcDirectory.Endpoint(doc.RootElement, "e", authority, inner);
        }
        Assert.NotNull(Ask("https://id.example.com/realm/token"));
        Assert.NotNull(Ask("http://idp.internal.example.com:8080/realm/token"));                 // the internal address the administrator named
        Assert.Null(Ask("https://evil.example.com/realm/token"));
        Assert.Null(Ask("https://id.example.com.evil.example/realm/token"));
        Assert.Null(Ask("https://id.example.com:8443/realm/token"));
        Assert.Null(Ask("http://id.example.com/realm/token"));                                   // plain http for the public host
        Assert.Null(Ask("http://idp.internal.example.com:9/realm/token"));                       // another port of the internal host
        Assert.Null(Ask("https://" + "user:secret@id.example.com/realm/token"));
        Assert.Null(Ask("https://id.example.com/realm/token#frag"));
        Assert.NotNull(Ask("http://id.example.com/realm/token", "http://id.example.com/realm", "http://id.example.com/realm"));    // an http authority (this machine) may use http
    }

    [Fact]
    public async Task An_unknown_key_id_reads_the_keys_once_more_and_not_again_inside_a_minute()
    {
        await using var w = await World.CreateAsync();
        Assert.NotNull((await w.SignInAsync("sub-a", "member")).Session);
        Assert.Equal(1, w.Provider.JwksRequests);                                                 // read once and kept
        Assert.NotNull((await w.SignInAsync("sub-a", "member", credentials: w.Provider.Rsa())).Session);
        Assert.Equal(1, w.Provider.JwksRequests);

        // the provider rotated: the old key is gone. A token with the new key id is unknown at first, but the keys were read a moment ago, so they are not read again inside a minute
        w.Provider.Rotated = true;
        var early = await w.SignInAsync("sub-b", "member", credentials: w.Provider.Other(TestOidcProvider.NewKid));
        Assert.Equal("/sign-in?oidc_error=oidc.failed", early.Where);
        Assert.Equal(1, w.Provider.JwksRequests);

        // a minute later one unknown key reads them once more (one reading, not two), and the token is good; a token with a key that is not published any more is refused after exactly one reading
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.NotNull((await w.SignInAsync("sub-b", "member", credentials: w.Provider.Other(TestOidcProvider.NewKid))).Session);
        Assert.Equal(2, w.Provider.JwksRequests);
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(61));
        var unknown = await w.SignInAsync("sub-c", "member", credentials: w.Provider.Ec());
        Assert.Equal("/sign-in?oidc_error=oidc.failed", unknown.Where);
        Assert.Equal(3, w.Provider.JwksRequests);
    }

    [Fact]
    public async Task The_client_secret_goes_in_the_basic_header_and_in_the_form_only_when_the_provider_says_it_takes_only_that()
    {
        await using var basic = await World.CreateAsync();
        Assert.NotNull((await basic.SignInAsync()).Session);
        var (auth, form) = basic.Provider.TokenRequests.Single();
        Assert.StartsWith("Basic ", auth);
        Assert.DoesNotContain("client_secret", form.Keys);

        await using var post = await World.CreateAsync(tuneProvider: p => p.PostOnly = true);
        Assert.NotNull((await post.SignInAsync()).Session);
        var (auth2, form2) = post.Provider.TokenRequests.Single();
        Assert.Null(auth2);
        Assert.Equal(TestOidcProvider.Secret, form2["client_secret"]);
    }

    // ---- who the person is ----

    [Fact]
    public async Task A_person_is_found_by_issuer_and_sub_and_never_linked_to_a_local_account_by_name_or_mail()
    {
        await using var w = await World.CreateAsync();
        // the provider says this person is called root and has the mail of the administrator of the app: still a new person, never the local account
        var anna = await w.SignInAsync("sub-1", "admin", "root", tamper: c => { c["email"] = "root@example.com"; c["email_verified"] = true; c["preferred_username"] = "root"; });
        Assert.NotNull(anna.Session);
        Assert.Equal(2, await w.CountAsync("select count(*) from users"));
        Assert.Equal("root", await w.Db.ScalarAsync<string>("select name from users where id = $1", w.Admin.Id));
        Assert.Equal(0, await w.CountAsync($"select count(*) from users where oidc_sub is not null and id = '{w.Admin.Id}'"));
        Assert.Equal("root-2", await w.Db.ScalarAsync<string>("select name from users where oidc_sub = 'sub-1'"));
        // the local account keeps its own password sign-in and its own session; the new person has no password
        Assert.True(await w.AliveAsync(w.Admin.Token));
        Assert.Equal("", await w.Db.ScalarAsync<string>("select password_hash from users where oidc_sub = 'sub-1'"));

        // the same sub again is the same person, with the name they were made with
        var again = await w.SignInAsync("sub-1", "admin", "root-renamed");
        Assert.NotNull(again.Session);
        Assert.Equal(2, await w.CountAsync("select count(*) from users"));
        Assert.Equal(2, await w.CountAsync("select count(*) from sessions where oidc_hint is not null"));
        // another sub with the same name is another person
        Assert.NotNull((await w.SignInAsync("sub-2", "member", "root")).Session);
        Assert.Equal(3, await w.CountAsync("select count(*) from users"));
        Assert.Equal(1, await w.CountAsync("select count(*) from users where oidc_sub = 'sub-2' and name = 'root-3'"));
        // the pair is unique in the table: a second person with the same issuer and sub cannot be made, whatever the name
        var users = w.Kit.App.Services.GetRequiredService<UserStore>();
        Assert.Null(await users.CreateOidcPersonAsync("dup", "member", w.Provider.Issuer, "sub-1", [], new Dictionary<string, double>(), TestContext.Current.CancellationToken));
        Assert.Equal(3, await w.CountAsync("select count(*) from users"));
    }

    [Fact]
    public async Task The_role_claim_gives_the_role_when_it_is_one_of_the_app_s_an_unknown_one_the_least_powerful_and_no_claim_keeps_the_role()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("viewer", (await w.SignInAsync("sub-new", role: null)).Session is null ? "" : await w.RoleOfAsync("sub-new"));      // no claim: a new person gets the least powerful role (the viewer reads only)
        Assert.Equal("member", await RoleAfter(w, "sub-m", "member"));
        Assert.Equal("viewer", await RoleAfter(w, "sub-v", "viewer"));
        Assert.Equal("admin", await RoleAfter(w, "sub-a", "admin"));
        Assert.Equal("viewer", await RoleAfter(w, "sub-x", "superuser"));                     // a role this app does not know: the least powerful one
        Assert.Equal("viewer", await RoleAfter(w, "sub-y", "ADMIN"));                          // a key is a key: no guessing by case
        // "role" is a text: a list under it is no role claim (a new person is then a viewer, as with no claim)
        Assert.Equal("viewer", await RoleAfter(w, "sub-l", null, c => c["role"] = new[] { "member", "admin" }));
        // the role is refreshed at every sign-in
        Assert.Equal("viewer", await RoleAfter(w, "sub-r", "viewer"));
        Assert.Equal("member", await RoleAfter(w, "sub-r", "member"));
        Assert.Equal("viewer", await RoleAfter(w, "sub-r", "viewer"));
        // an existing person with no claim keeps theirs, and an unknown claim lowers it
        Assert.Equal("viewer", await RoleAfter(w, "sub-k", "viewer"));
        Assert.Equal("member", await RoleAfter(w, "sub-k", "member"));
        Assert.Equal("member", await RoleAfter(w, "sub-k", null));
        Assert.Equal("viewer", await RoleAfter(w, "sub-k", "unknown-role"));
        // a role is never taken from a claim that is not a text
        Assert.Equal("viewer", await RoleAfter(w, "sub-n", null, c => c["role"] = 7));
    }

    [Fact]
    public void The_role_claim_name_is_role_roles_or_groups_a_text_or_a_list_and_the_first_role_the_app_knows_wins_and_none_known_is_the_least_powerful_never_admin()
    {
        var app = new AppRoles([AppRoles.Default[0], new("member", new Localized("Member"), ["items.read", "items.write"]), new("viewer", new Localized("Viewer"), ["items.read"])]);          // the viewer has the fewest permissions
        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
        // role: a text; a list, a number or an object is nothing
        Assert.Equal(["member"], OidcTokens.RoleValues("role", Json("\"member\"")));
        Assert.Empty(OidcTokens.RoleValues("role", Json("[\"member\"]")));
        Assert.Empty(OidcTokens.RoleValues("role", Json("7")));
        Assert.Empty(OidcTokens.RoleValues("role", Json("{}")));
        Assert.Empty(OidcTokens.RoleValues("role", null));
        // roles and groups: a text, or a list of texts in the provider's order (what is no text is dropped)
        foreach (var name in new[] { "roles", "groups" })
        {
            Assert.Equal(["viewer"], OidcTokens.RoleValues(name, Json("\"viewer\"")));
            Assert.Equal(["x", "member", "admin"], OidcTokens.RoleValues(name, Json("[\"x\", 3, \"\", \"member\", \"admin\"]")));
            Assert.Empty(OidcTokens.RoleValues(name, Json("7")));
        }
        // the first one the app knows wins, the unknown before it are ignored
        Assert.Equal("member", OidcAccounts.RoleFor(app, ["member"]));                      // role as a text
        Assert.Equal("member", OidcAccounts.RoleFor(app, ["staff", "member", "admin"]));    // roles as a list
        Assert.Equal("viewer", OidcAccounts.RoleFor(app, ["viewer"]));                      // groups as a text
        Assert.Equal("admin", OidcAccounts.RoleFor(app, ["x", "admin", "member"]));
        // none known: the least powerful role, never admin; no value at all: no role given
        Assert.Equal("viewer", OidcAccounts.RoleFor(app, ["superuser"]));
        Assert.Equal("viewer", OidcAccounts.RoleFor(app, ["ADMIN", "root"]));
        Assert.Null(OidcAccounts.RoleFor(app, []));
    }

    [Fact]
    public async Task The_role_claim_the_environment_names_is_the_one_read_and_the_default_is_role_and_a_wrong_name_stops_the_start()
    {
        Assert.Equal("role", OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com"), ("OIDC_CLIENT_ID", "a"), ("OIDC_CLIENT_SECRET", "b"))).RoleClaimName);
        foreach (var name in new[] { "roles", "groups" })
            Assert.Equal(name, OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com"), ("OIDC_CLIENT_ID", "a"), ("OIDC_CLIENT_SECRET", "b"), ("OIDC_ROLE_CLAIM", name))).RoleClaimName);
        Assert.Equal("groups", OidcConfig.From(Env(("MATIDENTITY_AUTHORITY", "https://id.example.com"), ("MATIDENTITY_CLIENT_ID", "a"), ("MATIDENTITY_CLIENT_SECRET", "b"), ("OIDC_ROLE_CLAIM", "groups"))).RoleClaimName);
        Assert.Throws<InvalidOperationException>(() => OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com"), ("OIDC_CLIENT_ID", "a"), ("OIDC_CLIENT_SECRET", "b"), ("OIDC_ROLE_CLAIM", "admin"))));
        // through a real sign-in: with "groups" the claim "role" is ignored, the list is read, the unknown first value is skipped, and a list of unknown ones gives the viewer
        await using var w = await World.CreateAsync(configure: (b, provider) =>
        {
            b.Configuration["OIDC_AUTHORITY"] = provider.Issuer; b.Configuration["OIDC_CLIENT_ID"] = TestOidcProvider.ClientId; b.Configuration["OIDC_CLIENT_SECRET"] = TestOidcProvider.Secret;
            b.Configuration["OIDC_ROLE_CLAIM"] = "groups";
        });
        Assert.Equal("member", await RoleAfter(w, "sub-g1", null, c => c["groups"] = new[] { "staff", "member" }));
        Assert.Equal("viewer", await RoleAfter(w, "sub-g2", "admin", null));                 // "role" says admin, but it is not the claim read here
        Assert.Equal("viewer", await RoleAfter(w, "sub-g3", null, c => c["groups"] = new[] { "staff", "root" }));
        Assert.Equal("admin", await RoleAfter(w, "sub-g4", null, c => c["groups"] = "admin"));
    }

    private static async Task<string> RoleAfter(World w, string sub, string? role, Action<Dictionary<string, object>>? tamper = null)
    {
        var outcome = await w.SignInAsync(sub, role, tamper: tamper);
        Assert.NotNull(outcome.Session);
        return await w.RoleOfAsync(sub);
    }

    [Fact]
    public async Task A_blocked_person_stays_out_and_no_other_person_is_made_before_somebody_administers_the_app()
    {
        await using var w = await World.CreateAsync();
        Assert.NotNull((await w.SignInAsync("sub-b", "member")).Session);
        await w.Db.ExecAsync("update users set state = 'blocked' where oidc_sub = 'sub-b'");
        var blocked = await w.SignInAsync("sub-b", "admin");
        Assert.Equal("/sign-in?oidc_error=oidc.no_access", blocked.Where);
        Assert.Null(blocked.Session);
        Assert.Equal("member", await w.RoleOfAsync("sub-b"));                                   // not even the role was changed

        // no active administrator at all (the local one is blocked): only a person who comes with the role admin is let in (the rule of AUTH-09)
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Admin.Id);
        await w.Db.ExecAsync("delete from users where oidc_sub = 'sub-b'");
        var member = await w.SignInAsync("sub-c", "member");
        Assert.Equal("/sign-in?oidc_error=oidc.no_admin_yet", member.Where);
        Assert.Equal(0, await w.CountAsync("select count(*) from users where oidc_sub is not null"));
        Assert.NotNull((await w.SignInAsync("sub-d", "admin")).Session);
        Assert.Equal("admin", await w.RoleOfAsync("sub-d"));
    }

    [Fact]
    public async Task What_the_provider_says_about_entitlements_and_quotas_is_kept_on_the_person_and_read_through_the_caller_and_nothing_else_uses_it()
    {
        await using var w = await World.CreateAsync();
        var outcome = await w.SignInAsync("sub-e", "member", tamper: c =>
        {
            c["entitlements"] = new[] { "export", "reports", "export", "" };
            c["mat_quotas"] = new Dictionary<string, object> { ["storage_gb"] = 5, ["seats"] = 2.5, ["bad"] = "x" };
        });
        Assert.NotNull(outcome.Session);
        Assert.Equal("member", await w.RoleOfAsync("sub-e"));                                     // no effect on the role or the rights
        var data = w.Kit.App.Services.GetRequiredService<DataSources>();
        var access = w.Kit.App.Services.GetRequiredService<SessionAccess>();
        await using (var sql = new SqlScope(data.Read))
        {
            var caller = (await access.ReadAsync(sql, outcome.Session!, renew: false, TestContext.Current.CancellationToken)).Caller!;
            Assert.True(caller.ViaOidc);
            Assert.False(caller.ViaHub);
            Assert.Equal(["export", "reports"], caller.Entitlements);
            Assert.Equal(5, caller.Quotas["storage_gb"]); Assert.Equal(2.5, caller.Quotas["seats"]);
            Assert.False(caller.Quotas.ContainsKey("bad"));
        }
        // the next sign-in says what is true now
        var later = await w.SignInAsync("sub-e", "member", tamper: c => c["entitlements"] = new[] { "reports" });
        await using (var sql = new SqlScope(data.Read))
        {
            var caller = (await access.ReadAsync(sql, later.Session!, renew: false, TestContext.Current.CancellationToken)).Caller!;
            Assert.Equal(["reports"], caller.Entitlements);
            Assert.Empty(caller.Quotas);
        }
        // a person who did not come that way has none
        await using (var sql = new SqlScope(data.Read))
        {
            var local = (await access.ReadAsync(sql, w.Admin.Token, renew: false, TestContext.Current.CancellationToken)).Caller!;
            Assert.False(local.ViaOidc); Assert.Empty(local.Entitlements); Assert.Empty(local.Quotas);
        }
    }

    [Fact]
    public async Task The_session_keeps_the_id_token_and_the_provider_s_session_id_on_its_own_row_and_the_person_has_no_password_or_authenticator_page()
    {
        await using var w = await World.CreateAsync();
        var outcome = await w.SignInAsync("sub-s", "member", sid: "provider-session-9");
        Assert.NotNull(outcome.Session);
        Assert.Equal(w.Provider.LastIdToken, await w.Db.ScalarAsync<string>("select oidc_hint from sessions where oidc_sid = 'provider-session-9'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions where hub_sid is not null or hub_hint is not null"));
        var me = w.Cookie(outcome.Session!);
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync("/", me)).Response.StatusCode);
        // the account says the password is managed elsewhere, and the pages that would change it lead back
        var account = await w.Kit.VisitAsync("/account", me);
        Assert.Contains("outside sign-in", StartAppKit.Plain(account.Html));
        Assert.DoesNotContain("/account/password", account.Html);
        Assert.Equal("/account", StartAppKit.Location((await w.Kit.VisitAsync("/account/password", me)).Response));
        Assert.Equal("/account", StartAppKit.Location((await w.Kit.VisitAsync("/account/authenticator", me)).Response));
        // the administrator sees where the person comes from, and cannot give the role here
        var people = await w.Kit.VisitAsync("/people", w.Admin.Who);
        Assert.Contains("Outside sign-in", StartAppKit.Plain(people.Html));
        var person = await w.Db.ScalarAsync<Guid>("select id from users where oidc_sub = 'sub-s'");
        Assert.DoesNotContain($"/people/{person}/role", (await w.Kit.VisitAsync($"/people/{person}", w.Admin.Who)).Html);
    }

    // ---- sign-out ----

    [Fact]
    public async Task Signing_out_ends_the_session_and_goes_on_to_the_end_session_of_the_provider_with_the_hint_and_the_way_back()
    {
        await using var w = await World.CreateAsync();
        var outcome = await w.SignInAsync("sub-o", "member", sid: "sid-out");
        var form = await w.Db.ScalarAsync<string>("select form_token from sessions where oidc_sid = 'sid-out'");
        var out1 = await w.Http.SendAsync(w.Kit.Post("/sign-out", new TestPerson(Guid.Empty, outcome.Session!, form), form, []), TestContext.Current.CancellationToken);
        var target = await World.TargetAsync(out1);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(target).Query);
        Assert.StartsWith(w.Provider.Issuer + "/logout?", target);
        Assert.Equal(w.Provider.LastIdToken, q["id_token_hint"]);
        Assert.Equal("http://localhost" + OidcPaths.SignedOut, q["post_logout_redirect_uri"]);
        Assert.Equal(TestOidcProvider.ClientId, q["client_id"]);
        Assert.False(await w.AliveAsync(outcome.Session!));
        Assert.Equal(0, await w.CountAsync("select count(*) from sessions where oidc_sid = 'sid-out'"));

        // the way back after the provider's own sign-out: the sign-in page, which does not send the person on again by itself
        var back = await w.SendAsync(w.Browser(OidcPaths.SignedOut, site: "cross-site"));
        Assert.Equal(HttpStatusCode.SeeOther, back.StatusCode);
        Assert.Equal("/sign-in", back.Headers.Location!.OriginalString);
        var marker = StartAppKit.SetCookie(back, "startapp_signedout").Value;
        Assert.False(string.IsNullOrEmpty(marker));
        var page = await w.SendAsync(w.Browser("/sign-in", cookie: "startapp_signedout=1"));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(OidcPaths.Begin, await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_provider_without_an_end_session_address_signs_the_person_out_here_only()
    {
        await using var w = await World.CreateAsync(tuneProvider: p => p.NoEndSession = true);
        var outcome = await w.SignInAsync("sub-o", "member", sid: "sid-out");
        var form = await w.Db.ScalarAsync<string>("select form_token from sessions where oidc_sid = 'sid-out'");
        var out1 = await w.Http.SendAsync(w.Kit.Post("/sign-out", new TestPerson(Guid.Empty, outcome.Session!, form), form, []), TestContext.Current.CancellationToken);
        Assert.Equal("/sign-in", await World.TargetAsync(out1));
        Assert.False(await w.AliveAsync(outcome.Session!));
    }

    // ---- back-channel logout ----

    private static async Task<(HttpStatusCode Status, string Body)> BackChannelAsync(World w, string? token)
    {
        var r = await w.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, OidcPaths.BackChannelLogout)
        { Content = new FormUrlEncodedContent(token is null ? [] : [new KeyValuePair<string, string>("logout_token", token)]) }, TestContext.Current.CancellationToken);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_logout_token_that_is_not_exactly_right_ends_nothing_and_answers_400_invalid_request()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", sid: "sid-a");
        var bad = new (string Name, string? Token)[]
        {
            ("no token", null),
            ("not a token", "x.y.z"),
            ("issuer", w.Provider.LogoutToken("sid-a", tamper: c => c["iss"] = "https://other.example")),
            ("audience", w.Provider.LogoutToken("sid-a", tamper: c => c["aud"] = "someone-else")),
            ("another key", w.Provider.LogoutToken("sid-a", credentials: w.Provider.Other())),
            ("HS256", w.Provider.LogoutToken("sid-a", credentials: w.Provider.Hs256())),
            ("expired", w.Provider.LogoutToken("sid-a", tamper: c => c["exp"] = TestOidcProvider.Now() - 3600)),
            ("issued too long ago", w.Provider.LogoutToken("sid-a", tamper: c => c["iat"] = TestOidcProvider.Now() - 400)),
            ("issued in the future", w.Provider.LogoutToken("sid-a", tamper: c => c["iat"] = TestOidcProvider.Now() + 3600)),
            ("no iat", w.Provider.LogoutToken("sid-a", tamper: c => c.Remove("iat"))),
            ("no event", w.Provider.LogoutToken("sid-a", tamper: c => c.Remove("events"))),
            ("another event", w.Provider.LogoutToken("sid-a", tamper: c => c["events"] = new Dictionary<string, object> { ["http://example.com/other"] = new Dictionary<string, object>() })),
            ("event is no object", w.Provider.LogoutToken("sid-a", tamper: c => c["events"] = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = 1 })),
            ("a nonce", w.Provider.LogoutToken("sid-a", tamper: c => c["nonce"] = "n")),
            ("neither sub nor sid", w.Provider.LogoutToken(null)),
            ("no jti", w.Provider.LogoutToken("sid-a", tamper: c => c.Remove("jti"))),
            ("another type", w.Provider.LogoutToken("sid-a", typ: "JWT")),
            ("a tool statement", w.Provider.LogoutToken("sid-a", typ: "tool+jwt")),
            ("none", w.Provider.Sign(new Dictionary<string, object> { ["iss"] = w.Provider.Issuer, ["aud"] = TestOidcProvider.ClientId, ["iat"] = TestOidcProvider.Now(), ["jti"] = "j-none", ["sid"] = "sid-a",
                ["events"] = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = new Dictionary<string, object>() } }, null, "logout+jwt")),
        };
        foreach (var (name, token) in bad)
        {
            var (status, body) = await BackChannelAsync(w, token);
            Assert.True(status == HttpStatusCode.BadRequest, name + ": " + status);
            Assert.Equal("{\"error\":\"invalid_request\"}", body);
            Assert.True(await w.AliveAsync(anna.Session!), name);
        }
        // an ID token of the same provider is no logout token (it has a nonce and no event)
        Assert.Equal(HttpStatusCode.BadRequest, (await BackChannelAsync(w, w.Provider.LastIdToken)).Status);
        Assert.True(await w.AliveAsync(anna.Session!));
    }

    [Fact]
    public async Task A_failure_after_the_token_was_noted_leaves_its_jti_unused_so_the_providers_retry_ends_the_sessions()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member", sid: "sid-a");
        var accounts = w.Kit.App.Services.GetRequiredService<OidcAccounts>();
        var flows = w.Kit.App.Services.GetRequiredService<OidcFlowStore>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.EndSessionsAsync(w.Provider.Issuer, "sid-a", null, async (conn, tx) =>
        {
            Assert.True(await flows.RememberLogoutAsync(conn, tx, "j-retry", DateTimeOffset.UtcNow.AddMinutes(2), TestContext.Current.CancellationToken));
            throw new InvalidOperationException("the database fell over after the jti was noted");
        }, TestContext.Current.CancellationToken));
        Assert.Equal(0, await w.CountAsync("select count(*) from oidc_logout_tokens"));          // rolled back with the rest
        Assert.True(await w.AliveAsync(anna.Session!));
        var retry = await BackChannelAsync(w, w.Provider.LogoutToken("sid-a", jti: "j-retry"));
        Assert.Equal(HttpStatusCode.OK, retry.Status);
        Assert.False(await w.AliveAsync(anna.Session!));
        Assert.Equal(1, await w.CountAsync("select count(*) from oidc_logout_tokens"));
    }

    [Fact]
    public async Task A_person_of_the_outside_sign_in_cannot_be_deleted_because_the_provider_owns_them_and_can_be_blocked_instead()
    {
        await using var w = await World.CreateAsync();
        var anna = await w.SignInAsync("sub-anna", "member");
        Assert.NotNull(anna.Session);
        var users = w.Kit.App.Services.GetRequiredService<UserStore>();
        var id = (await users.FindByOidcAsync(w.Provider.Issuer, "sub-anna", TestContext.Current.CancellationToken))!.Id;
        var people = w.Kit.App.Services.GetRequiredService<PeopleService>();
        var data = w.Kit.App.Services.GetRequiredService<DataSources>();
        var access = w.Kit.App.Services.GetRequiredService<SessionAccess>();
        Caller admin;
        await using (var sql = new SqlScope(data.Read)) admin = (await access.ReadAsync(sql, w.Admin.Token, renew: false, TestContext.Current.CancellationToken)).Caller!;
        var refused = await people.DeleteAsync(admin, id, "192.0.2.1", TestContext.Current.CancellationToken);
        Assert.Equal("people.outside_delete", refused.Error!.Code);
        Assert.Equal(1, await w.CountAsync("select count(*) from users where oidc_sub = 'sub-anna'"));
        // the page offers Block and no Delete for them, and still Delete for a local person
        var (_, page) = await w.Kit.VisitAsync($"/people/{id}", w.Admin.Who);
        Assert.Contains($"/people/{id}/block", page);
        Assert.DoesNotContain($"/people/{id}/delete", page);
        var (_, own) = await w.Kit.VisitAsync($"/people/{admin.UserId}", w.Admin.Who);
        Assert.DoesNotContain("/delete", own);                                                     // yourself: never
        // blocking works, ends their sessions, and can be undone
        var actor = new SessionIdentity(admin.UserId, admin.Name, [Roles.Admin], "", null, Guid.Empty);
        Assert.True((await people.SetBlockedAsync(actor, id, true, "192.0.2.1", TestContext.Current.CancellationToken)).Ok);
        Assert.False(await w.AliveAsync(anna.Session!));
        Assert.Null((await w.SignInAsync("sub-anna", "member")).Session);
        Assert.True((await people.SetBlockedAsync(actor, id, false, "192.0.2.1", TestContext.Current.CancellationToken)).Ok);
        Assert.NotNull((await w.SignInAsync("sub-anna", "member")).Session);
    }

    [Fact]
    public async Task A_right_logout_token_ends_the_sessions_it_names_works_once_and_a_replayed_jti_is_refused()
    {
        await using var w = await World.CreateAsync();
        var a1 = await w.SignInAsync("sub-anna", "member", sid: "sid-a1");
        var a2 = await w.SignInAsync("sub-anna", "member", sid: "sid-a2");
        var bob = await w.SignInAsync("sub-bob", "member", sid: "sid-b");
        // by sid: only that session
        var token = w.Provider.LogoutToken("sid-a1", jti: "jti-1");
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, token)).Status);
        Assert.False(await w.AliveAsync(a1.Session!));
        Assert.True(await w.AliveAsync(a2.Session!)); Assert.True(await w.AliveAsync(bob.Session!));
        // the same token again: seen before, refused, ends nothing more
        var a3 = await w.SignInAsync("sub-anna", "member", sid: "sid-a1");              // a new session that happens to carry the same sid
        Assert.Equal(HttpStatusCode.BadRequest, (await BackChannelAsync(w, token)).Status);
        Assert.True(await w.AliveAsync(a3.Session!));
        Assert.Equal(1, await w.CountAsync("select count(*) from oidc_logout_tokens"));
        // a sid of another person together with a sub ends nothing
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, w.Provider.LogoutToken("sid-b", "sub-anna"))).Status);
        Assert.True(await w.AliveAsync(bob.Session!)); Assert.True(await w.AliveAsync(a2.Session!));
        // by sub alone: every session of that person, the type may be absent
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, w.Provider.LogoutToken(null, "sub-anna", typ: null))).Status);
        Assert.False(await w.AliveAsync(a2.Session!)); Assert.False(await w.AliveAsync(a3.Session!));
        Assert.True(await w.AliveAsync(bob.Session!));
        // an issuer with a trailing slash is the same issuer, and a token without an exp is as good as the spec allows
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, w.Provider.LogoutToken("sid-b", tamper: c => { c["iss"] = w.Provider.Issuer + "/"; c.Remove("exp"); }))).Status);
        Assert.False(await w.AliveAsync(bob.Session!));
        // the replay table is cleaned up: an entry whose token could no longer be accepted goes at the next one
        await w.Db.ExecAsync("update oidc_logout_tokens set expires_at = now() - interval '1 minute'");
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, w.Provider.LogoutToken("sid-none"))).Status);
        Assert.Equal(1, await w.CountAsync("select count(*) from oidc_logout_tokens"));
        // a hub's person is never touched by a logout token of the provider
        await w.Db.ExecAsync("update users set hub_sub = 'sub-anna' where id = $1", w.Admin.Id);
        Assert.Equal(HttpStatusCode.OK, (await BackChannelAsync(w, w.Provider.LogoutToken(null, "sub-anna"))).Status);
        Assert.True(await w.AliveAsync(w.Admin.Token));
    }

    // ---- the sign-in page ----

    [Fact]
    public async Task Without_a_hub_link_the_sign_in_page_goes_straight_to_the_provider_once_and_shows_the_own_form_for_local_1_a_failed_flow_and_a_sign_out()
    {
        await using var w = await World.CreateAsync();
        var first = await w.SendAsync(w.Browser("/sign-in?next=%2Fitems"));
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        var location = first.Headers.Location!.OriginalString;
        Assert.StartsWith(w.Provider.Issuer + "/authorize?", location);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query);
        Assert.Null(q["prompt"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.NotNull(World.FlowOf(first));
        var (guard, header) = StartAppKit.SetCookie(first, Auto);
        Assert.False(string.IsNullOrEmpty(guard));
        Assert.Contains("max-age=120", header!, StringComparison.OrdinalIgnoreCase);
        // the way back leads on to where the person wanted
        var done = await w.CallbackAsync(w.Provider.Authorize(location, "sub-anna", "member"), World.FlowOf(first));
        Assert.Equal("/items", done.Where);
        Assert.NotNull(done.Session);

        // inside two minutes the page is shown: no loop
        var again = await w.SendAsync(w.Browser("/sign-in?next=%2Fitems", cookie: Auto + "=" + guard));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var html = await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Sign in with Test Provider", StartAppKit.Plain(html));
        Assert.Contains("name=\"user\"", html);                                            // the own form is there too
        Assert.Contains($"action=\"{OidcPaths.Begin}\"", html);
        Assert.Contains("name=\"next\" value=\"/items\"", html);
        // ?local=1, a failed flow, a sign-out here, a prefetch, a post, a frame of another site and a person who is signed in never start the provider
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(w.Browser("/sign-in?local=1"))).StatusCode);
        var failed = await w.SendAsync(w.Browser("/sign-in?oidc_error=oidc.denied"));
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("The sign-in was refused.", StartAppKit.Plain(await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
        // a code that has no text is no failed flow: the page goes on as it does for any visit (and the guard cookie stops a loop)
        Assert.Equal(HttpStatusCode.Found, (await w.SendAsync(w.Browser("/sign-in?oidc_error=made.up"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(w.Browser("/sign-in", cookie: "startapp_signedout=1"))).StatusCode);
        var prefetch = w.Browser("/sign-in"); prefetch.Headers.Add("Sec-Purpose", "prefetch");
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(prefetch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(w.Kit.Get("/sign-in"))).StatusCode);                                 // no Fetch Metadata: not a page load of a browser
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(w.Browser("/sign-in", "iframe", "cross-site"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SendAsync(w.Browser("/sign-in", cookie: StartAppKit.Cookie + "=" + done.Session))).StatusCode);
        // the button itself clears the sign-out marker and begins a flow
        var button = await w.Http.SendAsync(w.Kit.Post(OidcPaths.Begin, null, null, [], extra: ("Cookie", "startapp_signedout=1")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, button.StatusCode);
        Assert.Contains("startapp_signedout=;", string.Join("|", button.Headers.GetValues("Set-Cookie")));
    }

    [Fact]
    public async Task The_button_says_the_name_of_the_provider_or_the_host_of_the_issuer_and_without_a_provider_the_page_has_no_trace_of_it()
    {
        await using var named = await World.CreateAsync();
        Assert.Contains("Sign in with Test Provider", StartAppKit.Plain((await named.Kit.VisitAsync("/sign-in?local=1", null)).Html));
        Assert.Contains("Mit Test Provider anmelden", StartAppKit.Plain((await named.Kit.VisitAsync("/sign-in?local=1", null, "de")).Html));
        await using var unnamed = await World.CreateAsync(configure: (b, p) =>
        {
            b.Configuration["OIDC_AUTHORITY"] = p.Issuer; b.Configuration["OIDC_CLIENT_ID"] = TestOidcProvider.ClientId; b.Configuration["OIDC_CLIENT_SECRET"] = TestOidcProvider.Secret;
        });
        Assert.Contains("Sign in with 127.0.0.1", StartAppKit.Plain((await unnamed.Kit.VisitAsync("/sign-in?local=1", null)).Html));

        await using var none = await World.CreateAsync(off: true);
        var (response, html) = await none.Kit.VisitAsync("/sign-in", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);                                   // nothing named: the page is the own form, as before
        Assert.DoesNotContain(OidcPaths.Begin, html);
        Assert.Equal(HttpStatusCode.OK, (await none.SendAsync(none.Browser("/sign-in"))).StatusCode);
        // and the doors answer without a provider: a flow cannot begin, a callback signs nobody in, a logout token ends nothing
        var begin = await none.BeginAsync();
        Assert.Equal("/sign-in?oidc_error=oidc.off", await World.TargetAsync(begin));
        Assert.Equal(HttpStatusCode.BadRequest, (await BackChannelAsync(none, none.Provider.LogoutToken("sid-a"))).Status);
        Assert.Equal("/sign-in?oidc_error=oidc.off", (await none.CallbackAsync("http://localhost" + OidcPaths.Callback + "?code=x&state=y", null)).Where);
    }

    [Fact]
    public async Task Without_a_hub_link_no_page_a_person_sees_names_JulOS_or_the_hub_whether_an_outside_provider_is_set_or_not()
    {
        foreach (var off in new[] { true, false })
        {
            await using var w = await World.CreateAsync(off: off);
            var person = w.Admin.Who;
            foreach (var path in new[] { "/sign-in?local=1", "/sign-in/code", "/account", "/settings", "/people", "/settings/installation", "/settings/connect", "/settings/connections" })
            {
                var (response, html) = await w.Kit.VisitAsync(path, path.StartsWith("/sign-in") ? null : person);
                if (response.StatusCode != HttpStatusCode.OK) continue;
                var text = Regex.Replace(StartAppKit.Plain(html), @"https?://\S+", "");          // the return addresses to enter at a centre are paths the centre knows, no text of the page
                Assert.DoesNotContain("julos", html, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("hub", text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ---- the environment ----

    private static IConfiguration Env(params (string Key, string Value)[] values) => new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void The_configuration_is_read_from_OIDC_names_first_then_the_platform_names_and_empty_or_partly_empty_means_off()
    {
        Assert.False(OidcConfig.From(Env()).Active);
        Assert.False(OidcConfig.From(Env(("OIDC_AUTHORITY", ""), ("OIDC_CLIENT_ID", " "), ("MATIDENTITY_AUTHORITY", ""))).Active);
        Assert.Same(OidcConfig.Off, OidcConfig.From(Env()));
        var own = OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com/realms/a/"), ("OIDC_INTERNAL_URL", "http://idp.internal.example.com:8080/realms/a"), ("OIDC_CLIENT_ID", "app"), ("OIDC_CLIENT_SECRET", "s3cret-value"), ("OIDC_NAME", "Our ID")));
        Assert.True(own.Active);
        Assert.Equal("https://id.example.com/realms/a", own.Authority);                         // one form, no trailing slash
        Assert.Equal("http://idp.internal.example.com:8080/realms/a", own.Internal);
        Assert.Equal("Our ID", own.DisplayName);
        Assert.Equal("id.example.com", OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com"), ("OIDC_CLIENT_ID", "app"), ("OIDC_CLIENT_SECRET", "x"))).DisplayName);
        Assert.Equal("https://id.example.com", OidcConfig.From(Env(("OIDC_AUTHORITY", "https://id.example.com"), ("OIDC_CLIENT_ID", "app"), ("OIDC_CLIENT_SECRET", "x"))).Internal);   // no internal address: the authority
        // the platform's names count when the OIDC_* set is empty, and never mixed into a set that has something
        var platform = OidcConfig.From(Env(("MATIDENTITY_AUTHORITY", "https://p.example.com"), ("MATIDENTITY_INTERNAL_URL", "http://p.internal.example.com:8080"), ("MATIDENTITY_CLIENT_ID", "pa"), ("MATIDENTITY_CLIENT_SECRET", "ps"), ("OIDC_NAME", "Platform ID")));
        Assert.Equal(("https://p.example.com", "http://p.internal.example.com:8080", "pa", "ps", "Platform ID"), (platform.Authority, platform.InternalUrl, platform.ClientId, platform.ClientSecret, platform.Name));
        var wins = OidcConfig.From(Env(("OIDC_AUTHORITY", "https://o.example.com"), ("OIDC_CLIENT_ID", "oa"), ("OIDC_CLIENT_SECRET", "os"), ("MATIDENTITY_AUTHORITY", "https://p.example.com"), ("MATIDENTITY_CLIENT_ID", "pa"), ("MATIDENTITY_CLIENT_SECRET", "ps")));
        Assert.Equal("oa", wins.ClientId);
        Assert.False(OidcConfig.From(Env(("OIDC_AUTHORITY", "https://o.example.com"), ("MATIDENTITY_AUTHORITY", "https://p.example.com"), ("MATIDENTITY_CLIENT_ID", "pa"), ("MATIDENTITY_CLIENT_SECRET", "ps"))).Active);     // partly there: off, and the other set is not borrowed from
        // an address that cannot be one stops the start: a typo must not look like "off"
        foreach (var bad in new[] { "id.example.com", "ftp://id.example.com", "http://id.example.com", "https://" + "user:secret@id.example.com", "https://id.example.com/?x=1", "https://id.example.com/#f" })
            Assert.Throws<InvalidOperationException>(() => OidcConfig.From(Env(("OIDC_AUTHORITY", bad), ("OIDC_CLIENT_ID", "app"), ("OIDC_CLIENT_SECRET", "x"))));
        Assert.True(OidcConfig.From(Env(("OIDC_AUTHORITY", "http://localhost:8080/realm"), ("OIDC_CLIENT_ID", "app"), ("OIDC_CLIENT_SECRET", "x"))).Active);       // http only for this machine
    }

    [Fact]
    public void An_address_of_the_provider_is_moved_between_the_public_and_the_internal_one_only_where_it_begins_with_the_other()
    {
        Assert.Equal("http://idp.internal.example.com:8080/realm/token", OidcDirectory.Swap("https://id.example.com/realm/token", "https://id.example.com", "http://idp.internal.example.com:8080"));
        Assert.Equal("https://id.example.com/realm/auth?x=1", OidcDirectory.Swap("http://idp.internal.example.com:8080/realm/auth?x=1", "http://idp.internal.example.com:8080", "https://id.example.com"));
        Assert.Equal("https://id.example.com.evil.example/token", OidcDirectory.Swap("https://id.example.com.evil.example/token", "https://id.example.com", "http://idp.internal.example.com:8080"));       // a longer name is not the same name
        Assert.Equal("https://other.example/token", OidcDirectory.Swap("https://other.example/token", "https://id.example.com", "http://idp.internal.example.com:8080"));
        Assert.Equal("https://id.example.com/token", OidcDirectory.Swap("https://id.example.com/token", "https://id.example.com", "https://id.example.com"));
    }
}
