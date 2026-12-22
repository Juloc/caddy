using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The pure rules of connect (CONTRACT-03): what is checked of a request, the canonical form of an address, the code, the key and the verifier. No database.
/// </summary>
public class ConnectRulesTests
{
    private const string At = "@";            // written apart so that no address-like text stands in the file (SEC-06)

    private static readonly ConnectScope[] Declared = [new("demo.read", "t")];
    private const string State = "0123456789abcdefghijkl";
    private static readonly string Challenge = ConnectRules.S256("v".PadRight(43, 'v'));

    private static (ConnectRequest? Request, string? Error) Check(string? ret, string? want = "demo.read", string? state = State, string? challenge = null, string? method = "S256", string? app = "Calendar") =>
        ConnectRules.Check(app, ret, want, state, challenge ?? Challenge, method, Declared);

    [Fact]
    public void The_id_an_app_gives_for_the_hub_is_a_plain_id_and_only_a_claim()
    {
        Assert.Equal("ai", ConnectRules.Check("Calendar", "https://app.example/back", "demo.read", State, Challenge, "S256", Declared, "ai").Request!.ClientId);
        Assert.Null(ConnectRules.Check("Calendar", "https://app.example/back", "demo.read", State, Challenge, "S256", Declared).Request!.ClientId);          // optional
        foreach (var bad in new[] { "", "AI", "-ai", "ai-", "a--b", "my_app", "a.b", "a b", "ai/../x", "a@b", new string('a', 65), "ä" })
            Assert.NotNull(ConnectRules.Check("Calendar", "https://app.example/back", "demo.read", State, Challenge, "S256", Declared, bad).Error);
        Assert.NotNull(ConnectRules.Check("Calendar", "https://app.example/back", "demo.read", State, Challenge, "S256", Declared, "ai").Request);
        foreach (var good in new[] { "ai", "my-app-2", "1app", "docker-app", new string('a', 64) }) Assert.True(ConnectRules.ClientIdOk(good), good);
        var request = ConnectRules.Check("Calendar", "https://app.example/back", "demo.read", State, Challenge, "S256", Declared, "ai").Request!;
        Assert.True(ConnectRules.IsConsistent(request, Declared));
        Assert.False(ConnectRules.IsConsistent(request with { ClientId = "Bad Id" }, Declared));
    }

    [Fact]
    public void S256_is_the_one_of_RFC_7636_and_a_verifier_that_is_not_the_one_never_matches()
    {
        // the example of RFC 7636, appendix B
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.Equal(challenge, ConnectRules.S256(verifier));
        Assert.True(ConnectRules.VerifierMatches(verifier, challenge));
        Assert.False(ConnectRules.VerifierMatches(verifier + "x", challenge));
        Assert.False(ConnectRules.VerifierMatches(null, challenge));
        Assert.False(ConnectRules.VerifierMatches("short", ConnectRules.S256("short")));                  // the shape is checked as well: 22 to 128 characters of the unreserved set
        Assert.False(ConnectRules.VerifierMatches(new string('a', 129), ConnectRules.S256(new string('a', 129))));
        Assert.False(ConnectRules.VerifierMatches("a b" + new string('a', 30), ConnectRules.S256("a b" + new string('a', 30))));
        // only S256 is accepted at the start, and the challenge must have the shape of one
        Assert.Null(Check("https://app.example/back", method: "plain").Request);
        Assert.Null(Check("https://app.example/back", method: null).Request);
        Assert.Null(Check("https://app.example/back", challenge: "plain-verifier-as-challenge").Request);
        Assert.NotNull(Check("https://app.example/back").Request);
    }

    [Fact]
    public void A_code_and_a_key_are_256_random_bits_and_only_their_hash_is_for_keeping()
    {
        var codes = Enumerable.Range(0, 50).Select(_ => ConnectRules.NewCode()).ToArray();
        Assert.Equal(50, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Equal(43, c.Length));                       // 32 bytes in base64url
        Assert.All(codes, c => Assert.Matches("^[A-Za-z0-9_-]+$", c));
        var key = ConnectRules.NewKey();
        Assert.StartsWith(ConnectRules.KeyPrefix, key);
        Assert.Equal(ConnectRules.KeyPrefix.Length + 43, key.Length);
        Assert.Equal(64, ConnectRules.Hash(key).Length);
        Assert.NotEqual(key, ConnectRules.Hash(key));
        Assert.Equal(ConnectRules.Hash(key), ConnectRules.Hash(key));
        Assert.Equal(TimeSpan.FromSeconds(60), ConnectRules.CodeLifetime);
    }

    [Fact]
    public void A_return_address_is_https_without_fragment_or_user_and_http_only_for_this_machine_and_is_shown_as_punycode()
    {
        foreach (var good in new[] { "https://app.example/connect/return", "https://app.example:8443/a?b=c", "http://localhost/back", "http://localhost:5000/back", "http://127.0.0.1:5000/back", "http://[::1]:5000/back" })
            Assert.True(Check(good).Request is not null, good);
        foreach (var bad in new[]
        {
            "http://app.example/back", "http://" + "192.0.2.5/back", "http://localhost.example/back", "http://" + "foo.localhost/back",       // http for another host than this machine
            "https://app.example/back#frag", "https://app.example/back#", "https://" + "user:pass" + At + "app.example/back", "https://" + "user" + At + "app.example/back",
            "javascript:alert(1)", "ftp://app.example/", "//app.example/back", "/back", "app.example/back", "", " ",
            "https://app.example/back with space", "https://app.example\\" + At + "evil.example/back", "https://*.example/back", "https://app.example/\u0001",
            "https://app.example/" + new string('a', 300),
        })
            Assert.True(Check(bad).Request is null, bad);
        Assert.Null(Check(null).Request);
        // a look-alike letter stands as xn--... and never equals the Latin one; the one form is what is shown, stored, compared and gone to
        var latin = Check("https://app.example/back").Request!;
        var cyrillic = Check("https://аpp.example/back").Request!;              // a Cyrillic "a"
        Assert.Equal("https://app.example", latin.Origin);
        Assert.StartsWith("https://" + "xn--", cyrillic.Origin);
        Assert.NotEqual(latin.Origin, cyrillic.Origin);
        Assert.Equal("https://" + "xn--bcher-kva.example", Check("https://" + "bücher.example/x").Request!.Origin);
        Assert.Equal("https://app.example/back?x=1", Check("HTTPS://APP.Example:443/back?x=1").Request!.Return);
        Assert.Equal("/back?x=1", ConnectRules.ReturnPath("https://app.example/back?x=1"));
    }

    [Fact]
    public void The_state_the_challenge_the_name_and_the_scopes_are_checked_and_unknown_scopes_are_passed_over()
    {
        foreach (var bad in new[] { null, "", "short", new string('a', 21), new string('a', 129), "0123456789abcdefghijk!", "0123456789abcdef ghijkl", "0123456789abcdefghijk\n" })
            Assert.Null(Check("https://app.example/back", state: bad).Request);
        foreach (var good in new[] { new string('a', 22), new string('a', 128), "abc+def/ghi=jkl_mno-pqr~stu.vwx" })
            Assert.NotNull(Check("https://app.example/back", state: good).Request);           // base64 and base64url
        Assert.Null(Check("https://app.example/back", app: new string('n', 61)).Request);
        Assert.Null(Check("https://app.example/back", app: "bad\nname").Request);
        Assert.Null(Check("https://app.example/back", app: "   ").Request!.GivenName);        // no name: the host stands in
        Assert.Equal("app.example", Check("https://app.example/back", app: null).Request!.Name);
        // want: at least one scope the app declared; the others are passed over (the asker may know more than this app)
        Assert.Null(Check("https://app.example/back", want: null).Request);
        Assert.Null(Check("https://app.example/back", want: "other").Request);
        Assert.Equal(["demo.read"], Check("https://app.example/back", want: "other, demo.read,demo.read,notify").Request!.Want);
    }

    [Fact]
    public void A_name_cannot_hide_or_reorder_text_and_an_address_a_browser_would_reject_is_refused()
    {
        // the name: plain letters of any script are fine, format characters (RTL override, zero-width space), line and paragraph separators and control characters are not
        foreach (var good in new[] { "Calendar", "Kalender f\u00fcr alle", "\u65e5\u672c\u8a9e", "caf\u00e9 app" })
            Assert.NotNull(Check("https://app.example/back", app: good).Request);
        foreach (var bad in new[] { "Cal\u202eendar", "Cal\u200bendar", "Cal\u200fendar", "Cal\u2066endar", "Cal\u2028endar", "Cal\u2029endar", "Cal\u0007endar", "Cal\ufeffendar" })
            Assert.Null(Check("https://app.example/back", app: bad).Request);
        // hosts: a final dot is another origin of the same server, a zone id and a name of digits and dots that is no IPv4 address are no address a browser opens
        foreach (var bad in new[] { "https://" + "app.example./back", "http://" + "localhost./back", "https://[::1%25eth0]/back", "http://[::1%25eth0]:5000/back", "https://" + "1.2.3.4.5/back", "https://" + "999." + "1.1.1/back", "https://" + "1.2.3.4.5.6.7/back" })
            Assert.True(Check(bad).Request is null, bad);
        foreach (var good in new[] { "https://app.example/back", "https://app.example:8443/back", "http://127.0.0.1:5000/back", "http://[::1]:5000/back", "http://localhost:5000/back" })
            Assert.True(Check(good).Request is not null, good);
    }

    [Fact]
    public void The_return_address_that_is_shown_is_short_enough_to_be_allowed_and_a_request_must_be_exactly_what_check_makes_of_it()
    {
        // non-ASCII is percent-encoded in the canonical form, which is what is stored and checked again at Allow: a page that shows must also grant, so a canonical form over the limit is refused at the start
        var accented = "https://app.example/" + string.Concat(Enumerable.Repeat("\u00e9", 100));
        Assert.True(accented.Length < 300);
        Assert.Null(Check(accented).Request);
        var edge = "https://app.example/" + new string('a', 300 - "https://app.example/".Length);
        var request = Check(edge).Request!;
        Assert.Equal(300, request.Return.Length);
        Assert.True(ConnectRules.IsConsistent(request, Declared));
        // the origin and the return belong together, the return is canonical, the state, challenge and want are the ones Check made
        Assert.False(ConnectRules.IsConsistent(request with { Origin = "https://other.example" }, Declared));
        Assert.False(ConnectRules.IsConsistent(request with { Return = "https://other.example/back" }, Declared));
        Assert.False(ConnectRules.IsConsistent(Check("https://app.example/back").Request! with { Return = "HTTPS://APP.example/back" }, Declared));
        Assert.False(ConnectRules.IsConsistent(request with { Want = ["demo.read", "other"] }, Declared));
        Assert.False(ConnectRules.IsConsistent(request with { State = "short" }, Declared));
        Assert.False(ConnectRules.IsConsistent(request with { GivenName = "  padded " }, Declared));
    }

    [Fact]
    public void The_public_origin_of_this_app_must_be_https_unless_the_host_is_this_machine()
    {
        foreach (var good in new[] { "https://app.example", "https://app.example:8443", "http://localhost", "http://localhost:5000", "http://127.0.0.1:5000", "http://[::1]:5000" })
            Assert.Null(ConnectRules.IssProblem(good));
        foreach (var bad in new[] { "http://app.example", "http://" + "192.0.2.5", "http://app.example:80", "ftp://app.example", "https://app.example/path", "https://APP.example", "app.example", "", null })
            Assert.NotNull(ConnectRules.IssProblem(bad));
    }

    // ---- the extras of the request (decision 405) ----

    private static readonly ConnectOptions WithSignin = new() { Scopes = Declared, Extras = ConnectExtra.Signin };

    private static (ConnectRequest? Request, string? Error) CheckWith(ConnectOptions options, string ret, params (string Name, string? Value)[] extras) =>
        ConnectRules.CheckRequest(options, name => name switch
        {
            "app" => "Hub app",
            "return" => ret,
            "want" => "demo.read",
            "state" => State,
            "code_challenge" => Challenge,
            "code_challenge_method" => "S256",
            _ => extras.FirstOrDefault(e => e.Name == name).Value,
        });

    [Fact]
    public void An_extra_address_is_checked_like_the_return_address_and_must_have_its_origin()
    {
        const string ret = "https://app.example/connect/back";
        var ok = CheckWith(WithSignin, ret, ("signin_redirect", "https://app.example/oidc/callback"), ("signin_post_logout", "HTTPS://APP.Example:443/bye?x=1"), ("signin_backchannel_logout", "https://app.example/oidc/logout"), ("signin_roles", "admin, member")).Request!;
        Assert.Equal("https://app.example/oidc/callback", ok.ExtraValues["signin_redirect"]);
        Assert.Equal("https://app.example/bye?x=1", ok.ExtraValues["signin_post_logout"]);          // the one canonical form
        Assert.Equal("admin,member", ok.ExtraValues["signin_roles"]);
        Assert.True(ConnectRules.IsConsistent(ok, WithSignin));
        // this machine: http to localhost with a return on the same origin
        Assert.NotNull(CheckWith(WithSignin, "http://localhost:5000/back", ("signin_redirect", "http://localhost:5000/cb")).Request);
        foreach (var bad in new[]
        {
            "https://evil.example/cb", "https://app.example:8443/cb", "http://app.example/cb", "https://sub.app.example/cb",           // another origin, another port, another scheme, another host
            "https://app.example/cb#frag", "https://" + "user" + At + "app.example/cb", "//app.example/cb", "/cb", "javascript:alert(1)", "https://app.example/cb\\x", "https://*.app.example/cb", "https://app.example/" + new string('a', 300),
            "https://аpp.example/cb",              // a look-alike letter is another origin
        })
        {
            var result = CheckWith(WithSignin, ret, ("signin_redirect", bad));
            Assert.Null(result.Request);
            Assert.StartsWith("signin_redirect:", result.Error);
        }
        // http only for this machine, also for the extra: a return on plain http to a name is refused already, an extra cannot make it right
        Assert.Null(CheckWith(WithSignin, "http://app.example/back", ("signin_redirect", "http://app.example/cb")).Request);
        // empty is "not given"; a parameter that is not declared is never read
        Assert.Empty(CheckWith(WithSignin, ret, ("signin_redirect", ""), ("signin_roles", "  "), ("other", "https://evil.example/")).Request!.ExtraValues);
        Assert.Empty(CheckWith(new ConnectOptions { Scopes = Declared }, ret, ("signin_redirect", "https://evil.example/cb"), ("signin_roles", "BAD ROLE")).Request!.ExtraValues);          // nothing declared: as before
    }

    [Fact]
    public void Extra_roles_are_a_comma_list_of_distinct_role_keys()
    {
        const string ret = "https://app.example/back";
        foreach (var good in new[] { "admin", "admin,member", " admin , member ", "a", "role_1,role-2", new string('a', 24) })
            Assert.NotNull(CheckWith(WithSignin, ret, ("signin_roles", good)).Request);
        foreach (var bad in new[] { "admin,", ",admin", "admin,,member", "Admin", "1admin", "ad min", "admin;member", "ad/min", new string('a', 25), "a,b,c,d,e,f,g,h,i", "admin,admin", "adm\u00ef", "admin\u0001" })
        {
            var result = CheckWith(WithSignin, ret, ("signin_roles", bad));
            Assert.Null(result.Request);
            Assert.StartsWith("signin_roles:", result.Error);
        }
    }

    [Fact]
    public void The_granters_own_check_of_the_extras_refuses_with_its_words_and_sees_the_scopes_and_the_checked_values()
    {
        IReadOnlyList<string>? sawWant = null;
        IReadOnlyDictionary<string, string>? sawExtras = null;
        var options = WithSignin with
        {
            CheckExtras = (want, extras) =>
            {
                sawWant = want; sawExtras = extras;
                return extras.ContainsKey("signin_redirect") ? null : "signin_redirect is needed.";
            },
        };
        var refused = CheckWith(options, "https://app.example/back", ("signin_roles", "admin"));
        Assert.Null(refused.Request);
        Assert.Equal("signin_redirect is needed.", refused.Error);
        var ok = CheckWith(options, "https://app.example/back", ("signin_redirect", "https://app.example/cb"), ("signin_roles", "admin")).Request!;
        Assert.Equal(["demo.read"], sawWant);
        Assert.Equal("https://app.example/cb", sawExtras!["signin_redirect"]);
        Assert.True(ConnectRules.IsConsistent(ok, options));
        Assert.False(ConnectRules.IsConsistent(ok with { Extras = new Dictionary<string, string> { ["signin_roles"] = "admin" } }, options));         // the check of the granter holds again at Allow
    }

    [Fact]
    public void A_request_that_comes_back_from_a_form_with_changed_extras_is_not_consistent()
    {
        var ok = CheckWith(WithSignin, "https://app.example/back", ("signin_redirect", "https://app.example/cb"), ("signin_roles", "admin")).Request!;
        Assert.True(ConnectRules.IsConsistent(ok, WithSignin));
        Assert.False(ConnectRules.IsConsistent(ok with { Extras = new Dictionary<string, string>(ok.ExtraValues) { ["signin_redirect"] = "https://evil.example/cb" } }, WithSignin));            // another origin
        Assert.False(ConnectRules.IsConsistent(ok with { Extras = new Dictionary<string, string>(ok.ExtraValues) { ["signin_redirect"] = "https://app.example/cb#x" } }, WithSignin));           // not canonical
        Assert.False(ConnectRules.IsConsistent(ok with { Extras = new Dictionary<string, string>(ok.ExtraValues) { ["undeclared"] = "x" } }, WithSignin));                                           // not declared
        Assert.False(ConnectRules.IsConsistent(ok with { Extras = new Dictionary<string, string>(ok.ExtraValues) { ["signin_roles"] = "Admin" } }, WithSignin));
        Assert.False(ConnectRules.IsConsistent(ok, new ConnectOptions { Scopes = Declared }));                                                                                                       // an app that declares none takes none
    }

    [Fact]
    public void Extras_that_cannot_be_used_stop_the_start()
    {
        new ConnectOptions { Scopes = Declared, Extras = ConnectExtra.Signin }.Check();
        foreach (var extras in new ConnectExtra[][]
        {
            [new("", ConnectExtraKind.Address, "t")], [new("Upper", ConnectExtraKind.Address, "t")], [new("has space", ConnectExtraKind.Address, "t")], [new("1x", ConnectExtraKind.Address, "t")], [new(new string('a', 41), ConnectExtraKind.Address, "t")],
            [new("return", ConnectExtraKind.Address, "t")], [new("state", ConnectExtraKind.Roles, "t")], [new("newkey", ConnectExtraKind.Roles, "t")], [new("ok", (ConnectExtraKind)9, "t")], [new("ok", ConnectExtraKind.Address, "")],
            [new("ok", ConnectExtraKind.Address, "t"), new("ok", ConnectExtraKind.Roles, "u")],
            [.. Enumerable.Range(0, 9).Select(i => new ConnectExtra("x" + i, ConnectExtraKind.Address, "t"))],
        })
            Assert.Throws<InvalidOperationException>(() => new ConnectOptions { Scopes = Declared, Extras = extras }.Check());
    }

    [Fact]
    public void Options_that_cannot_be_used_stop_the_start()
    {
        new ConnectOptions { Scopes = [new("demo.read", "t"), new("things.write", "t")] }.Check();
        foreach (var scopes in new ConnectScope[][] { [new("", "t")], [new("has space", "t")], [new("a,b", "t")], [new(new string('a', 41), "t")], [new("ok", "")], [new("ok", "t"), new("ok", "u")] })
            Assert.Throws<InvalidOperationException>(() => new ConnectOptions { Scopes = scopes }.Check());
        Assert.False(ConnectOptions.Off.Enabled);
    }
}

/// <summary>
/// Connect, the granting half (CONTRACT-03), against the start app on a real database: the consent page, the one-time code, the exchange, the unlink and the key a door of the app checks. Every claim of the rule has a test here: the checks of the request
/// (an unchecked return is never gone to), the bounce of a visit from another site, the form token and the "Really?" of the critical grant, the page that moves on instead of a 303 (the policy stays strict), the code (single use, 60 seconds, bound to its challenge,
/// its return address and the person, a replay with proof takes back what it made), the new key at a reconnect, the lock per address, and no secret in the history or the tables.
/// </summary>
public class ConnectTests
{
    private const string At = "@";            // written apart so that no address-like text stands in the file (SEC-06)
    private const string Return = "https://cal.example/connect/return";

    private sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce New()
        {
            var verifier = ConnectRules.Base64Url(RandomNumberGenerator.GetBytes(32));
            return new Pkce(verifier, ConnectRules.S256(verifier));
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required RealPerson Admin;

        public static ConnectOptions Two => new() { Scopes = [new("demo.read", "connect.scope.demo"), new("demo.write", "connect.scope.demo")] };

        public static async Task<World> CreateAsync(ConnectOptions? connect = null, Func<BaseAppOptions, BaseAppOptions>? options = null, Action<WebApplication>? map = null, IDeclaredScopes? declared = null)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => { var p = options is null ? o : options(o); return connect is null ? p : p with { Connect = connect }; }, map: map, configure: declared is null ? null : b => b.Services.AddSingleton(declared));
            return new World { Db = db, Kit = kit, Admin = await kit.AddRealPersonAsync("root", "admin") };
        }

        public TimeProvider Clock => Kit.Accounts.Clock;
        public ManualTime Time => Kit.Accounts.Clock;
        public static CancellationToken Ct => TestContext.Current.CancellationToken;

        public string Url(Pkce p, string ret = Return, string want = "demo.read", string? state = "state-of-the-asking-app-0001", string? app = "Calendar", string method = "S256", bool newKey = false)
        {
            var pairs = new List<string>();
            if (app is not null) pairs.Add("app=" + Uri.EscapeDataString(app));
            pairs.Add("return=" + Uri.EscapeDataString(ret));
            pairs.Add("want=" + Uri.EscapeDataString(want));
            if (state is not null) pairs.Add("state=" + Uri.EscapeDataString(state));
            pairs.Add("code_challenge=" + Uri.EscapeDataString(p.Challenge));
            pairs.Add("code_challenge_method=" + method);
            if (newKey) pairs.Add("newKey=1");
            return "/connect?" + string.Join('&', pairs);
        }

        public Task<(HttpResponseMessage Response, string Html)> OpenAsync(string url) => Kit.VisitAsync(url, Admin.Who);

        /// <summary>Allow, as the consent page's own form sends it: to its own address, with the button (it names the purpose, so it is the press of the step, decision 465) and the ticked scopes.</summary>
        public Task<(HttpResponseMessage Response, string Html)> AllowAsync(string url, params (string Name, string Value)[] fields) =>
            Kit.SendFormAsync(url, Admin.Who, [("do", "allow"), ("scope_demo.read", "1"), (StepUpRule.ButtonField, "connect.grant"), .. fields]);

        /// <summary>Allow as a form posts it that does not name the purpose (a script, a changed page): no press, so the page answers "Really?" and nothing is done.</summary>
        public Task<(HttpResponseMessage Response, string Html)> AllowUnpressedAsync(string url, params (string Name, string Value)[] fields) =>
            Kit.SendFormAsync(url, Admin.Who, [("do", "allow"), ("scope_demo.read", "1"), .. fields]);

        public Task<(HttpResponseMessage Response, string Html)> DenyAsync(string url) => Kit.SendFormAsync(url, Admin.Who, ("do", "deny"));

        /// <summary>The address a page that moves on goes to (the refresh of its head), as the browser reads it.</summary>
        public static Uri GoneOn(HttpResponseMessage response, string html)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var m = Regex.Match(html, "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");
            Assert.True(m.Success, "the answer does not move on: " + html);
            return new Uri(new Uri("http://localhost"), WebUtility.HtmlDecode(m.Groups[1].Value));
        }

        public static string Q(Uri uri, string name) => QueryHelpers.ParseQuery(uri.Query)[name].ToString();

        /// <summary>Allow and read the code out of where the person goes on to.</summary>
        public async Task<string> CodeAsync(string url, params (string Name, string Value)[] fields)
        {
            var (response, html) = await AllowAsync(url, fields);
            return Q(GoneOn(response, html), "code");
        }

        /// <summary>The exchange as the asking app's server sends it. <paramref name="keyKeep"/> is the marker (decision 369: "1" or 1 is valid, anything else is a mistake) and <paramref name="bearer"/> the key the app says it holds.</summary>
        public async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> ExchangeAsync(string? code, string verifier, string ret = Return, string? raw = null, object? keyKeep = null, string? bearer = null)
        {
            var fields = new Dictionary<string, object?> { ["code"] = code, ["code_verifier"] = verifier, ["return"] = ret };
            if (keyKeep is not null) fields["keyKeep"] = keyKeep;
            var json = raw ?? JsonSerializer.Serialize(fields);
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            var response = await Kit.Client.SendAsync(request, Ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response);
        }

        /// <summary>The install exchange as the app that is installed sends it: <c>{grant: "install", code, origin}</c>, or a raw body.</summary>
        public async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> InstallAsync(string? code, string? origin = "https://inst.example", string? raw = null, object? grant = null, string? bearer = null)
        {
            var fields = new Dictionary<string, object?> { ["grant"] = grant ?? "install", ["code"] = code, ["origin"] = origin };
            var json = raw ?? JsonSerializer.Serialize(fields);
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            var response = await Kit.Client.SendAsync(request, Ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response);
        }

        public static string ErrorCode(string body) => JsonDocument.Parse(body).RootElement.GetProperty("error").GetProperty("code").GetString()!;

        public async Task<HttpResponseMessage> UnlinkAsync(string? key)
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me");
            if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            return await Kit.Client.SendAsync(request, Ct);
        }

        /// <summary>The whole way: open, allow, exchange. The key the app got: it is there unless the app proved it holds the live key (<c>hold</c>, decision 369): then the key is kept, the answer says <c>keyKept</c> and the key is null.</summary>
        public async Task<(string Key, JsonElement Answer)> ConnectAsync(Pkce? pkce = null, string ret = Return, string? app = "Calendar", string want = "demo.read", bool newKey = false, string? hold = null, params (string Name, string Value)[] ticks)
        {
            pkce ??= Pkce.New();
            var url = Url(pkce, ret, want: want, app: app, newKey: newKey);
            var code = await CodeAsync(url, ticks);
            // hold: the key the asking app holds; it sends the marker and that key as Bearer (decision 369), else it sends neither
            var (status, body, _) = await ExchangeAsync(code, pkce.Verifier, ret, keyKeep: hold is null ? null : "1", bearer: hold);
            Assert.Equal(HttpStatusCode.OK, status);
            var answer = JsonDocument.Parse(body).RootElement.Clone();
            return (answer.TryGetProperty("key", out var key) ? key.GetString()! : null!, answer);
        }

        /// <summary>How many presses ran a step: the history line <c>stepup.confirmed</c> is written only when the pressed step was done (decision 465).</summary>
        public Task<long> PressesAsync() => Db.ScalarAsync<long>("select count(*) from account_audit where event = 'stepup.confirmed'");
        public Task<long> CodesAsync() => Db.ScalarAsync<long>("select count(*) from connect_codes");

        public async Task<string> HistoryAsync() =>
            string.Join('\n', await Db.Data.QueryAsync("select event || ' | ' || user_name || ' | ' || coalesce(detail, '') || ' | ' || coalesce(ip, '') from account_audit order by id", r => r.GetString(0), Ct));

        public async ValueTask DisposeAsync()
        {
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- not there without the option ----

    [Fact]
    public async Task An_app_that_does_not_offer_connect_maps_neither_the_page_nor_the_api()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await w.OpenAsync(w.Url(Pkce.New()))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync("/connect", w.Admin.Who, ("do", "allow"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.ExchangeAsync("x", "y")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.UnlinkAsync("cak_x")).StatusCode);
        var mapped = w.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText!).ToArray();
        Assert.DoesNotContain(mapped, p => p == "/connect" || p.StartsWith("/api/connect/", StringComparison.OrdinalIgnoreCase));
        var options = w.Kit.App.Services.GetRequiredService<BaseAppOptions>();
        Assert.Equal([.. RawDoors.All, .. RawDoors.Files(options.Files!)], RawDoors.Of(options));      // the base's doors and, as the start app offers files, theirs: connect adds none
        // the paths stay reserved: no own door may lie on them, offered or not
        Assert.Throws<InvalidOperationException>(() => ApiDoor.Validate([new ApiDoor("/api/connect", _ => ValueTask.FromResult(true), 10)], RawDoors.Reserved));
        // ... and with the option the two endpoints are mapped, and they are exactly the list of the raw doors
        await using var on = await World.CreateAsync(World.Two);
        var onMapped = on.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/connect/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["/api/connect/me", "/api/connect/token"], onMapped.Select(e => e.RoutePattern.RawText!).Order().ToArray());
        Assert.Equal(["DELETE /api/connect/me", "POST /api/connect/token"], RawDoors.Connect.Select(d => d.Method + " " + d.Path).Order().ToArray());
        Assert.Equal(DoorProof.Code, RawDoors.Connect.Single(d => d.Path == ConnectPaths.Token).Proof);
        Assert.Equal(DoorProof.Key, RawDoors.Connect.Single(d => d.Path == ConnectPaths.Me).Proof);
    }

    [Fact]
    public async Task A_text_of_a_scope_that_is_missing_stops_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Connect = new ConnectOptions { Scopes = [new("demo.read", "no.such.text")] } });
        });
    }

    // ---- the request is checked; a bad one is an error page here ----

    [Fact]
    public async Task A_request_that_is_not_valid_is_an_error_page_here_and_never_a_redirect_to_an_unchecked_return()
    {
        await using var w = await World.CreateAsync(World.Two);
        var p = Pkce.New();
        var bad = new[]
        {
            w.Url(p, ret: "http://cal.example/back"),                                   // http to another host
            w.Url(p, ret: "https://cal.example/back#frag"),
            w.Url(p, ret: "https://" + "user:pw" + At + "cal.example/back"),
            w.Url(p, ret: "javascript:alert(1)"),
            w.Url(p, ret: "//cal.example/back"),
            w.Url(p, state: "short"),
            w.Url(p, state: null),
            w.Url(p, want: "unknown"),
            w.Url(p, method: "plain"),
            w.Url(new Pkce("v", "not a challenge")),
            w.Url(p) + "&return=" + Uri.EscapeDataString("https://evil.example/back"),     // a value given twice counts as not given
            "/connect",
        };
        foreach (var url in bad)
        {
            var (response, html) = await w.OpenAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.DoesNotContain("http-equiv=\"refresh\"", html);
            Assert.Contains("The request of the app cannot be used. Nothing was sent to the app.", StartAppKit.Plain(html));
            // the same request posted (as a forged form would): the same error page, no code, no entry
            var posted = await w.Kit.SendFormAsync(url, w.Admin.Who, ("do", "allow"), ("scope_demo.read", "1"));
            Assert.Equal(HttpStatusCode.BadRequest, posted.Response.StatusCode);
            Assert.Null(posted.Response.Headers.Location);
            Assert.DoesNotContain("http-equiv=\"refresh\"", posted.Html);
            var denied = await w.Kit.SendFormAsync(url, w.Admin.Who, ("do", "deny"));
            Assert.Equal(HttpStatusCode.BadRequest, denied.Response.StatusCode);
            Assert.DoesNotContain("http-equiv=\"refresh\"", denied.Html);
        }
        Assert.Equal(0, await w.CodesAsync());
        Assert.DoesNotContain("connect.", await w.HistoryAsync());
        // plain http is fine for this machine only, and the page says what it was asked
        var local = await w.OpenAsync(w.Url(p, ret: "http://localhost:5000/back"));
        Assert.Equal(HttpStatusCode.OK, local.Response.StatusCode);
        Assert.Contains("http://localhost:5000", local.Html);
    }

    // ---- a visit from another site: one bounce, then sign-in ----

    [Fact]
    public async Task A_visit_from_another_site_is_bounced_once_to_the_same_address_so_a_signed_in_person_is_not_asked_again()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New());
        HttpRequestMessage Visit(string address, string? site, string? token = null)
        {
            var req = w.Kit.Get(address, token);
            if (site is not null) req.Headers.Add("Sec-Fetch-Site", site);
            return req;
        }
        // the cookie of the session is SameSite=Strict: a visit from another site carries none. The first answer is a page of ours that goes on to the same address, marked as bounced (no redirect, no script)
        foreach (var site in new string?[] { "cross-site", null })
        {
            var first = await w.Kit.Client.SendAsync(Visit(url, site), World.Ct);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Null(first.Headers.Location);
            var gone = World.GoneOn(first, await first.Content.ReadAsStringAsync(World.Ct));
            Assert.Equal("localhost", gone.Host);
            Assert.Equal(url + "&_bounced=1", gone.PathAndQuery);
            Assert.DoesNotContain("<script", await first.Content.ReadAsStringAsync(World.Ct));
        }
        // the second visit starts on our own site, so the cookie comes with it: the consent page, no sign-in
        var second = await w.Kit.Client.SendAsync(Visit(url + "&_bounced=1", "same-origin", w.Admin.Token), World.Ct);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains("class=\"connect-origin\">https://cal.example<", await second.Content.ReadAsStringAsync(World.Ct));
        // a person who really is not signed in: at most ONE bounce, then the sign-in page, and the way back has no mark
        var still = await w.Kit.Client.SendAsync(Visit(url + "&_bounced=1", "same-origin"), World.Ct);
        Assert.Equal(HttpStatusCode.SeeOther, still.StatusCode);
        Assert.Equal("/sign-in?next=" + Uri.EscapeDataString(url), StartAppKit.Location(still));
        var stillCross = await w.Kit.Client.SendAsync(Visit(url + "&_bounced=1", "cross-site"), World.Ct);
        Assert.Equal(HttpStatusCode.SeeOther, stillCross.StatusCode);                 // a marked visit is never bounced again, whatever it says
        // a visit the browser says came from this site or from nowhere (the cookie would have come) goes straight to the sign-in
        foreach (var site in new[] { "same-origin", "same-site", "none" })
        {
            var direct = await w.Kit.Client.SendAsync(Visit(url, site), World.Ct);
            Assert.Equal(HttpStatusCode.SeeOther, direct.StatusCode);
            Assert.Equal("/sign-in?next=" + Uri.EscapeDataString(url), StartAppKit.Location(direct));
        }
        // the bounce is for a page that asks for it: any other page goes to the sign-in at once, and a post is never bounced
        var settings = await w.Kit.Client.SendAsync(Visit("/settings/installation", "cross-site"), World.Ct);
        Assert.Equal(HttpStatusCode.SeeOther, settings.StatusCode);
        var post = await w.Kit.Client.SendAsync(w.Kit.Post(url, null, null, [new("do", "allow")]), World.Ct);
        Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);
    }

    // ---- the consent page ----

    [Fact]
    public async Task The_consent_page_shows_the_origin_the_whole_return_address_the_name_as_a_claim_and_the_scopes_in_a_form_with_the_token()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New(), ret: "https://cal.example:8443/connect/return?x=1", want: "demo.read,demo.write,other");
        var (response, html) = await w.OpenAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = StartAppKit.Plain(html);
        Assert.Contains("class=\"connect-origin\">https://cal.example:8443<", html);
        Assert.Contains("/connect/return?x=1", text);
        Assert.Contains("Name as given by the app (only its claim; trust the address above):", text);
        Assert.Contains("Calendar", text);
        // both scopes the app declared and the asker wanted, each a box ticked at the start; the unknown scope is not offered
        Assert.Contains("name=\"scope_demo.read\"", html);
        Assert.Contains("name=\"scope_demo.write\"", html);
        Assert.DoesNotContain("scope_other", html);
        Assert.Matches("<input[^>]*name=\"scope_demo.read\"[^>]*checked", html);
        // ONE form of this page, posting to its own address, with the token of the session (SEC-04) and the two buttons
        Assert.Single(Regex.Matches(html, "<form[^>]*method=\"post\"[^>]*action=\"/connect\\?"));
        Assert.Contains($"name=\"_token\" value=\"{w.Admin.Who.FormToken}\"", html);
        Assert.Contains("name=\"do\" value=\"allow\"", html);
        Assert.Contains("name=\"do\" value=\"deny\"", html);
        Assert.DoesNotContain(w.Admin.Who.Token, html);
        // no script of its own and nothing inline; the page is never cached
        Assert.DoesNotMatch(@"\son[a-z]+\s*=|\sstyle\s*=", html);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains("form-action 'self'", string.Join(';', response.Headers.GetValues("Content-Security-Policy")));

        // the same page in German (the person's own language); and a name that is not given is said to be missing
        var hans = await w.Kit.AddRealPersonAsync("hans", "admin", language: "de");
        var german = await w.Kit.VisitAsync(w.Url(Pkce.New(), app: null), hans.Who, "de");
        Assert.Contains("Die App nennt keinen Namen.", StartAppKit.Plain(german.Html));
        Assert.Contains("Verbinden", german.Html);
        // the name is only text, whatever it holds
        var hostile = await w.OpenAsync(w.Url(Pkce.New(), app: "<b>Calendar</b> & co"));
        Assert.Contains("&lt;b&gt;Calendar&lt;/b&gt; &amp; co", hostile.Html);
        Assert.DoesNotContain("<b>Calendar</b>", hostile.Html);
    }

    [Fact]
    public async Task A_look_alike_letter_in_the_address_shows_as_punycode_and_a_known_origin_is_said_to_be_known()
    {
        await using var w = await World.CreateAsync(World.Two);
        var look = await w.OpenAsync(w.Url(Pkce.New(), ret: "https://аpp.example/back"));       // a Cyrillic "a"
        Assert.Matches("class=\"connect-origin\">https://" + "xn--[a-z0-9-]+\\.example<", look.Html);
        Assert.DoesNotContain("а", look.Html);
        await w.ConnectAsync();
        var known = await w.OpenAsync(w.Url(Pkce.New()));
        Assert.Contains("This address is already connected as \"Calendar\".", StartAppKit.Plain(known.Html));
    }

    [Fact]
    public async Task Only_whoever_holds_the_permission_of_the_settings_may_open_the_page_or_post_to_it()
    {
        await using var w = await World.CreateAsync(World.Two);
        var member = await w.Kit.AddPersonAsync("mia", "member");
        var url = w.Url(Pkce.New());
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(url, member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync(url, member, ("do", "allow"), ("scope_demo.read", "1"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync(url, member, ("do", "deny"))).Response.StatusCode);
        Assert.Equal(0, await w.CodesAsync());
    }

    // ---- Allow and Deny ----

    [Fact]
    public async Task Allow_goes_on_to_the_return_with_the_code_the_state_and_the_issuer_by_a_page_that_moves_on_and_the_policy_stays_strict()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var url = w.Url(pkce, state: "AbC-_0123456789+/=abcdef");
        var (response, html) = await w.AllowAsync(url);
        // not a 303 (the content policy's form-action 'self' makes a browser refuse a redirect to another server as the answer of a form): a page of ours that goes on by itself, with a link; the policy is untouched
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var policy = string.Join(';', response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("form-action 'self'", policy);
        Assert.DoesNotContain("https://cal.example", policy);
        Assert.Contains("script-src 'self'", policy);
        Assert.DoesNotContain("<script", html);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var gone = World.GoneOn(response, html);
        Assert.Equal("cal.example", gone.Host);
        Assert.Equal("/connect/return", gone.AbsolutePath);
        Assert.Equal("AbC-_0123456789+/=abcdef", World.Q(gone, "state"));
        Assert.Equal("http://localhost", World.Q(gone, "iss"));                             // this app as the browser used it (RFC 9207)
        var code = World.Q(gone, "code");
        Assert.Equal(43, code.Length);                                                      // 256 random bits
        Assert.Contains("<a href=\"https://cal.example/connect/return?code=", html);        // the link for a browser that does not follow a refresh
        // the database has the HASH of the code, bound to the challenge, the return address and the person, for 60 seconds; the code itself is nowhere
        var row = (await w.Db.Data.QueryAsync("select hash, challenge, return_uri, user_id, scopes, expires_at - created_at, used, base_url from connect_codes",
            r => (Hash: r.GetString(0), Challenge: r.GetString(1), Ret: r.GetString(2), User: r.GetGuid(3), Scopes: r.GetFieldValue<string[]>(4), Life: r.GetTimeSpan(5), Used: r.GetBoolean(6), Base: r.GetString(7)), World.Ct)).Single();
        Assert.Equal(ConnectRules.Hash(code), row.Hash);
        Assert.NotEqual(code, row.Hash);
        Assert.Equal((pkce.Challenge, Return, w.Admin.Id, TimeSpan.FromSeconds(60), false, "http://localhost"), (row.Challenge, row.Ret, row.User, row.Life, row.Used, row.Base));
        Assert.Equal(["demo.read"], row.Scopes);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connect_codes where hash = $1", code));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));      // nothing is connected before the app fetches its key
    }

    [Fact]
    public async Task Deny_goes_back_with_access_denied_the_state_and_the_issuer_and_makes_nothing()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New(), state: "state-of-the-asking-app-0002");
        var (response, html) = await w.DenyAsync(url);
        var gone = World.GoneOn(response, html);
        Assert.Equal("cal.example", gone.Host);
        Assert.Equal("access_denied", World.Q(gone, "error"));
        Assert.Equal("state-of-the-asking-app-0002", World.Q(gone, "state"));
        Assert.Equal("http://localhost", World.Q(gone, "iss"));
        Assert.DoesNotContain("code=", gone.Query);
        Assert.Equal(0, await w.CodesAsync());
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Equal(0, await w.PressesAsync());                                           // no step was pressed: a refusal is no critical step
        Assert.Contains("connect.deny | root | Calendar (https://cal.example)", await w.HistoryAsync());
    }

    [Fact]
    public async Task The_page_goes_on_only_to_an_address_that_was_checked_as_the_return_of_this_grant()
    {
        // PageResult.GoOn is for the checked return address of a grant: anything that is not an absolute https address (http for this machine) without user, fragment or backslash is a mistake of the code
        PageResult.GoOn("https://cal.example/back?code=x");
        PageResult.GoOn("http://localhost:5000/back");
        foreach (var bad in new[] { "http://cal.example/back", "/local", "//cal.example", "javascript:alert(1)", "https://" + "u:p" + At + "cal.example/", "https://cal.example/#x", "https://cal.example/a\\b", "https://cal.example/\u0001", "", "cal.example" })
            Assert.Throws<ArgumentException>(() => PageResult.GoOn(bad));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Allow_needs_the_form_token_the_own_origin_and_the_session_and_nothing_is_issued_without_them()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New());
        var fields = new KeyValuePair<string, string>[] { new("do", "allow"), new("scope_demo.read", "1"), new(StepUpRule.ButtonField, "connect.grant") };      // even with the press named
        // no token, another session's token, a foreign origin, a cross-site fetch, no session at all
        var other = await w.Kit.AddPersonAsync("otto", "admin");
        var cases = new (string Name, HttpRequestMessage Request)[]
        {
            ("no token", w.Kit.Post(url, w.Admin.Who, null, fields)),
            ("wrong token", w.Kit.Post(url, w.Admin.Who, "not-the-token", fields)),
            ("token of another session", w.Kit.Post(url, w.Admin.Who, other.FormToken, fields)),
            ("foreign origin", w.Kit.Post(url, w.Admin.Who, w.Admin.Who.FormToken, fields, origin: "https://evil.example")),
            ("no origin", w.Kit.Post(url, w.Admin.Who, w.Admin.Who.FormToken, fields, origin: null)),
            ("cross-site fetch", w.Kit.Post(url, w.Admin.Who, w.Admin.Who.FormToken, fields, extra: [("Sec-Fetch-Site", "cross-site")])),
            ("no session", w.Kit.Post(url, null, w.Admin.Who.FormToken, fields)),
        };
        foreach (var (name, request) in cases)
        {
            var response = await w.Kit.Client.SendAsync(request, World.Ct);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"{name}: {(int)response.StatusCode}");
        }
        Assert.Equal(0, await w.CodesAsync());
        Assert.Equal(0, await w.PressesAsync());
        // a post that says no known step does nothing either
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Kit.SendFormAsync(url, w.Admin.Who, ("do", "approve"))).Response.StatusCode);
        Assert.Equal(0, await w.CodesAsync());
    }

    // ---- the "Really?" of the critical step (AUTH-15, decision 762) ----

    [Fact]
    public async Task A_grant_without_the_press_gets_Really_on_the_same_page_changes_nothing_and_its_button_runs_the_grant_at_once()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New());
        // the page shows the form: its button names the purpose, so it is the press itself (decision 465); nothing asks the person to sign in again
        var page = await w.OpenAsync(url);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        Assert.DoesNotContain("Confirm that it is you first.", StartAppKit.Plain(page.Html));
        Assert.Contains("name=\"do\" value=\"allow\"", page.Html);
        Assert.Contains("name=\"_confirms\" value=\"connect.grant\"", page.Html);
        // a post that does not name the purpose (a script, a changed form) gets the question on the same page, no redirect, and costs nothing
        var needed = await w.AllowUnpressedAsync(url);
        Assert.True(StartAppKit.IsReally(needed.Response, needed.Html), needed.Html);
        Assert.Null(needed.Response.Headers.Location);
        Assert.DoesNotContain("/confirm", needed.Html);
        Assert.DoesNotContain("http-equiv=\"refresh\"", needed.Html);
        Assert.Equal(0, await w.CodesAsync());
        Assert.Equal(0, await w.PressesAsync());
        // its button posts the same form with the purpose: the grant runs at once and answers like the page's own form
        var done = await w.Kit.PressReallyAsync(w.Admin.Who, needed.Html);
        Assert.Equal("cal.example", World.GoneOn(done.Response, done.Html).Host);
        Assert.Equal(1, await w.CodesAsync());
        Assert.Equal(1, await w.PressesAsync());
        Assert.Contains("stepup.confirmed | root | connect.grant", await w.HistoryAsync());
    }

    [Fact]
    public async Task The_allow_button_of_the_consent_page_is_the_confirmation_one_press_issues_the_code_and_serves_that_grant_only()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New());
        Assert.Equal(0, await w.CodesAsync());
        // the form of the page names the purpose and carries the token: one press issues the code
        var done = await w.AllowAsync(url);
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        Assert.Equal(1, await w.CodesAsync());
        Assert.Equal(1, await w.PressesAsync());
        // the press was for that one grant: a post without the field asks "Really?" again and issues nothing
        var again = await w.AllowUnpressedAsync(url);
        Assert.True(StartAppKit.IsReally(again.Response, again.Html));
        Assert.Equal(1, await w.CodesAsync());
        Assert.Equal(1, await w.PressesAsync());
        // a press of another purpose does not confirm this step either: the question again, nothing issued
        var other = await w.AllowUnpressedAsync(url, (StepUpRule.ButtonField, "people.delete"));
        Assert.True(StartAppKit.IsReally(other.Response, other.Html));
        Assert.Equal(1, await w.CodesAsync());
    }

    [Fact]
    public async Task A_refused_grant_costs_no_press_and_never_asks_Really()
    {
        await using var w = await World.CreateAsync(World.Two);
        var url = w.Url(Pkce.New());
        // a request refused after the press was taken (no scope ticked) gives it back: no history line, the person gets the words and not the question
        var none = await w.Kit.SendFormAsync(url, w.Admin.Who, ("do", "allow"), (StepUpRule.ButtonField, "connect.grant"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Response.StatusCode);
        Assert.Contains("Tick at least one right the app asked for.", StartAppKit.Plain(none.Html));
        Assert.False(StartAppKit.IsReally(none.Response, none.Html));
        Assert.Equal(0, await w.PressesAsync());
        Assert.Equal(0, await w.CodesAsync());

        // a changed return address without the tick is refused in words and costs no press either
        var (key, _) = await w.ConnectAsync();
        var presses = await w.PressesAsync();
        var other = w.Url(Pkce.New(), ret: "https://cal.example/another/path");
        var refused = await w.AllowAsync(other);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Response.StatusCode);
        Assert.Contains("This app was connected with another return address.", StartAppKit.Plain(refused.Html));
        Assert.Contains("name=\"replace\"", refused.Html);
        Assert.Contains("It was connected with another return address (/connect/return); now it asks for /another/path.", StartAppKit.Plain(refused.Html));
        Assert.False(StartAppKit.IsReally(refused.Response, refused.Html));
        Assert.Equal(presses, await w.PressesAsync());
        Assert.NotNull(key);
    }

    [Fact]
    public async Task The_scopes_are_the_ones_the_person_left_ticked_and_at_least_one_of_them()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var url = w.Url(pkce, want: "demo.read,demo.write");
        var (response, html) = await w.Kit.SendFormAsync(url, w.Admin.Who, ("do", "allow"), ("scope_demo.write", "1"), (StepUpRule.ButtonField, "connect.grant"));       // demo.read was unticked
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var code = World.Q(World.GoneOn(response, html), "code");
        var (status, body, _) = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["demo.write"], JsonDocument.Parse(body).RootElement.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()).ToArray());
        Assert.Equal(["demo.write"], await w.Db.ScalarAsync<string[]>("select scopes from connected_apps"));
        // a scope the asker did not want cannot be added by the form
        var narrow = w.Url(Pkce.New(), want: "demo.read");
        var forged = await w.Kit.SendFormAsync(narrow, w.Admin.Who, ("do", "allow"), ("scope_demo.write", "1"), (StepUpRule.ButtonField, "connect.grant"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.Response.StatusCode);
    }

    // ---- the exchange ----

    [Fact]
    public async Task The_exchange_gives_the_key_once_with_the_scopes_and_the_base_and_the_database_keeps_only_its_hash()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        var (status, body, response) = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["appId", "scopes", "key", "base", "signin"], json.EnumerateObject().Select(p => p.Name).ToArray());
        var key = json.GetProperty("key").GetString()!;
        Assert.StartsWith("cak_", key);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("signin").ValueKind);
        Assert.Equal("http://localhost", json.GetProperty("base").GetString());                     // this app's public origin
        Assert.Equal(["demo.read"], json.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()).ToArray());
        var app = (await w.Db.Data.QueryAsync("select id, origin, name, return_uri, scopes, key_hash, revoked_at, granted_by from connected_apps", r => (Id: r.GetGuid(0), Origin: r.GetString(1), Name: r.GetString(2), Ret: r.GetString(3), Scopes: r.GetFieldValue<string[]>(4), Hash: r.GetString(5), Revoked: r.IsDBNull(6), By: r.GetGuid(7)), World.Ct)).Single();
        Assert.Equal(Guid.Parse(json.GetProperty("appId").GetString()!), app.Id);
        Assert.Equal(("https://cal.example", "Calendar", Return, ConnectRules.Hash(key), true, w.Admin.Id), (app.Origin, app.Name, app.Ret, app.Hash, app.Revoked, app.By));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where key_hash = $1", key));
        // the key is in no other place: not in a table, not in the log
        Assert.DoesNotContain(key, await w.HistoryAsync());
        Assert.DoesNotContain(key, w.Kit.Logs.All);
        Assert.DoesNotContain(code, w.Kit.Logs.All);
        Assert.DoesNotContain(pkce.Verifier, w.Kit.Logs.All);
    }

    [Fact]
    public async Task A_code_works_once_and_the_second_try_is_invalid_grant()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(code, pkce.Verifier)).Status);
        var (status, body, _) = await w.ExchangeAsync(code, "a-wrong-verifier-of-the-right-length-0123");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", World.ErrorCode(body));
        Assert.Equal("The code is not valid (anymore).", JsonDocument.Parse(body).RootElement.GetProperty("error").GetProperty("message").GetString());
        // two exchanges at the same moment: one wins
        var pkce2 = Pkce.New();
        var code2 = await w.CodeAsync(w.Url(pkce2, ret: "https://cal2.example/back"), ("replace", "1"));
        var race = await Task.WhenAll(w.ExchangeAsync(code2, pkce2.Verifier, "https://cal2.example/back"), w.ExchangeAsync(code2, pkce2.Verifier, "https://cal2.example/back"));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], race.Select(r => r.Status).Order().ToArray());
    }

    [Fact]
    public async Task A_wrong_verifier_or_a_wrong_return_address_is_invalid_grant_and_uses_the_code_up()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        foreach (var (verifier, ret) in new[] { ("a-wrong-verifier-of-the-right-length-0123", Return), (pkce.Verifier, "https://cal.example/other"), (pkce.Verifier, "https://evil.example/connect/return"), ("", Return) })
        {
            var code = await w.CodeAsync(w.Url(pkce));
            var bad = await w.ExchangeAsync(code, verifier, ret);
            Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
            Assert.Contains(World.ErrorCode(bad.Body), new[] { "invalid_grant", "invalid_request" });
            if (verifier.Length > 0) Assert.Equal("invalid_grant", World.ErrorCode(bad.Body));
            // the right verifier and return address come too late for a code that was tried wrongly (when the try was a real one)
            if (verifier.Length > 0) Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(code, pkce.Verifier)).Body));
            Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        }
        // a code only ever fits the challenge it was made for: the verifier of another request does not open it
        var mine = await w.CodeAsync(w.Url(pkce));
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(mine, Pkce.New().Verifier)).Body));
        // a return address in another spelling that means the same is the same (one canonical form)
        var spelled = await w.CodeAsync(w.Url(pkce));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(spelled, pkce.Verifier, "HTTPS://CAL.example:443/connect/return")).Status);
    }

    [Fact]
    public async Task A_code_is_valid_for_sixty_seconds_and_not_longer()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var late = await w.CodeAsync(w.Url(pkce));
        w.Time.Advance(TimeSpan.FromSeconds(60));
        var expired = await w.ExchangeAsync(late, pkce.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, expired.Status);
        Assert.Equal("invalid_grant", World.ErrorCode(expired.Body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        // one second before the end it still works
        var pkce2 = Pkce.New();
        var inTime = await w.CodeAsync(w.Url(pkce2));
        w.Time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(inTime, pkce2.Verifier)).Status);
        // a code that ran out stays as a row for a while (a replay is still recognised), then it is swept by the next grant
        w.Time.Advance(TimeSpan.FromMinutes(11));
        await w.CodeAsync(w.Url(Pkce.New(), ret: "https://other.example/back"));
        Assert.Equal(1, await w.CodesAsync());
    }

    [Fact]
    public async Task A_replayed_code_takes_back_its_key_only_with_the_verifier_and_the_return_address_that_prove_the_holder()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        var first = await w.ExchangeAsync(code, pkce.Verifier);
        var key = JsonDocument.Parse(first.Body).RootElement.GetProperty("key").GetString()!;
        var door = await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct);
        Assert.NotNull(door);

        // somebody who only knows the code (or has a wrong verifier or return address) takes nothing back
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(code, "a-wrong-verifier-of-the-right-length-0123")).Body));
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(code, pkce.Verifier, "https://cal.example/other")).Body));
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        // an honest retry after a lost answer has the proof too: it is a replay as far as the server can tell, and it takes the key back (the app then connects again)
        var replay = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, replay.Status);
        Assert.Equal("invalid_grant", World.ErrorCode(replay.Body));
        Assert.Null(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is not null and key_hash is null"));
        Assert.Contains("connect.reuse | (connect) | Calendar (https://cal.example) key revoked", await w.HistoryAsync());
        // a replay after a newer grant finds the old code gone: the new key is not touched
        var (newKey, _) = await w.ConnectAsync();
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(code, pkce.Verifier)).Body));
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(newKey, "demo.read", World.Ct));
    }

    [Fact]
    public async Task A_body_that_is_not_one_is_invalid_request_and_does_not_count_against_the_lock()
    {
        await using var w = await World.CreateAsync(World.Two);
        var bodies = new[] { "", "not json", "[]", "{}", "{\"code\":\"x\"}", "{\"code\":1,\"code_verifier\":\"x\",\"return\":\"https://cal.example/back\"}", "{\"code\":\"x\",\"code_verifier\":\"y\",\"return\":\"/back\"}",
            "{\"code\":\"" + new string('a', 201) + "\",\"code_verifier\":\"y\",\"return\":\"https://cal.example/back\"}", "{\"code\":\"x\",\"code_verifier\":\"y\",\"return\":null}" };
        for (var round = 0; round < 4; round++)
            foreach (var raw in bodies)
            {
                var (status, body, _) = await w.ExchangeAsync(null, "", raw: raw);
                Assert.Equal(HttpStatusCode.BadRequest, status);
                Assert.Equal("invalid_request", World.ErrorCode(body));
            }
        // a body over the limit is refused as such, without reading it all
        var large = await w.ExchangeAsync(null, "", raw: "{\"code\":\"" + new string('a', 6000) + "\"}");
        Assert.Equal("invalid_request", World.ErrorCode(large.Body));
        // 40 broken requests later the right way still works: they counted for nothing
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(code, pkce.Verifier)).Status);
    }

    [Fact]
    public async Task Wrong_tries_are_limited_per_address_before_anything_is_compared()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        var last = HttpStatusCode.BadRequest;
        var tries = 0;
        for (; tries < 40 && last != HttpStatusCode.TooManyRequests; tries++)
            last = (await w.ExchangeAsync("a-code-nobody-ever-made-" + tries, pkce.Verifier)).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.InRange(tries, 5, 20);
        // the address is blocked: not even the right code, verifier and return address get through, and the code stays unused
        var blocked = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("rate_limited", World.ErrorCode(blocked.Body));
        Assert.True(int.Parse(blocked.Response.Headers.GetValues("Retry-After").Single()) >= 1);
        Assert.False(await w.Db.ScalarAsync<bool>("select used from connect_codes"));
        // the lock is asked before the body is read: a blocked address gets 429 even for a body that is no body
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.ExchangeAsync(null, "", raw: "not json")).Status);
        // the unlink has a bucket of its own: wrong keys there lock that door, not the exchange
        await using var v = await World.CreateAsync(World.Two);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 20 && !statuses.Contains(HttpStatusCode.TooManyRequests); i++) statuses.Add((await v.UnlinkAsync("cak_wrong" + i)).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        var p2 = Pkce.New();
        var c2 = await v.CodeAsync(v.Url(p2));
        Assert.Equal(HttpStatusCode.OK, (await v.ExchangeAsync(c2, p2.Verifier)).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await v.UnlinkAsync("cak_wrong")).StatusCode);
    }

    // ---- reconnecting ----

    [Fact]
    public async Task Connecting_the_same_origin_again_keeps_the_key_and_only_adds_rights_and_the_answer_says_so()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (first, a1) = await w.ConnectAsync();
        Assert.False(a1.TryGetProperty("keyKept", out _));
        var (second, a2) = await w.ConnectAsync(want: "demo.write", hold: first, ticks: [("scope_demo.write", "1")]);
        // the key is NOT sent again and the answer says it was kept; the rights are what the key held and what was added
        Assert.Null(second);
        Assert.False(a2.TryGetProperty("key", out _));
        Assert.True(a2.GetProperty("keyKept").GetBoolean());
        Assert.Equal(a1.GetProperty("appId").GetString(), a2.GetProperty("appId").GetString());      // one entry per origin
        Assert.Equal(["demo.read", "demo.write"], a2.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        // the first key still works, for the old right and for the new one; the database holds the same hash as before
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.NotNull(await apps.CheckAsync(first, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(first, "demo.write", World.Ct));
        Assert.Equal(ConnectRules.Hash(first), await w.Db.ScalarAsync<string>("select key_hash from connected_apps"));
        Assert.Contains("connect.exchange | (connect) | Calendar (https://cal.example) scopes=demo.read,demo.write key kept", await w.HistoryAsync());
        // asking for a right it already holds changes nothing; the one entry stays one entry
        var (_, a3) = await w.ConnectAsync(hold: first);
        Assert.True(a3.GetProperty("keyKept").GetBoolean());
        Assert.Equal(["demo.read", "demo.write"], a3.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        // unlinking with the key takes the key and every right back
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(first)).StatusCode);
        Assert.Null(await apps.CheckAsync(first, "demo.write", World.Ct));
        // an origin that was unlinked can be connected again: the entry lives on with a NEW key, and only the rights of this grant stand (what was taken back stays taken back)
        var (third, a4) = await w.ConnectAsync();
        Assert.NotNull(third);
        Assert.NotEqual(first, third);
        Assert.Equal(["demo.read"], a4.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.NotNull(await apps.CheckAsync(third, "demo.read", World.Ct));
        Assert.Null(await apps.CheckAsync(third, "demo.write", World.Ct));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is null"));
        // another origin is another entry
        await w.ConnectAsync(ret: "https://other.example/back");
        Assert.Equal(2, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    [Fact]
    public async Task A_reconnect_never_removes_a_right_even_when_the_person_ticks_less_or_another_right_and_the_union_is_cut_to_what_is_declared_now()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (key, _) = await w.ConnectAsync(want: "demo.read,demo.write", ticks: [("scope_demo.write", "1")]);
        // asks for demo.read only, the person ticks demo.read: demo.write stays
        var (_, again) = await w.ConnectAsync(hold: key);
        Assert.Equal(["demo.read", "demo.write"], again.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.NotNull(await apps.CheckAsync(key, "demo.write", World.Ct));
        Assert.Equal("demo.read,demo.write", await w.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from connected_apps"));
        // a right this app does not declare any more (the row of an older version still holds it) lives on nowhere: it opens nothing at a door and is cut from the union at the next connect
        await w.Db.ExecAsync("update connected_apps set scopes = array['demo.read', 'demo.write', 'gone.scope']");
        Assert.Null(await apps.CheckAsync(key, "gone.scope", World.Ct));
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        var (_, cut) = await w.ConnectAsync(hold: key);
        Assert.True(cut.GetProperty("keyKept").GetBoolean());
        Assert.Equal(["demo.read", "demo.write"], cut.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("demo.read,demo.write", await w.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from connected_apps"));
    }

    [Fact]
    public async Task With_newKey_the_new_key_holds_only_the_rights_of_this_grant_so_a_rotation_after_a_leak_can_narrow()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (key, _) = await w.ConnectAsync(want: "demo.read,demo.write", ticks: [("scope_demo.write", "1")]);
        var p = Pkce.New();
        var page = await w.OpenAsync(w.Url(p, newKey: true));
        Assert.Contains("only the rights you tick below", StartAppKit.Plain(page.Html));                // the page says it in words
        var (renewed, narrow) = await w.ConnectAsync(p, newKey: true, hold: key);                         // even with the proof of the old key: newKey wins
        Assert.NotNull(renewed);
        Assert.Equal(["demo.read"], narrow.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(renewed, "demo.read", World.Ct));
        Assert.Null(await apps.CheckAsync(renewed, "demo.write", World.Ct));
        Assert.Equal("demo.read", await w.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from connected_apps"));
    }

    [Fact]
    public async Task With_newKey_a_reconnect_makes_a_new_key_and_the_old_one_stops_and_the_word_must_be_one()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (first, a1) = await w.ConnectAsync();
        var p = Pkce.New();
        var page = await w.OpenAsync(w.Url(p, newKey: true));
        Assert.Contains("asks for a new key", StartAppKit.Plain(page.Html));                          // the page says that the key will be renewed
        var (second, a2) = await w.ConnectAsync(p, newKey: true, hold: first);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.False(a2.TryGetProperty("keyKept", out _));
        Assert.Equal(a1.GetProperty("appId").GetString(), a2.GetProperty("appId").GetString());
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(first, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(second, "demo.read", World.Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync(first)).StatusCode);
        Assert.Contains("connect.exchange | (connect) | Calendar (https://cal.example) scopes=demo.read new key", await w.HistoryAsync());
        // a plain page without newKey does not say it; the word is 1 or left out, anything else is an error page
        Assert.DoesNotContain("asks for a new key", StartAppKit.Plain((await w.OpenAsync(w.Url(Pkce.New()))).Html));
        var bad = await w.OpenAsync(w.Url(Pkce.New()) + "&newKey=yes");
        Assert.Equal(HttpStatusCode.BadRequest, bad.Response.StatusCode);
        Assert.Contains("newKey", bad.Html);
        // the first connect of an origin is a new key whatever newKey says
        var (other, _) = await w.ConnectAsync(ret: "https://other.example/back", newKey: false);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task A_revoked_key_is_renewed_by_a_reconnect_even_without_newKey_and_the_old_one_stays_dead()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (first, _) = await w.ConnectAsync();
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        // the administrator takes the key back; a reconnect makes a fresh one (nothing live is kept), the old one stays dead
        await w.Db.ExecAsync("update connected_apps set key_hash = null, revoked_at = now()");
        Assert.Null(await apps.CheckAsync(first, "demo.read", World.Ct));
        var (renewed, a2) = await w.ConnectAsync(hold: first);                                   // the app still holds the dead key and says so: a key that is not live is never kept
        Assert.NotNull(renewed);
        Assert.False(a2.TryGetProperty("keyKept", out _));
        Assert.NotNull(await apps.CheckAsync(renewed, "demo.read", World.Ct));
        Assert.Null(await apps.CheckAsync(first, "demo.read", World.Ct));
    }

    [Fact]
    public async Task A_code_that_kept_the_key_made_none_so_its_replay_takes_nothing_back()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (key, _) = await w.ConnectAsync();
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce, want: "demo.write"), ("scope_demo.write", "1"));
        var first = await w.ExchangeAsync(code, pkce.Verifier, keyKeep: "1", bearer: key);
        Assert.True(JsonDocument.Parse(first.Body).RootElement.GetProperty("keyKept").GetBoolean());
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        // the replay with the holder's proof: the code made no key, so there is nothing to take back; the key of the first connect works as before
        var replay = await w.ExchangeAsync(code, pkce.Verifier, keyKeep: "1", bearer: key);
        Assert.Equal("invalid_grant", World.ErrorCode(replay.Body));
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(key, "demo.write", World.Ct));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is not null"));
        Assert.DoesNotContain("connect.reuse", await w.HistoryAsync());
        Assert.Null(await w.Db.ScalarAsync<string?>("select key_hash from connect_codes where app_id is not null order by created_at desc limit 1"));
    }

    [Fact]
    public async Task An_app_that_hands_over_a_second_key_learns_whether_the_key_was_made_and_cannot_forge_keyKept()
    {
        var seen = new List<bool>();
        var options = new ConnectOptions
        {
            Scopes = World.Two.Scopes,
            ExtraFor = (app, made) =>
            {
                seen.Add(made);
                return new Dictionary<string, JsonNode?> { ["ai"] = made ? new JsonObject { ["key"] = "cak_second_key" } : new JsonObject { ["keyKept"] = true }, ["keyKept"] = false, ["Key"] = "not-the-key" };
            },
            Extra = _ => throw new InvalidOperationException("ExtraFor is used instead"),
        };
        await using var w = await World.CreateAsync(options);
        var (key, a1) = await w.ConnectAsync();
        Assert.Equal("cak_second_key", a1.GetProperty("ai").GetProperty("key").GetString());
        Assert.Equal(["appId", "scopes", "key", "base", "signin", "ai"], a1.EnumerateObject().Select(p => p.Name).ToArray());
        var (kept, a2) = await w.ConnectAsync(hold: key);
        Assert.Null(kept);
        // the reserved names of the protocol cannot be set by the hook, `keyKept` included: it says true because the key was kept
        Assert.Equal(["appId", "scopes", "keyKept", "base", "signin", "ai"], a2.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.True(a2.GetProperty("keyKept").GetBoolean());
        Assert.True(a2.GetProperty("ai").GetProperty("keyKept").GetBoolean());
        Assert.Equal([true, false], seen);
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
    }

    [Fact]
    public async Task An_asker_that_knows_no_marker_gets_a_fresh_key_exactly_as_before_and_the_rights_are_still_the_union()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (first, _) = await w.ConnectAsync();
        var (second, a2) = await w.ConnectAsync(want: "demo.write", ticks: [("scope_demo.write", "1")]);             // no marker, no Bearer: an old asking app
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.False(a2.TryGetProperty("keyKept", out _));
        Assert.Equal(["demo.read", "demo.write"], a2.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(first, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(second, "demo.write", World.Ct));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    [Fact]
    public async Task The_key_is_kept_only_when_the_marker_comes_with_the_live_key_of_this_very_origin_as_bearer_else_a_fresh_key_is_made()
    {
        await using var w = await World.CreateAsync(World.Two);
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        var (other, _) = await w.ConnectAsync(ret: "https://other.example/back");                  // the live key of ANOTHER origin
        var (live, _) = await w.ConnectAsync();
        var dead = live;
        async Task<(string? Key, JsonElement Answer)> Reconnect(string? marker, string? bearer)
        {
            var pkce = Pkce.New();
            var code = await w.CodeAsync(w.Url(pkce));
            var (status, body, _) = await w.ExchangeAsync(code, pkce.Verifier, keyKeep: marker, bearer: bearer);
            Assert.Equal(HttpStatusCode.OK, status);
            var answer = JsonDocument.Parse(body).RootElement.Clone();
            return (answer.TryGetProperty("key", out var k) ? k.GetString() : null, answer);
        }
        // each of these makes a fresh key and stops the old one: the marker without a Bearer, a Bearer without the marker, the key of another origin, a made-up key
        async Task Fresh(string? marker, string? bearer, string what)
        {
            var (key, answer) = await Reconnect(marker, bearer);
            Assert.NotNull(key);
            Assert.False(answer.TryGetProperty("keyKept", out _), what);
            Assert.NotEqual(live, key);
            Assert.Null(await apps.CheckAsync(live, "demo.read", World.Ct));
            Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
            Assert.NotNull(await apps.CheckAsync(other, "demo.read", World.Ct));                  // the other origin is never touched
            dead = live;
            live = key!;
        }
        await Fresh("1", null, "no bearer");
        await Fresh(null, live, "no marker");
        await Fresh("1", other, "another origin's key");
        await Fresh("1", "cak_made-up-0000000000000000000000000000", "a made-up key");
        // a dead key (an earlier one, the asker did not see the answer of the last exchange) is not kept either: the next connect heals it with a fresh key
        await Fresh("1", dead, "a dead key");
        // the live key of this origin with the marker: kept
        var (none, kept) = await Reconnect("1", live);
        Assert.Null(none);
        Assert.True(kept.GetProperty("keyKept").GetBoolean());
        Assert.NotNull(await apps.CheckAsync(live, "demo.read", World.Ct));
        Assert.Equal(ConnectRules.Hash(live), await w.Db.ScalarAsync<string>("select key_hash from connected_apps where origin = 'https://cal.example'"));
        // a key that was revoked is not kept either
        await w.Db.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where origin = 'https://cal.example'");
        var (renewed, again) = await Reconnect("1", live);
        Assert.NotNull(renewed);
        Assert.False(again.TryGetProperty("keyKept", out _));
        // the key never reaches the history
        Assert.DoesNotContain(live, await w.HistoryAsync());
        Assert.DoesNotContain(renewed, await w.HistoryAsync());
    }

    [Fact]
    public async Task The_marker_is_1_or_left_out_and_anything_else_is_invalid_request_that_uses_no_code_and_counts_no_wrong_try()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        foreach (var bad in new object[] { "2", "true", "", 2, 0, true, false, new[] { 1 } })
        {
            var (status, body, response) = await w.ExchangeAsync(code, pkce.Verifier, keyKeep: bad);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("invalid_request", World.ErrorCode(body));
            Assert.Null(response.Headers.RetryAfter);
        }
        // the code is still there: the marker as the number 1 is the marker (no Bearer: a fresh key)
        var (okStatus, okBody, _) = await w.ExchangeAsync(code, pkce.Verifier, keyKeep: 1);
        Assert.Equal(HttpStatusCode.OK, okStatus);
        Assert.True(JsonDocument.Parse(okBody).RootElement.TryGetProperty("key", out _));
        // a null marker is no marker
        var p2 = Pkce.New();
        var code2 = await w.CodeAsync(w.Url(p2));
        var raw = "{\"code\":\"" + code2 + "\",\"code_verifier\":\"" + p2.Verifier + "\",\"return\":\"" + Return + "\",\"keyKeep\":null}";
        var (nullStatus, _, _) = await w.ExchangeAsync(null, p2.Verifier, raw: raw);
        Assert.Equal(HttpStatusCode.OK, nullStatus);
    }

    [Fact]
    public async Task A_known_origin_with_another_return_path_needs_the_tick_and_then_the_keys_go_to_the_new_path()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (first, _) = await w.ConnectAsync();
        var pkce = Pkce.New();
        var url = w.Url(pkce, ret: "https://cal.example/new/path");
        var page = await w.OpenAsync(url);
        Assert.Contains("name=\"replace\"", page.Html);                                              // the page offers the tick, saying what it was and what it is now
        var before = await w.CodesAsync();                                                             // the used code of the first connect is still there for a while
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.AllowAsync(url)).Response.StatusCode);
        Assert.Equal(before, await w.CodesAsync());
        var code = await w.CodeAsync(url, ("replace", "1"));
        // the code is bound to the NEW return address: the old one does not open it, the new one does
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(code, pkce.Verifier, Return)).Body));
        var code2 = await w.CodeAsync(url, ("replace", "1"));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(code2, pkce.Verifier, "https://cal.example/new/path")).Status);
        Assert.Equal("https://cal.example/new/path", await w.Db.ScalarAsync<string>("select return_uri from connected_apps"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync(first)).StatusCode);
    }

    // ---- unlink ----

    [Fact]
    public async Task Unlinking_with_the_key_is_204_and_revokes_it_and_any_other_value_is_401_invalid_key()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (key, _) = await w.ConnectAsync();
        foreach (var bad in new string?[] { null, "", "cak_not-a-key", "Bearer", key + "x", key[..^1], ConnectRules.Hash(key) })
        {
            var r = await w.UnlinkAsync(bad);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal("invalid_key", World.ErrorCode(await r.Content.ReadAsStringAsync(World.Ct)));
        }
        // the hash that is in the database is no key
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        var done = await w.UnlinkAsync(key);
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Empty(await done.Content.ReadAsStringAsync(World.Ct));
        Assert.Null(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync(key)).StatusCode);          // gone is gone
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is not null and key_hash is null"));
        Assert.Contains("connect.unlink | (connect) | Calendar (https://cal.example)", await w.HistoryAsync());
        // a cookie opens nothing here, and the other methods are not there
        var cookie = new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me");
        cookie.Headers.Add("Cookie", StartAppKit.Cookie + "=" + w.Admin.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(cookie, World.Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Kit.Client.GetAsync("/api/connect/me", World.Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Kit.Client.GetAsync("/api/connect/token", World.Ct)).StatusCode);
    }

    // ---- the history ----

    [Fact]
    public async Task The_history_has_every_step_and_holds_no_code_no_verifier_and_no_key()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var url = w.Url(pkce);
        var code = await w.CodeAsync(url);
        var wrong = await w.ExchangeAsync(code, "a-wrong-verifier-of-the-right-length-0123");          // a real code with a wrong verifier: a failed exchange
        Assert.Equal("invalid_grant", World.ErrorCode(wrong.Body));
        var (key, _) = await w.ConnectAsync(pkce);
        await w.DenyAsync(w.Url(Pkce.New(), ret: "https://other.example/back"));
        var code2 = await w.CodeAsync(w.Url(pkce, ret: Return));
        var ok = await w.ExchangeAsync(code2, pkce.Verifier);
        var key2 = JsonDocument.Parse(ok.Body).RootElement.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key2)).StatusCode);
        await w.ExchangeAsync(code2, pkce.Verifier);                                                      // the replay of a code whose key is already gone
        await w.ExchangeAsync("a-code-nobody-ever-made", pkce.Verifier);                                  // a code nobody issued: no entry (it would only fill the history)

        var history = await w.HistoryAsync();
        foreach (var evt in new[] { "connect.grant | root", "connect.failed | (connect) | proof", "connect.exchange | (connect)", "connect.deny | root", "connect.reuse | (connect)", "connect.unlink | (connect)" })
            Assert.Contains(evt, history);
        Assert.DoesNotContain("nobody", history);
        Assert.Single(Regex.Matches(history, "connect.failed"));
        foreach (var secret in new[] { code, code2, pkce.Verifier, pkce.Challenge, key, key2, ConnectRules.Hash(key), ConnectRules.Hash(key2), ConnectRules.Hash(code), "a-wrong-verifier" })
            Assert.DoesNotContain(secret, history);
        // nor anywhere else in the whole database but where a hash belongs
        var all = string.Join('\n', await w.Db.Data.QueryAsync("select row_to_json(a)::text from account_audit a union all select row_to_json(s)::text from sessions s union all select row_to_json(u)::text from users u", r => r.GetString(0), World.Ct));
        foreach (var secret in new[] { code, code2, pkce.Verifier, key, key2 }) Assert.DoesNotContain(secret, all);
        // the history of the page shows the words of the events
        var account = await w.Kit.VisitAsync("/account", w.Admin.Who);
        Assert.Contains("App connect allowed", account.Html);
    }

    // ---- a door of the app checks a connected key ----

    [Fact]
    public async Task A_key_of_a_connected_app_opens_an_own_door_of_the_app_with_its_scope_and_only_that()
    {
        var doors = new[] { new ApiDoor("/api/demo", ctx => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, "demo.read"), 1024) };
        await using var w = await World.CreateAsync(World.Two, o => o with { Doors = doors },
            app => app.MapGet("/api/demo/ping", (HttpContext ctx) => Results.Text("pong " + ConnectedApps.Current(ctx)!.Name)));
        var pkce = Pkce.New();
        var (status, body, _) = await w.ExchangeAsync(await w.CodeAsync(w.Url(pkce, want: "demo.read,demo.write")), pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        var key = JsonDocument.Parse(body).RootElement.GetProperty("key").GetString()!;     // both scopes were ticked? only demo.read is (the form ticks demo.read)
        HttpRequestMessage Call(string? bearer)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, "/api/demo/ping");
            if (bearer is not null) r.Headers.TryAddWithoutValidation("Authorization", bearer);
            return r;
        }
        var ok = await w.Kit.Client.SendAsync(Call("Bearer " + key), World.Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("pong Calendar", await ok.Content.ReadAsStringAsync(World.Ct));
        foreach (var bad in new string?[] { null, "Bearer", "Bearer wrong", "Bearer " + key + "x", "Basic " + key, key })
            Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(Call(bad), World.Ct)).StatusCode);
        // a session opens no door, and a key of the connect protocol is no session
        var cookie = Call(null);
        cookie.Headers.Add("Cookie", StartAppKit.Cookie + "=" + w.Admin.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(cookie, World.Ct)).StatusCode);
        var asCookie = w.Kit.Get("/", key);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.Client.SendAsync(asCookie, World.Ct)).StatusCode);
        // the same key without the scope of the door: refused, and it counts as nothing against the address
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(key, "demo.write", World.Ct));
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        // a revoked key stops at once
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(Call("Bearer " + key), World.Ct)).StatusCode);
    }

    [Fact]
    public async Task Wrong_keys_at_an_own_door_are_limited_per_address_but_a_right_key_is_never_locked_out_and_each_bucket_is_its_own()
    {
        var doors = new[] { new ApiDoor("/api/demo", ctx => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, "demo.read"), 1024) };
        await using var w = await World.CreateAsync(World.Two, o => o with { Doors = doors }, app => app.MapGet("/api/demo/ping", () => "pong"));
        var (key, _) = await w.ConnectAsync();
        HttpRequestMessage Call(string bearer)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, "/api/demo/ping");
            r.Headers.TryAddWithoutValidation("Authorization", bearer);
            return r;
        }
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.Client.SendAsync(Call("Bearer " + key), World.Ct)).StatusCode);
        for (var i = 0; i < 12; i++) await w.Kit.Client.SendAsync(Call("Bearer cak_wrong" + i), World.Ct);
        // the address is locked for wrong keys, and they are refused without counting more ...
        var limiter = w.Kit.App.Services.GetRequiredService<LoginLimiter>();
        var bucket = "ip:connect-door:demo.read:" + Base.Accounts.ClientAddress.Key(IPAddress.Parse(TestAccounts.Ip));
        Assert.True(limiter.Wait(bucket) > TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(Call("Bearer cak_wrong-again"), World.Ct)).StatusCode);
        // ... but a right key is never locked out by the wrong keys of others from the same address
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.Client.SendAsync(Call("Bearer " + key), World.Ct)).StatusCode);
        // the buckets are apart: the unlink's and the exchange's are not locked by wrong keys at this door, and the door is not locked by them
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync("cak_wrong-at-unlink")).StatusCode);          // a fresh bucket: refused, not 429
        var pkce = Pkce.New();
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(await w.CodeAsync(w.Url(pkce)), pkce.Verifier)).Status);
        for (var i = 0; i < 12; i++) await w.UnlinkAsync("cak_wrong-unlink" + i);
        Assert.True(limiter.Wait("ip:connect-me:" + Base.Accounts.ClientAddress.Key(IPAddress.Parse(TestAccounts.Ip))) > TimeSpan.Zero);
        // the unlink is locked for wrong keys now (429), and nothing else is: the door above still answers
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.UnlinkAsync("cak_wrong-unlink-more")).StatusCode);
    }

    [Fact]
    public async Task A_right_key_unlinks_itself_while_the_address_is_locked_for_wrong_keys_and_a_check_by_hand_counts_only_when_it_is_given_an_address()
    {
        await using var w = await World.CreateAsync(World.Two);
        var (key, _) = await w.ConnectAsync();
        for (var i = 0; i < 12; i++) await w.UnlinkAsync("cak_wrong" + i);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.UnlinkAsync("cak_wrong-next")).StatusCode);
        // the lock refuses what fails: the app that has the right key is not stopped by the wrong keys of others at the same address
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key)).StatusCode);

        // CheckAsync by hand: without an address nothing is counted; with one the wrong keys are limited in the bucket of the scope, and the right key passes through the lock
        var (key2, _) = await w.ConnectAsync();
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        var limiter = w.Kit.App.Services.GetRequiredService<LoginLimiter>();
        for (var i = 0; i < 30; i++) Assert.Null(await apps.CheckAsync("cak_nope" + i, "demo.read", World.Ct));
        Assert.Equal(TimeSpan.Zero, limiter.Wait("ip:connect-door:demo.read:client-a"));
        for (var i = 0; i < 12; i++) Assert.Null(await apps.CheckAsync("cak_nope" + i, "demo.read", World.Ct, client: "client-a"));
        Assert.True(limiter.Wait("ip:connect-door:demo.read:client-a") > TimeSpan.Zero);
        Assert.NotNull(await apps.CheckAsync(key2, "demo.read", World.Ct, client: "client-a"));
        Assert.Null(await apps.CheckAsync(key2, "demo.write", World.Ct, client: "client-a"));                   // a right key without the scope: refused, not counted
        Assert.Equal(TimeSpan.Zero, limiter.Wait("ip:connect-door:demo.read:client-b"));                       // another address, another count
    }

    [Fact]
    public async Task Exchanges_of_one_address_at_the_same_moment_are_capped_before_a_transaction_is_opened()
    {
        await using var w = await World.CreateAsync(World.Two);
        var limiter = w.Kit.App.Services.GetRequiredService<LoginLimiter>();
        var key = "ip:connect-token:" + Base.Accounts.ClientAddress.Key(IPAddress.Parse(TestAccounts.Ip));
        var taken = 0;
        while (limiter.TryBegin(key, 4)) taken++;                                       // the exchanges that are "running"
        Assert.Equal(4, taken);
        var busy = await w.ExchangeAsync("a-code", "a-verifier-that-has-the-right-length-0123");
        Assert.Equal(HttpStatusCode.TooManyRequests, busy.Status);
        Assert.Equal("rate_limited", World.ErrorCode(busy.Body));
        Assert.Equal("1", busy.Response.Headers.GetValues("Retry-After").Single());
        Assert.Equal(TimeSpan.Zero, limiter.Wait(key));                                 // being busy is no wrong try
        for (var i = 0; i < 4; i++) limiter.End(key);
        var pkce = Pkce.New();
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(await w.CodeAsync(w.Url(pkce)), pkce.Verifier)).Status);
        // the slot is given back after every answer, also an error
        for (var i = 0; i < 6; i++) await w.ExchangeAsync("x", "y", raw: "not json");
        Assert.True(limiter.TryBegin(key, 4));
        limiter.End(key);
    }

    /// <summary>A service called as a page post calls it: <paramref name="pressed"/> is the press of the form's button (decision 465), which a critical step needs for its one call; without it the step is refused with <c>stepup.needed</c>.</summary>
    private static async Task<Result<TOut>> RunAsync<TIn, TOut>(World w, Service<TIn, TOut> service, TIn input, bool pressed = true)
    {
        await using var holder = w.Kit.App.Services.CreateAsyncScope();
        var scope = holder.ServiceProvider.GetRequiredService<RequestScope>();
        scope.SetClient(new ClientInfo(TestAccounts.Ip, null));
        await scope.ResolveCallerAsync(w.Admin.Token, World.Ct);
        if (pressed && service.Info.StepUp is { } purpose) scope.ConfirmByButton(purpose);
        return await scope.Run(service, input, World.Ct);
    }

    private static ConnectRequest RequestOf(string ret = Return, string want = "demo.read") =>
        ConnectRules.Check("Calendar", ret, want, "state-of-the-asking-app-0001", Pkce.New().Challenge, "S256", World.Two.Scopes).Request!;

    // ---- the review: what the services trust, and over which scheme ----

    [Fact]
    public async Task A_request_that_is_not_exactly_what_check_makes_of_it_is_refused_by_the_services_before_Really_is_asked()
    {
        await using var w = await World.CreateAsync(World.Two);
        var good = RequestOf();
        var grant = w.Kit.App.Services.GetRequiredService<GrantConnect>();
        var deny = w.Kit.App.Services.GetRequiredService<DenyConnect>();
        var tampered = new[]
        {
            good with { Origin = "https://other.example" },                    // the code would be bound to another origin than the return goes to
            good with { Return = "https://other.example/back" },
            good with { Return = "HTTPS://CAL.example/connect/return" },       // not the canonical form
            good with { Want = ["demo.read", "nothing"] },
        };
        foreach (var request in tampered)
        {
            var refused = await RunAsync(w, grant, new ConnectGrantInput(request, ["demo.read"], false, "http://localhost"), pressed: false);
            Assert.Equal("invalid", refused.Error!.Code);                      // an input that is wrong never asks "Really?" (the code is not stepup.needed), pressed or not
            Assert.Equal("invalid", (await RunAsync(w, grant, new ConnectGrantInput(request, ["demo.read"], false, "http://localhost"))).Error!.Code);
            Assert.Equal(0, await w.PressesAsync());
            Assert.Equal("invalid", (await RunAsync(w, deny, request)).Error!.Code);
        }
        Assert.Equal(0, await w.CodesAsync());
        Assert.DoesNotContain("connect.", await w.HistoryAsync());
        // a good input without the press is the question, with it the grant runs
        Assert.Equal(StepUpRule.NeededCode, (await RunAsync(w, grant, new ConnectGrantInput(good, ["demo.read"], false, "http://localhost"), pressed: false)).Error!.Code);
        Assert.True((await RunAsync(w, grant, new ConnectGrantInput(good, ["demo.read"], false, "http://localhost"))).Ok);
        Assert.True((await RunAsync(w, deny, good)).Ok);
    }

    [Fact]
    public async Task Nothing_is_granted_while_this_app_is_reached_over_plain_http_from_a_host_that_is_not_this_machine()
    {
        await using var w = await World.CreateAsync(World.Two);
        var grant = w.Kit.App.Services.GetRequiredService<GrantConnect>();
        var request = RequestOf();
        // the service: iss and base must be https, unless the host is this machine
        foreach (var iss in new[] { "http://public.example", "http://" + "192.0.2.5", "ftp://public.example", "https://public.example/path" })
        {
            var refused = await RunAsync(w, grant, new ConnectGrantInput(request, ["demo.read"], false, iss));
            Assert.True(refused.Error!.Code is "connect.insecure" or "invalid", iss);
            Assert.Equal(0, await w.PressesAsync());                           // a refused call gives the press back: no history line
        }
        Assert.Equal(0, await w.CodesAsync());
        foreach (var iss in new[] { "https://public.example", "http://localhost:5000", "http://127.0.0.1:5000" })
        {
            Assert.True((await RunAsync(w, grant, new ConnectGrantInput(request, ["demo.read"], false, iss))).Ok, iss);
        }
        Assert.Equal(1, await w.CodesAsync());                                   // a new grant of an origin replaces its older codes
        var pressesBefore = await w.PressesAsync();
        // the page: reached as a public host over plain http (a proxy that is not trusted), it says why and offers no form; a post is refused and makes nothing
        await w.Db.ExecAsync("delete from connect_codes");
        var url = w.Url(Pkce.New());
        var get = w.Kit.Get(url, w.Admin.Token);
        get.Headers.Host = "public.example";
        var page = await w.Kit.Client.SendAsync(get, World.Ct);
        var html = await page.Content.ReadAsStringAsync(World.Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("This app is reached over plain http from a host that is not this machine.", StartAppKit.Plain(html));
        Assert.DoesNotContain("name=\"do\" value=\"allow\"", html);
        var post = w.Kit.Post(url, w.Admin.Who, w.Admin.Who.FormToken, [new("do", "allow"), new("scope_demo.read", "1")], origin: "http://public.example");
        post.Headers.Host = "public.example";
        var refused2 = await w.Kit.Client.SendAsync(post, World.Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused2.StatusCode);
        Assert.DoesNotContain("http-equiv=\"refresh\"", await refused2.Content.ReadAsStringAsync(World.Ct));
        Assert.Equal(0, await w.CodesAsync());
        Assert.Equal(pressesBefore, await w.PressesAsync());                   // the refused post wrote no new press line
    }

    [Fact]
    public async Task A_name_with_a_hidden_character_and_a_return_address_that_is_too_long_when_canonical_are_error_pages_here()
    {
        await using var w = await World.CreateAsync(World.Two);
        foreach (var name in new[] { "Cal\u202eendar", "Cal\u200bendar", "Cal\u2028endar" })
        {
            var (response, html) = await w.OpenAsync(w.Url(Pkce.New(), app: name));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain("http-equiv=\"refresh\"", html);
        }
        var accented = "https://cal.example/" + string.Concat(Enumerable.Repeat("\u00e9", 100));
        Assert.Equal(HttpStatusCode.BadRequest, (await w.OpenAsync(w.Url(Pkce.New(), ret: accented))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.OpenAsync(w.Url(Pkce.New(), ret: "https://" + "cal.example./back"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.OpenAsync(w.Url(Pkce.New(), app: "Kalender f\u00fcr alle"))).Response.StatusCode);
    }

    // ---- the review: the exchange is one transaction, and the person who allowed it must still be allowed ----

    [Fact]
    public async Task The_entry_of_the_history_and_the_key_are_made_in_one_transaction_so_a_failing_entry_costs_neither_the_key_nor_the_code()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        await w.Db.ExecAsync("alter table account_audit add constraint no_exchange check (event <> 'connect.exchange')");      // the history cannot take the entry
        var failed = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.False(await w.Db.ScalarAsync<bool>("select used from connect_codes"));                                             // the code is not spent: the app can try again
        Assert.DoesNotContain(code, w.Kit.Logs.All);
        await w.Db.ExecAsync("alter table account_audit drop constraint no_exchange");
        var ok = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        // the same for the unlink: the entry and the revocation commit together
        var key = JsonDocument.Parse(ok.Body).RootElement.GetProperty("key").GetString()!;
        await w.Db.ExecAsync("alter table account_audit add constraint no_unlink check (event <> 'connect.unlink')");
        Assert.Equal(HttpStatusCode.InternalServerError, (await w.UnlinkAsync(key)).StatusCode);
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        await w.Db.ExecAsync("alter table account_audit drop constraint no_unlink");
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key)).StatusCode);
    }

    [Fact]
    public async Task A_code_of_an_administrator_who_was_blocked_demoted_or_deleted_before_the_exchange_is_invalid_grant()
    {
        await using var w = await World.CreateAsync(World.Two);
        // demoted to a role without the permission of the settings
        var p1 = Pkce.New();
        var c1 = await w.CodeAsync(w.Url(p1));
        await w.Db.ExecAsync("update users set roles = array['member'] where id = $1", w.Admin.Id);
        var demoted = await w.ExchangeAsync(c1, p1.Verifier);
        Assert.Equal("invalid_grant", World.ErrorCode(demoted.Body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Contains("connect.failed | (connect) | grantor", await w.HistoryAsync());
        await w.Db.ExecAsync("update users set roles = array['admin'] where id = $1", w.Admin.Id);
        // blocked
        var p2 = Pkce.New();
        var c2 = await w.CodeAsync(w.Url(p2));
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Admin.Id);
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(c2, p2.Verifier)).Body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        // deleted: the code went with the person
        await w.Db.ExecAsync("update users set state = 'active' where id = $1", w.Admin.Id);
        var p3 = Pkce.New();
        var c3 = await w.CodeAsync(w.Url(p3));
        await w.Db.ExecAsync("delete from users where id = $1", w.Admin.Id);
        Assert.Equal("invalid_grant", World.ErrorCode((await w.ExchangeAsync(c3, p3.Verifier)).Body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    // ---- the review: the administrator sees and takes back what was connected ----

    [Fact]
    public async Task The_take_back_button_is_the_confirmation_one_press_takes_the_key_back()
    {
        await using var w = await World.CreateAsync(World.Two);
        const string list = "/settings/connected-apps";
        var (key, _) = await w.ConnectAsync();
        var id = await w.Db.ScalarAsync<Guid>("select id from connected_apps");
        var presses = await w.PressesAsync();
        var done = await w.Kit.SendFormAsync($"{list}/{id}/revoke", w.Admin.Who, (StepUpRule.ButtonField, "connect.revoke"));
        Assert.Equal(list, StartAppKit.Location(done.Response));
        Assert.Null(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(presses + 1, await w.PressesAsync());
    }

    [Fact]
    public async Task The_administrator_lists_connected_apps_and_takes_a_key_back_after_Really_and_a_member_can_do_neither()
    {
        await using var w = await World.CreateAsync(World.Two);
        const string list = "/settings/connected-apps";
        var empty = await w.Kit.VisitAsync(list, w.Admin.Who);
        Assert.Equal(HttpStatusCode.OK, empty.Response.StatusCode);
        Assert.Contains("No app is connected.", StartAppKit.Plain(empty.Html));

        var (key, _) = await w.ConnectAsync();
        var id = await w.Db.ScalarAsync<Guid>("select id from connected_apps");
        var (page, html) = await w.Kit.VisitAsync(list, w.Admin.Who);
        var text = StartAppKit.Plain(html);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        foreach (var part in new[] { "Connected apps", "Calendar", "https://cal.example", "demo.read", "Connected" }) Assert.Contains(part, text);
        Assert.Contains($"href=\"{list}/{id}/revoke\"", html);
        Assert.DoesNotContain(key, html);                                                       // never a key
        Assert.DoesNotContain(ConnectRules.Hash(key), html);                                    // not even its hash
        Assert.Contains($"href=\"{list}\"", (await w.Kit.VisitAsync("/settings/connections", w.Admin.Who)).Html);   // an area under Connections (decision 488)

        // who: a member sees and does nothing; an app without connect has no such page
        var member = await w.Kit.AddPersonAsync("mia", "member");
        foreach (var url in new[] { list, $"{list}/{id}/revoke" })
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(url, member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync($"{list}/{id}/revoke", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.VisitAsync(list, null)).Response.StatusCode);
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));

        // the question names the app and what happens (a dialog page, DIALOG-01)
        var question = await w.Kit.VisitAsync($"{list}/{id}/revoke", w.Admin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("Take back the key of this app?", StartAppKit.Plain(question.Html));
        Assert.Contains("Calendar", question.Html);
        Assert.Contains("name=\"_confirms\" value=\"connect.revoke\"", question.Html);        // the button is the confirmation (decision 465)
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync($"{list}/{Guid.NewGuid()}/revoke", w.Admin.Who)).Response.StatusCode);

        // a post that does not name the purpose gets "Really?" on the same page, and nothing is revoked
        var presses = await w.PressesAsync();
        var needed = await w.Kit.SendFormAsync($"{list}/{id}/revoke", w.Admin.Who);
        Assert.True(StartAppKit.IsReally(needed.Response, needed.Html), needed.Html);
        Assert.Null(needed.Response.Headers.Location);
        Assert.DoesNotContain("/confirm", needed.Html);
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(presses, await w.PressesAsync());

        // one press is enough (AUTH-15): the button of the question posts the form with the purpose, the server runs the revoke at once, the key stops, the press is counted once, the history says who took which app back
        var done = await w.Kit.PressReallyAsync(w.Admin.Who, needed.Html);
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal(list, StartAppKit.Location(done.Response));
        Assert.Equal(presses + 1, await w.PressesAsync());
        Assert.Null(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync(key)).StatusCode);
        Assert.Contains("connect.revoke | root | Calendar (https://cal.example)", await w.HistoryAsync());
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where key_hash is null and revoked_at is not null"));
        var after = await w.Kit.VisitAsync(list, w.Admin.Who);
        Assert.Contains("Taken back", StartAppKit.Plain(after.Html));
        Assert.DoesNotContain("/revoke\"", after.Html);                                         // nothing left to take back
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync($"{list}/{id}/revoke", w.Admin.Who)).Response.StatusCode);

        // a second post for the same app, pressed, takes nothing back (nothing to take back) and leaves no press line; the app is connected again by connecting
        Assert.Equal(list, StartAppKit.Location((await w.Kit.SendFormAsync($"{list}/{id}/revoke", w.Admin.Who, (StepUpRule.ButtonField, "connect.revoke"))).Response));
        Assert.Equal(presses + 1, await w.PressesAsync());
        var (again, _) = await w.ConnectAsync();
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(again, "demo.read", World.Ct));
        Assert.Contains("Connected", StartAppKit.Plain((await w.Kit.VisitAsync(list, w.Admin.Who)).Html));

        // the German page
        var hans = await w.Kit.AddRealPersonAsync("hans", "admin", language: "de");
        Assert.Contains("Verbundene Apps", StartAppKit.Plain((await w.Kit.VisitAsync(list, hans.Who, "de")).Html));
    }

    [Fact]
    public async Task The_id_the_app_gives_for_the_hub_is_shown_kept_with_its_key_replaced_when_it_connects_again_and_a_bad_one_is_an_error_page()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = [..World.Two.Scopes, ConnectScope.Tools] });
        var p = Pkce.New();
        var url = w.Url(p) + "&client_id=ai";
        var (open, html) = await w.OpenAsync(url);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Contains("ai", StartAppKit.Plain(html));
        Assert.Contains("Id at the hub", StartAppKit.Plain(html));
        var code = await w.CodeAsync(url);
        Assert.Equal("ai", await w.Db.ScalarAsync<string>("select client_id from connect_codes"));
        var (status, body, _) = await w.ExchangeAsync(code, p.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("ai", await w.Db.ScalarAsync<string>("select client_id from connected_apps"));
        // the address of this app the grant named (the iss that went back to the asking app) is kept with the key: the audience of the hub's statements is compared with it (decision 352)
        var named = await w.Db.ScalarAsync<string>("select base_url from connect_codes");
        Assert.Equal(named, await w.Db.ScalarAsync<string>("select base_url from connected_apps"));
        Assert.Equal(named, ConnectRules.OriginOf(named));
        Assert.Equal(named, (await w.Kit.App.Services.GetRequiredService<ConnectedApps>().FindAsync(JsonDocument.Parse(body).RootElement.GetProperty("key").GetString(), World.Ct))!.BaseUrl);
        Assert.Equal("ai", (await w.Kit.App.Services.GetRequiredService<ConnectedApps>().FindAsync(JsonDocument.Parse(body).RootElement.GetProperty("key").GetString(), World.Ct))!.ClientId);

        // connecting again without an id forgets it: the id belongs to the key, and a key without one cannot use the hub's statements (the key itself is kept)
        var key1 = JsonDocument.Parse(body).RootElement.GetProperty("key").GetString()!;
        var (key2, again) = await w.ConnectAsync(hold: key1);
        Assert.Null(key2);
        Assert.True(again.GetProperty("keyKept").GetBoolean());
        Assert.Null(await w.Db.ScalarAsync<string?>("select client_id from connected_apps"));
        Assert.Null((await w.Kit.App.Services.GetRequiredService<ConnectedApps>().FindAsync(key1, World.Ct))!.ClientId);

        // a bad id is an error page here, never a redirect
        var bad = await w.OpenAsync(w.Url(Pkce.New()) + "&client_id=Not%20An%20Id");
        Assert.Equal(HttpStatusCode.BadRequest, bad.Response.StatusCode);
        Assert.Contains("client_id", bad.Html);
    }

    [Fact]
    public async Task An_app_that_does_not_offer_connect_has_no_list_of_connected_apps()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync("/settings/connected-apps", w.Admin.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync($"/settings/connected-apps/{Guid.NewGuid()}/revoke", w.Admin.Who)).Response.StatusCode);
        Assert.DoesNotContain("/settings/connected-apps", (await w.Kit.VisitAsync("/settings", w.Admin.Who)).Html);
    }

    [Fact]
    public async Task An_app_may_add_fields_to_the_answer_but_never_change_the_ones_of_the_protocol()
    {
        var extra = new ConnectOptions
        {
            Scopes = World.Two.Scopes,
            Extra = app => new Dictionary<string, JsonNode?>
            {
                ["client"] = new JsonObject { ["name"] = app.Name },
                ["key"] = "not-the-key", ["appId"] = "x", ["scopes"] = new JsonArray(), ["base"] = "https://evil.example",
                ["signin"] = new JsonObject { ["issuer"] = "https://hub.example" },
            },
        };
        await using var w = await World.CreateAsync(extra);
        var (key, answer) = await w.ConnectAsync();
        Assert.Equal(["appId", "scopes", "key", "base", "signin", "client"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.StartsWith("cak_", key);
        Assert.Equal("Calendar", answer.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("http://localhost", answer.GetProperty("base").GetString());
        Assert.Equal("https://hub.example", answer.GetProperty("signin").GetProperty("issuer").GetString());
        // a hook that throws costs the app nothing: the answer has the fields of the protocol
        await using var v = await World.CreateAsync(new ConnectOptions { Scopes = World.Two.Scopes, Extra = _ => throw new InvalidOperationException("boom") });
        var (key2, answer2) = await v.ConnectAsync();
        Assert.Equal(["appId", "scopes", "key", "base", "signin"], answer2.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.NotNull(key2);
    }

    // ---- the hooks of the granter: ExtraForAsync and OnChanged (decision 380) ----

    private sealed record Change(string Origin, string[] Before, string[] After);

    private static ConnectOptions Watching(List<Change> seen, bool[]? fail = null) => new()
    {
        Scopes = World.Two.Scopes,
        OnChanged = async (tx, app, before, after, ct) =>
        {
            await tx.ExecAsync("select 1", ct);                        // the transaction is open and usable
            seen.Add(new Change(app.Origin, [.. before], [.. after]));
            if (fail is { Length: > 0 } && fail[0]) throw new InvalidOperationException("boom");
        },
    };

    [Fact]
    public async Task OnChanged_is_called_once_for_a_first_grant_a_widened_grant_a_narrowed_one_an_unlink_and_a_revoke_and_not_when_the_rights_stay_the_same()
    {
        var seen = new List<Change>();
        await using var w = await World.CreateAsync(Watching(seen));
        var (key, _) = await w.ConnectAsync();
        var first = Assert.Single(seen);
        Assert.Equal("https://cal.example", first.Origin);
        Assert.Empty(first.Before);
        Assert.Equal(["demo.read"], first.After);

        // a kept key and one right added: before and after differ
        var (kept, _) = await w.ConnectAsync(want: "demo.read,demo.write", hold: key, ticks: [("scope_demo.write", "1")]);
        Assert.Null(kept);
        Assert.Equal(2, seen.Count);
        Assert.Equal(["demo.read"], seen[1].Before);
        Assert.Equal(["demo.read", "demo.write"], seen[1].After);

        // a kept key and nothing new: the rights stay, no call
        await w.ConnectAsync(hold: key);
        Assert.Equal(2, seen.Count);

        // a new key that narrows the rights is a change
        var (narrow, _) = await w.ConnectAsync(newKey: true);
        Assert.NotNull(narrow);
        Assert.Equal(3, seen.Count);
        Assert.Equal(["demo.read", "demo.write"], seen[2].Before);
        Assert.Equal(["demo.read"], seen[2].After);

        // a new key with the same rights is not
        var (same, _) = await w.ConnectAsync(newKey: true);
        Assert.NotNull(same);
        Assert.Equal(3, seen.Count);

        // the app unlinks itself; a second try has nothing to change
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(same)).StatusCode);
        Assert.Equal(4, seen.Count);
        Assert.Equal(["demo.read"], seen[3].Before);
        Assert.Empty(seen[3].After);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.UnlinkAsync(same)).StatusCode);
        Assert.Equal(4, seen.Count);

        // a taken-back key held no rights, so connecting again adds them; then the administrator takes the key back
        var (again, _) = await w.ConnectAsync();
        Assert.NotNull(again);
        Assert.Equal(5, seen.Count);
        Assert.Empty(seen[4].Before);
        var id = await w.Db.ScalarAsync<Guid>("select id from connected_apps");
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync($"/settings/connected-apps/{id}/revoke", w.Admin.Who, (StepUpRule.ButtonField, "connect.revoke"))).Response.StatusCode);
        Assert.Equal(6, seen.Count);
        Assert.Equal(["demo.read"], seen[5].Before);
        Assert.Empty(seen[5].After);
    }

    [Fact]
    public async Task A_throwing_OnChanged_undoes_the_revoke_the_unlink_and_the_exchange_and_leaves_no_half_state()
    {
        var seen = new List<Change>();
        var fail = new[] { false };
        await using var w = await World.CreateAsync(Watching(seen, fail));
        var (key, _) = await w.ConnectAsync();
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        var id = await w.Db.ScalarAsync<Guid>("select id from connected_apps");
        fail[0] = true;

        // the administrator's revoke: the key and the rights stay, the history has no line, and the press is given back with the rest (no stepup.confirmed line)
        var revoke = await w.Kit.SendFormAsync($"/settings/connected-apps/{id}/revoke", w.Admin.Who, (StepUpRule.ButtonField, "connect.revoke"));
        Assert.NotEqual(HttpStatusCode.SeeOther, revoke.Response.StatusCode);
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.DoesNotContain("connect.revoke", await w.HistoryAsync());
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is not null"));

        // the unlink: the same
        var unlink = await w.UnlinkAsync(key);
        Assert.NotEqual(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.DoesNotContain("connect.unlink", await w.HistoryAsync());

        // a widening exchange: the app keeps its old rights and its key, and no exchange line is written
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce, want: "demo.read,demo.write"), ("scope_demo.write", "1"));
        var (status, _, _) = await w.ExchangeAsync(code, pkce.Verifier, Return, keyKeep: "1", bearer: key);
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal(["demo.read"], (await apps.CheckAsync(key, "demo.read", World.Ct))!.Scopes);
        Assert.Null(await apps.CheckAsync(key, "demo.write", World.Ct));

        // and once the hook works again, the same revoke goes through
        fail[0] = false;
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync($"/settings/connected-apps/{id}/revoke", w.Admin.Who, (StepUpRule.ButtonField, "connect.revoke"))).Response.StatusCode);
        Assert.Null(await apps.CheckAsync(key, "demo.read", World.Ct));
    }

    [Fact]
    public async Task ExtraForAsync_is_used_before_the_other_hooks_and_a_failure_of_it_still_gives_the_key()
    {
        var seen = new List<bool>();
        var options = new ConnectOptions
        {
            Scopes = World.Two.Scopes,
            ExtraForAsync = async (app, made, ct) =>
            {
                await Task.Yield();
                seen.Add(made);
                return new Dictionary<string, JsonNode?> { ["ai"] = new JsonObject { ["made"] = made }, ["key"] = "not-the-key" };
            },
            ExtraFor = (_, _) => throw new InvalidOperationException("ExtraForAsync is used instead"),
            Extra = _ => throw new InvalidOperationException("ExtraForAsync is used instead"),
        };
        await using var w = await World.CreateAsync(options);
        var (key, a1) = await w.ConnectAsync();
        Assert.True(a1.GetProperty("ai").GetProperty("made").GetBoolean());
        Assert.Equal(["appId", "scopes", "key", "base", "signin", "ai"], a1.EnumerateObject().Select(p => p.Name).ToArray());       // the reserved name `key` of the hook is ignored
        Assert.StartsWith("cak_", a1.GetProperty("key").GetString());
        var (kept, a2) = await w.ConnectAsync(hold: key);
        Assert.Null(kept);
        Assert.False(a2.GetProperty("ai").GetProperty("made").GetBoolean());
        Assert.Equal([true, false], seen);

        // a failure of the hook costs the app nothing
        await using var v = await World.CreateAsync(new ConnectOptions { Scopes = World.Two.Scopes, ExtraForAsync = (_, _, _) => throw new InvalidOperationException("boom") });
        var (key2, answer2) = await v.ConnectAsync();
        Assert.NotNull(key2);
        Assert.Equal(["appId", "scopes", "key", "base", "signin"], answer2.EnumerateObject().Select(p => p.Name).ToArray());
        await using var x = await World.CreateAsync(new ConnectOptions { Scopes = World.Two.Scopes, ExtraForAsync = async (_, _, _) => { await Task.Yield(); throw new InvalidOperationException("late"); } });
        Assert.NotNull((await x.ConnectAsync()).Key);
    }

    [Fact]
    public async Task A_replayed_code_that_takes_the_key_back_calls_OnChanged_like_an_unlink()
    {
        var seen = new List<Change>();
        await using var w = await World.CreateAsync(Watching(seen));
        var pkce = Pkce.New();
        var code = await w.CodeAsync(w.Url(pkce));
        var (status, body, _) = await w.ExchangeAsync(code, pkce.Verifier, Return);
        Assert.Equal(HttpStatusCode.OK, status);
        var key = JsonDocument.Parse(body).RootElement.GetProperty("key").GetString()!;
        Assert.Single(seen);
        var (again, _, _) = await w.ExchangeAsync(code, pkce.Verifier, Return);       // the same code, with its verifier and return address: a replay
        Assert.Equal(HttpStatusCode.BadRequest, again);
        Assert.Null(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(2, seen.Count);
        Assert.Equal(["demo.read"], seen[1].Before);
        Assert.Empty(seen[1].After);
    }

    [Fact]
    public async Task A_revoke_and_an_unlink_wait_for_the_lock_of_the_origin_that_an_exchange_holds()
    {
        var seen = new List<Change>();
        await using var w = await World.CreateAsync(Watching(seen));
        var (key, _) = await w.ConnectAsync();
        await using var conn = await w.Db.Data.OpenConnectionAsync(World.Ct);
        await using var tx = await conn.BeginTransactionAsync(World.Ct);
        await using (var lk = conn.Cmd(tx, "select pg_advisory_xact_lock(hashtextextended(lower($1), 0))", "https://cal.example")) await lk.ExecuteNonQueryAsync(World.Ct);
        var unlink = w.UnlinkAsync(key);
        await Task.Delay(1500, World.Ct);
        Assert.False(unlink.IsCompleted);                                                // it waits for the one lock of the origin, like an exchange does
        Assert.Single(seen);
        await tx.CommitAsync(World.Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await unlink).StatusCode);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public async Task A_timeout_or_cancellation_inside_ExtraForAsync_still_gives_the_key()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = World.Two.Scopes, ExtraForAsync = (_, _, _) => throw new TaskCanceledException("the hook's own timeout") });
        var (key, answer) = await w.ConnectAsync();
        Assert.NotNull(key);
        Assert.Equal(["appId", "scopes", "key", "base", "signin"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
    }

    [Fact]
    public async Task A_throwing_OnChanged_on_an_unlink_answers_a_problem_json_500_and_keeps_the_key()
    {
        var fail = new[] { true };
        await using var w = await World.CreateAsync(Watching([], fail));
        fail[0] = false;
        var (key, _) = await w.ConnectAsync();
        fail[0] = true;
        var r = await w.UnlinkAsync(key);
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.StartsWith("application/json", r.Content.Headers.ContentType!.ToString());
        Assert.Equal("server_error", World.ErrorCode(await r.Content.ReadAsStringAsync(World.Ct)));
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
    }

    // ---- extras: the hub's sign-in addresses travel with the code (decision 405) ----

    private static ConnectOptions Hub(List<ConnectGrant>? seen = null, Func<ConnectGrant, SqlTx, Task>? inside = null, Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, string?>? check = null) => new()
    {
        Scopes = World.Two.Scopes,
        Extras = ConnectExtra.Signin,
        CheckExtras = check,
        OnGranted = async (tx, grant, ct) =>
        {
            if (inside is not null) await inside(grant, tx);
            seen?.Add(grant);
            return new Dictionary<string, JsonNode?> { ["signin"] = new JsonObject { ["issuer"] = "https://hub.example", ["clientId"] = "cal", ["clientSecret"] = "s3cret-of-the-client", ["roles"] = grant.Extras.GetValueOrDefault("signin_roles") } };
        },
    };

    private static string Extras(string url, params (string Name, string Value)[] extras) =>
        url + string.Concat(extras.Select(e => "&" + e.Name + "=" + Uri.EscapeDataString(e.Value)));

    [Fact]
    public async Task The_extras_are_shown_stored_with_the_code_and_given_to_the_hook_inside_the_transaction_of_the_exchange()
    {
        var seen = new List<ConnectGrant>();
        var visible = new List<long>();
        await using var w = await World.CreateAsync(Hub(seen, inside: async (grant, tx) => visible.Add((await tx.QueryAsync("select count(*) from connected_apps where id = $1", r => r.GetInt64(0), World.Ct, grant.App.Id)).Single())));
        var pkce = Pkce.New();
        var url = Extras(w.Url(pkce, want: "demo.read"), ("signin_redirect", "https://cal.example/oidc/callback"), ("signin_post_logout", "https://cal.example/"), ("signin_backchannel_logout", "https://cal.example/oidc/logout"), ("signin_roles", "admin,member"));
        var (page, html) = await w.OpenAsync(url);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("/oidc/callback", html);
        Assert.Contains("/oidc/logout", html);
        Assert.Contains("admin,member", html);
        var code = await w.CodeAsync(url);
        var stored = await w.Db.ScalarAsync<string>("select extras::text from connect_codes");
        var json = JsonDocument.Parse(stored).RootElement;
        Assert.Equal("https://cal.example/oidc/callback", json.GetProperty("signin_redirect").GetString());
        Assert.Equal("admin,member", json.GetProperty("signin_roles").GetString());
        Assert.DoesNotContain(code, stored);
        Assert.Empty(seen);                                           // nothing runs before the exchange: the hook is not asked at Allow
        var (status, body, _) = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, status);
        var grant = Assert.Single(seen);
        Assert.Equal(ConnectGrant.Consent, grant.Via);
        Assert.True(grant.KeyMade);
        Assert.Equal(w.Admin.Id, grant.GrantedBy);
        Assert.Equal("https://cal.example", grant.App.Origin);
        Assert.Equal("https://cal.example/oidc/logout", grant.Extras["signin_backchannel_logout"]);
        Assert.Equal(4, grant.Extras.Count);
        Assert.Equal([1L], visible);                                  // the row of the app is visible to the hook: it runs in the transaction that made it
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.Equal("cal", answer.GetProperty("signin").GetProperty("clientId").GetString());
        Assert.Equal("admin,member", answer.GetProperty("signin").GetProperty("roles").GetString());
        Assert.StartsWith("cak_", answer.GetProperty("key").GetString());
    }

    [Fact]
    public async Task Bad_extras_are_an_error_page_here_and_never_a_redirect_nor_a_code()
    {
        await using var w = await World.CreateAsync(Hub(check: (want, extras) => extras.ContainsKey("signin_redirect") ? null : "signin_redirect is needed."));
        var pkce = Pkce.New();
        var good = ("signin_redirect", "https://cal.example/cb");
        foreach (var bad in new[]
        {
            Extras(w.Url(pkce), ("signin_redirect", "https://evil.example/cb")),                                          // another origin than return
            Extras(w.Url(pkce), ("signin_redirect", "http://cal.example/cb")),                                           // plain http to a name
            Extras(w.Url(pkce), good, ("signin_post_logout", "https://cal.example/#x")),                                  // a fragment
            Extras(w.Url(pkce), good, ("signin_backchannel_logout", "https://cal.example:9/hook")),                       // another port
            Extras(w.Url(pkce), good, ("signin_roles", "Admin")),                                                         // not a role key
            Extras(w.Url(pkce), good, ("signin_roles", "admin,admin")),
            Extras(w.Url(pkce), ("signin_roles", "admin")),                                                              // the granter's own check: no redirect
        })
        {
            var (response, html) = await w.OpenAsync(bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain("refresh", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("evil.example/cb\"", html);
            var (postResponse, postHtml) = await w.AllowAsync(bad);
            Assert.Equal(HttpStatusCode.BadRequest, postResponse.StatusCode);
            Assert.DoesNotContain("http-equiv=\"refresh\"", postHtml);
        }
        Assert.Equal(0, await w.CodesAsync());
        // a value given twice counts as not given: nobody hides a second address behind the first
        var twice = w.Url(pkce) + "&signin_redirect=" + Uri.EscapeDataString("https://cal.example/cb") + "&signin_redirect=" + Uri.EscapeDataString("https://evil.example/cb");
        Assert.Equal(HttpStatusCode.BadRequest, (await w.OpenAsync(twice)).Response.StatusCode);             // here: not given, so the granter's check says it is needed
    }

    [Fact]
    public async Task An_extra_that_the_granter_does_not_declare_is_ignored_as_before()
    {
        await using var w = await World.CreateAsync(World.Two);
        var pkce = Pkce.New();
        var url = Extras(w.Url(pkce), ("signin_redirect", "https://evil.example/cb"), ("signin_roles", "BAD ROLE"));
        Assert.Equal(HttpStatusCode.OK, (await w.OpenAsync(url)).Response.StatusCode);
        var code = await w.CodeAsync(url);
        Assert.Null(await w.Db.ScalarAsync<string?>("select extras::text from connect_codes"));
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(code, pkce.Verifier)).Status);
    }

    [Fact]
    public async Task A_hook_that_throws_inside_the_exchange_undoes_it_and_the_code_can_be_tried_again()
    {
        var fail = new[] { true };
        await using var w = await World.CreateAsync(Hub(inside: (_, tx) => fail[0] ? throw new InvalidOperationException("boom") : Task.CompletedTask));
        var pkce = Pkce.New();
        var code = await w.CodeAsync(Extras(w.Url(pkce), ("signin_redirect", "https://cal.example/cb")));
        var failed = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.StartsWith("application/json", failed.Response.Content.Headers.ContentType!.ToString());
        Assert.Equal("server_error", World.ErrorCode(failed.Body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));        // no key
        Assert.False(await w.Db.ScalarAsync<bool>("select used from connect_codes"));               // the code is as it was
        Assert.DoesNotContain("connect.exchange", await w.HistoryAsync());
        fail[0] = false;
        var again = await w.ExchangeAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    // ---- the install grant (decision 405) ----

    private sealed class Codes
    {
        public const string Good = "jos_inst_goodcodegoodcodegoodcodegood";
        public readonly Dictionary<string, (string Origin, bool Expired)> Made = new() { [Good] = ("https://inst.example", false) };
        public readonly HashSet<string> Used = [];
        public readonly List<ConnectInstallCall> Calls = [];
        public IReadOnlyList<string> Scopes = ["demo.read"];
        public IReadOnlyDictionary<string, string>? Extras = new Dictionary<string, string> { ["signin_redirect"] = "https://inst.example/cb", ["signin_roles"] = "admin" };
        public string? Base = "https://hub.example";
        public string? Name = "Installed";
        public string? ClientId = "inst-app";
        public bool RefuseExisting;

        public ConnectOptions Options(List<ConnectGrant>? seen = null, List<Change>? changed = null) => new()
        {
            Scopes = World.Two.Scopes,
            Extras = ConnectExtra.Signin,
            Install = async (tx, call, ct) =>
            {
                await tx.ExecAsync("select 1", ct);                              // the transaction is open and usable
                Calls.Add(call);
                if (!Made.TryGetValue(call.Code, out var made)) return ConnectInstallResult.Refused();          // a code nobody made
                if (!Used.Add(call.Code)) return ConnectInstallResult.Refused(true, "used");
                if (made.Expired) return ConnectInstallResult.Refused(true, "expired");
                if (made.Origin != call.Origin) return ConnectInstallResult.Refused(true, "origin");             // burnt, like a wrong verifier
                if (RefuseExisting && call.Existing is not null) { return ConnectInstallResult.Refused(true, "already linked"); }
                return ConnectInstallResult.Granted(new ConnectInstallGrant(Scopes, Name, ClientId, Base, Extras));
            },
            OnChanged = (tx, app, before, after, ct) => { changed?.Add(new Change(app.Origin, [.. before], [.. after])); return ValueTask.CompletedTask; },
            OnGranted = (tx, grant, ct) =>
            {
                seen?.Add(grant);
                return ValueTask.FromResult<IReadOnlyDictionary<string, JsonNode?>?>(new Dictionary<string, JsonNode?> { ["signin"] = new JsonObject { ["issuer"] = "https://hub.example", ["clientId"] = "inst-app", ["clientSecret"] = "s3cret-of-the-client" } });
            },
        };
    }

    [Fact]
    public async Task An_install_grant_makes_a_fresh_key_with_the_rights_of_the_hook_and_runs_the_hooks_inside_the_transaction()
    {
        var codes = new Codes();
        var seen = new List<ConnectGrant>();
        var changed = new List<Change>();
        await using var w = await World.CreateAsync(codes.Options(seen, changed));
        var (status, body, response) = await w.InstallAsync(Codes.Good);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["appId", "scopes", "key", "base", "signin"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        var key = answer.GetProperty("key").GetString()!;
        Assert.StartsWith("cak_", key);
        Assert.Equal(["demo.read"], answer.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("https://hub.example", answer.GetProperty("base").GetString());               // the address the hook named
        Assert.Equal("inst-app", answer.GetProperty("signin").GetProperty("clientId").GetString());
        // the key works at the app's own door, with the scope the hook granted and no other
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.Null(await apps.CheckAsync(key, "demo.write", World.Ct));
        var row = Assert.Single(await w.Db.Data.QueryAsync("select origin, name, client_id, base_url, granted_by is null, key_hash, return_uri from connected_apps", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetString(5), r.GetString(6)), World.Ct));
        Assert.Equal(("https://inst.example", "Installed", "inst-app", "https://hub.example", true, ConnectRules.Hash(key), "https://inst.example"), row);
        // the hooks: the hook of the install saw the call, OnChanged the first rights, OnGranted the grant with its extras
        var call = Assert.Single(codes.Calls);
        Assert.Equal(("https://inst.example", Codes.Good), (call.Origin, call.Code));
        Assert.Null(call.Existing);
        var change = Assert.Single(changed);
        Assert.Equal("https://inst.example", change.Origin);
        Assert.Empty(change.Before);
        Assert.Equal(["demo.read"], change.After);
        var grant = Assert.Single(seen);
        Assert.Equal((ConnectGrant.Install, true, null), (grant.Via, grant.KeyMade, grant.GrantedBy));
        Assert.Equal("admin", grant.Extras["signin_roles"]);
        // the history has a line without the code or the key; the exchange wrote no row of a connect code
        var history = await w.HistoryAsync();
        Assert.Contains("connect.installed | (connect) | Installed (https://inst.example) scopes=demo.read", history);
        Assert.DoesNotContain(Codes.Good, history);
        Assert.DoesNotContain(key, history);
        Assert.Equal(0, await w.CodesAsync());
        var everything = w.Kit.Logs.All + "\n" + history;
        Assert.DoesNotContain(key, everything);
        Assert.DoesNotContain(Codes.Good, everything);
    }

    [Fact]
    public async Task An_install_grant_is_refused_when_the_granter_has_no_install_hook_and_nothing_is_counted()
    {
        await using var w = await World.CreateAsync(World.Two);
        for (var i = 0; i < 25; i++)
        {
            var (status, body, _) = await w.InstallAsync(Codes.Good);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("unsupported_grant_type", World.ErrorCode(body));                          // not a wrong try: nothing was compared
        }
        var pkce = Pkce.New();
        Assert.Equal(HttpStatusCode.OK, (await w.ExchangeAsync(await w.CodeAsync(w.Url(pkce)), pkce.Verifier)).Status);          // the address is not locked
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from account_audit where event like 'connect.install%'"));
        // another grant type is no install either
        await using var v = await World.CreateAsync(new Codes().Options());
        Assert.Equal("unsupported_grant_type", World.ErrorCode((await v.InstallAsync(Codes.Good, grant: "authorization_code")).Body));
        Assert.Equal("unsupported_grant_type", World.ErrorCode((await v.InstallAsync(Codes.Good, grant: 1)).Body));
    }

    [Fact]
    public async Task An_install_body_that_is_not_one_is_an_invalid_request_that_asks_nothing_and_counts_nothing()
    {
        var codes = new Codes();
        await using var w = await World.CreateAsync(codes.Options());
        foreach (var (code, origin) in new (string?, string?)[]
        {
            (null, "https://inst.example"), (Codes.Good, null), ("", "https://inst.example"), (new string('x', 201), "https://inst.example"),
            (Codes.Good, "https://inst.example/"), (Codes.Good, "https://INST.example"), (Codes.Good, "http://inst.example"), (Codes.Good, "https://inst.example/path"), (Codes.Good, "https://" + "u" + At + "inst.example"),
            (Codes.Good, "inst.example"), (Codes.Good, "https://inst.example#x"), (Codes.Good, "https://*.example"),
        })
        {
            var (status, body, _) = await w.InstallAsync(code, origin);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("invalid_request", World.ErrorCode(body));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await w.InstallAsync(null, raw: "not json")).Status);
        Assert.Empty(codes.Calls);                                    // the hook was never asked
        Assert.Equal(HttpStatusCode.OK, (await w.InstallAsync(Codes.Good)).Status);            // and the address is not locked
    }

    [Fact]
    public async Task A_wrong_used_expired_or_foreign_install_code_is_refused_counted_and_a_replay_makes_nothing()
    {
        var codes = new Codes();
        codes.Made["jos_inst_expired"] = ("https://inst.example", true);
        codes.Made["jos_inst_foreign"] = ("https://other.example", false);
        await using var w = await World.CreateAsync(codes.Options());
        // a code nobody made: refused and no line in the history (an attacker would only fill it)
        var nobody = await w.InstallAsync("jos_inst_nobody-made-this");
        Assert.Equal(HttpStatusCode.BadRequest, nobody.Status);
        Assert.Equal("invalid_grant", World.ErrorCode(nobody.Body));
        Assert.DoesNotContain("connect.failed", await w.HistoryAsync());
        // expired, and a code made for another origin (it is burnt): refused with a line that says why, never the code
        Assert.Equal("invalid_grant", World.ErrorCode((await w.InstallAsync("jos_inst_expired")).Body));
        Assert.Equal("invalid_grant", World.ErrorCode((await w.InstallAsync("jos_inst_foreign")).Body));
        var history = await w.HistoryAsync();
        Assert.Contains("connect.failed | (connect) | install: expired", history);
        Assert.Contains("connect.failed | (connect) | install: origin", history);
        Assert.DoesNotContain("jos_inst_", history);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Equal("invalid_grant", World.ErrorCode((await w.InstallAsync("jos_inst_foreign", "https://other.example")).Body));                  // burnt: even for the right origin now
        // the good code, once; a replay is refused and makes nothing: the key stays the one it was
        var first = await w.InstallAsync(Codes.Good);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var key = JsonDocument.Parse(first.Body).RootElement.GetProperty("key").GetString()!;
        var replay = await w.InstallAsync(Codes.Good);
        Assert.Equal(HttpStatusCode.BadRequest, replay.Status);
        Assert.Equal("invalid_grant", World.ErrorCode(replay.Body));
        Assert.DoesNotContain("key", replay.Body.Replace("\"error\"", ""), StringComparison.Ordinal);
        Assert.NotNull(await w.Kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(key, "demo.read", World.Ct));
        // wrong tries are limited per address before anything is compared, as for the other exchange
        var last = HttpStatusCode.BadRequest;
        var tries = 0;
        for (; tries < 40 && last != HttpStatusCode.TooManyRequests; tries++) last = (await w.InstallAsync("jos_inst_wrong-" + tries)).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        var blocked = await w.InstallAsync(Codes.Good);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("rate_limited", World.ErrorCode(blocked.Body));
        Assert.True(int.Parse(blocked.Response.Headers.GetValues("Retry-After").Single()) >= 1);
        var calls = codes.Calls.Count;
        await w.InstallAsync(Codes.Good);
        Assert.Equal(calls, codes.Calls.Count);                       // not even asked while the address is locked
        // the same lock holds for the other grant: it is one door
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.ExchangeAsync("x", "y")).Status);
    }

    [Fact]
    public async Task An_install_grant_always_makes_a_fresh_key_the_old_one_stops_and_the_hook_sees_the_live_connection()
    {
        var codes = new Codes();
        codes.Made["jos_inst_second-code-second-code-xx"] = ("https://inst.example", false);
        var changed = new List<Change>();
        await using var w = await World.CreateAsync(codes.Options(changed: changed));
        var old = JsonDocument.Parse((await w.InstallAsync(Codes.Good)).Body).RootElement.GetProperty("key").GetString()!;
        // a bearer key and the marker are not proof here: an install never keeps a key
        var again = await w.InstallAsync("jos_inst_second-code-second-code-xx", bearer: old);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        var key = JsonDocument.Parse(again.Body).RootElement.GetProperty("key").GetString()!;
        Assert.NotEqual(old, key);
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(old, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Equal("https://inst.example", codes.Calls[1].Existing!.Origin);                     // the hook could refuse a takeover ...
        Assert.Single(changed);                                                                  // ... and the rights did not change, so OnChanged ran once only
        // ... and when it does, the key stays
        codes.RefuseExisting = true;
        codes.Made["jos_inst_third-code-third-code-xxx"] = ("https://inst.example", false);
        var refused = await w.InstallAsync("jos_inst_third-code-third-code-xxx");
        Assert.Equal("invalid_grant", World.ErrorCode(refused.Body));
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        // an install revokes like any key: the app unlinks itself with it
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key)).StatusCode);
    }

    [Fact]
    public async Task An_install_grant_the_rules_cannot_use_is_undone_and_never_leaves_a_key()
    {
        foreach (var spoil in new Action<Codes>[]
        {
            c => c.Scopes = ["not.declared"],                                                       // no right this app declares
            c => c.Scopes = [],
            c => c.Extras = new Dictionary<string, string> { ["undeclared"] = "x" },                // an extra nobody declared
            c => c.Extras = new Dictionary<string, string> { ["signin_redirect"] = "https://evil.example/cb" },       // not on the origin of the app
            c => c.Extras = new Dictionary<string, string> { ["signin_roles"] = "Admin" },
            c => c.Base = "http://hub.example",                                                      // this app's own address must be https
            c => c.Name = "bad\nname",
            c => c.ClientId = "Bad Id",
        })
        {
            var codes = new Codes();
            spoil(codes);
            await using var w = await World.CreateAsync(codes.Options());
            var (status, body, _) = await w.InstallAsync(Codes.Good);
            Assert.Equal(HttpStatusCode.InternalServerError, status);
            Assert.Equal("server_error", World.ErrorCode(body));
            Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
            Assert.DoesNotContain("connect.installed", await w.HistoryAsync());
        }
        // an address of the granter that does not come from the hook is the one the request came to; plain http to a name is no address for a key
        var plain = new Codes { Base = null };
        await using var v = await World.CreateAsync(plain.Options());
        Assert.Equal(HttpStatusCode.OK, (await v.InstallAsync(Codes.Good)).Status);              // the test host answers on http://localhost: this machine
        Assert.Equal("http://localhost", await v.Db.ScalarAsync<string>("select base_url from connected_apps"));
        // unknown rights are dropped, the known ones stay
        var mixed = new Codes { Scopes = ["demo.write", "no.such", "demo.write"] };
        await using var m = await World.CreateAsync(mixed.Options());
        var answer = JsonDocument.Parse((await m.InstallAsync(Codes.Good)).Body).RootElement;
        Assert.Equal(["demo.write"], answer.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task A_hook_that_throws_in_an_install_undoes_it_and_the_hooks_own_writes()
    {
        var throwing = new Codes().Options() with { OnGranted = (_, _, _) => throw new InvalidOperationException("boom") };
        await using var w = await World.CreateAsync(throwing);
        var (status, body, _) = await w.InstallAsync(Codes.Good);
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Equal("server_error", World.ErrorCode(body));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        var hookFails = new Codes().Options() with { Install = (_, _, _) => throw new InvalidOperationException("boom") };
        await using var v = await World.CreateAsync(hookFails);
        Assert.Equal(HttpStatusCode.InternalServerError, (await v.InstallAsync(Codes.Good)).Status);
        // a refusal of the hook is not a failure: what it wrote is committed (a burnt code stays burnt)
        var wrote = new Codes().Options() with
        {
            Install = async (tx, call, ct) =>
            {
                await tx.ExecAsync("insert into account_audit (at, user_name, event, ip, detail) values (now(), 'hook', 'hook.burnt', null, null)", ct);
                return ConnectInstallResult.Refused(true, "burnt");
            },
        };
        await using var x = await World.CreateAsync(wrote);
        Assert.Equal("invalid_grant", World.ErrorCode((await x.InstallAsync(Codes.Good)).Body));
        Assert.Contains("hook.burnt", await x.HistoryAsync());
    }

    // ---- the granter widens a live link (decision 776) ----

    /// <summary>Runs the service WidenConnect as a person (a scope of its own, the way a page or the JSON door would).</summary>
    private static async Task<Result<ConnectedApp>> WidenAsync(World w, string token, string origin, params string[] scopes)
    {
        var sp = w.Kit.App.Services;
        await using var scope = new RequestScope(sp.GetRequiredService<DataSources>(), sp.GetRequiredService<ICallerReader>(), sp.GetRequiredService<ISessionGate>(), sp.GetRequiredService<Permissions>());
        await scope.ResolveCallerAsync(token, World.Ct);
        return await scope.Run(sp.GetRequiredService<WidenConnect>(), new ConnectWidenInput(origin, scopes), World.Ct);
    }

    private const string CalOrigin = "https://cal.example";

    /// <summary>The hub's catalog of a test: what each origin declares (the origins not named declare nothing).</summary>
    private sealed class Declares(string origin, params string[] scopes) : IDeclaredScopes
    {
        public ValueTask<IReadOnlyCollection<string>> ForAsync(string o, CancellationToken ct) => ValueTask.FromResult<IReadOnlyCollection<string>>(o == origin ? scopes : []);
    }

    private static Task<World> WidenWorldAsync(params string[] declared) => World.CreateAsync(World.Two, declared: new Declares(CalOrigin, declared));

    private static Task<string> ScopesOfAsync(World w) => w.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from connected_apps where origin = $1", CalOrigin);

    [Fact]
    public async Task Widen_adds_only_the_rights_this_app_offers_never_removes_and_ignores_an_unknown_one()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        await w.ConnectAsync();
        Assert.Equal("demo.read", await ScopesOfAsync(w));

        // an unknown right and a right already held change nothing
        var none = await WidenAsync(w, w.Admin.Token, CalOrigin, "other.thing", "demo.read");
        Assert.Equal(ErrorKind.NotFound, none.Error!.Kind);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());

        // an offered one is added next to the unknown one that is dropped; what was held stays
        var done = await WidenAsync(w, w.Admin.Token, CalOrigin, "other.thing", "demo.write", "demo.write");
        Assert.True(done.Ok);
        Assert.Equal(["demo.read", "demo.write"], done.Value!.Scopes);
        Assert.Equal("demo.read,demo.write", await ScopesOfAsync(w));
    }

    [Fact]
    public async Task Widen_refuses_a_right_the_app_does_not_declare_and_a_request_that_is_not_valid()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = [new("demo.read", "connect.scope.demo")] }, declared: new Declares(CalOrigin, "demo.read", "demo.write"));
        await w.ConnectAsync();
        Assert.Equal(ErrorKind.NotFound, (await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Error!.Kind);          // a right of another app of the family is not this app's to give
        Assert.Equal(ErrorKind.NotFound, (await WidenAsync(w, w.Admin.Token, CalOrigin, "DEMO.WRITE", "demo.*", " demo.write")).Error!.Kind);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.Equal(400, (int)(await WidenAsync(w, w.Admin.Token, CalOrigin)).Error!.Kind);                                    // no right named
        Assert.Equal(400, (int)(await WidenAsync(w, w.Admin.Token, "not an origin", "demo.read")).Error!.Kind);
        Assert.Equal(400, (int)(await WidenAsync(w, w.Admin.Token, CalOrigin + "/path", "demo.read")).Error!.Kind);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());
    }

    [Fact]
    public async Task Widen_changes_nothing_and_answers_not_found_for_an_unknown_or_a_taken_back_origin()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        Assert.Equal(ErrorKind.NotFound, (await WidenAsync(w, w.Admin.Token, "https://nobody.example", "demo.write")).Error!.Kind);
        var (key, _) = await w.ConnectAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await w.UnlinkAsync(key)).StatusCode);                                           // the app unlinks itself: the row stays, taken back
        Assert.Equal(ErrorKind.NotFound, (await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Error!.Kind);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from connected_apps where revoked_at is null"));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());

        // the store says null, not an error
        var store = w.Kit.App.Services.GetRequiredService<ConnectStore>();
        await using var conn = await w.Db.Data.OpenConnectionAsync(World.Ct);
        await using var tx = await conn.BeginTransactionAsync(World.Ct);
        Assert.Null(await store.WidenAsync(SqlTx.Over(conn, tx), CalOrigin, ["demo.write"], World.Ct));
        Assert.Null(await store.WidenAsync(SqlTx.Over(conn, tx), "https://nobody.example", ["demo.write"], World.Ct));
    }

    [Fact]
    public async Task Widen_keeps_the_key_and_a_call_with_it_now_passes_a_check_that_needs_the_new_right()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        var (key, _) = await w.ConnectAsync();
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        var hash = await w.Db.ScalarAsync<string>("select key_hash from connected_apps");
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.Null(await apps.CheckAsync(key, "demo.write", World.Ct));

        Assert.True((await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Ok);

        Assert.Equal(hash, await w.Db.ScalarAsync<string>("select key_hash from connected_apps"));                                // the same key, not a new one
        Assert.NotNull(await apps.CheckAsync(key, "demo.read", World.Ct));
        Assert.NotNull(await apps.CheckAsync(key, "demo.write", World.Ct));
    }

    [Fact]
    public async Task Widen_writes_one_history_line_with_the_rights_before_and_after_and_never_a_key()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        var (key, _) = await w.ConnectAsync();
        Assert.True((await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Ok);
        var lines = (await w.HistoryAsync()).Split('\n').Where(l => l.StartsWith("connect.widen", StringComparison.Ordinal)).ToArray();
        var line = Assert.Single(lines);
        Assert.Contains("root", line);                                                                                            // the person who did it
        Assert.Contains("(https://cal.example)", line);
        Assert.Contains("scopes demo.read -> demo.read,demo.write", line);
        Assert.DoesNotContain(key, await w.HistoryAsync());
    }

    [Fact]
    public async Task Widen_tells_OnChanged_the_rights_before_and_after_and_a_throwing_hook_undoes_the_widen()
    {
        var seen = new List<Change>();
        var fail = new[] { false };
        await using var w = await World.CreateAsync(Watching(seen, fail), declared: new Declares(CalOrigin, "demo.read", "demo.write"));
        var (key, _) = await w.ConnectAsync();
        var apps = w.Kit.App.Services.GetRequiredService<ConnectedApps>();
        seen.Clear();

        fail[0] = true;
        var broke = await Record.ExceptionAsync(async () => { await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write"); });
        Assert.NotNull(broke);                                                                                                    // the failure of the hook is the failure of the change
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.Null(await apps.CheckAsync(key, "demo.write", World.Ct));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());

        fail[0] = false;
        seen.Clear();
        Assert.True((await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Ok);
        var change = Assert.Single(seen);
        Assert.Equal(CalOrigin, change.Origin);
        Assert.Equal(["demo.read"], change.Before);
        Assert.Equal(["demo.read", "demo.write"], change.After);

        // nothing new: the hook is not called
        seen.Clear();
        Assert.False((await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Ok);
        Assert.Empty(seen);
    }

    [Fact]
    public async Task Widen_needs_the_permission_of_the_settings_and_a_session()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        await w.ConnectAsync();
        var member = await w.Kit.AddPersonAsync("mia", "member");
        Assert.Equal(ErrorKind.Forbidden, (await WidenAsync(w, member.Token, CalOrigin, "demo.write")).Error!.Kind);
        Assert.Equal(ErrorKind.Unauthorized, (await WidenAsync(w, "no-such-session", CalOrigin, "demo.write")).Error!.Kind);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.Equal(BasePermissions.Settings, new WidenConnect(null!, []).Info.Permission);
    }

    [Fact]
    public async Task Widen_is_never_an_AI_tool_and_asks_no_Really_by_the_choice_of_the_owner()
    {
        var info = new WidenConnect(null!, []).Info;
        Assert.NotNull(typeof(WidenConnect).GetCustomAttribute<NoToolAttribute>(false));                                          // marked with its reason (TOOL-04)
        Assert.Null(typeof(WidenConnect).GetCustomAttribute<ToolAttribute>(false));
        Assert.False(ToolMarks.IsTool(typeof(WidenConnect)));
        Assert.Equal(Danger.Critical, info.Danger);                                                                               // so it is never a tool even if someone marks it
        Assert.NotNull(ToolMarks.NeverBecause(typeof(WidenConnect), info));
        Assert.Null(info.StepUp);                                                                                                 // one tap, 15 December 2026 (AUTH-15)
        Assert.Empty(ToolMarks.Unmarked([new WidenConnect(null!, [])]));
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        Assert.Single(w.Kit.App.Services.GetServices<IService>().OfType<WidenConnect>());                                         // it is registered
        ToolMarks.Verify(w.Kit.App.Services.GetServices<IService>());                                                              // the start's own check holds with it
    }

    [Fact]
    public async Task Widen_refuses_a_right_that_is_offered_but_not_declared_by_the_app_and_changes_nothing()
    {
        await using var w = await WidenWorldAsync("demo.read");                                                                  // the catalog says the app declares demo.read only; the hub offers both
        await w.ConnectAsync();
        var refused = await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write");
        Assert.Equal(ErrorKind.NotFound, refused.Error!.Kind);
        Assert.Equal("connect.widen_none", refused.Error.Code);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());

        // an app the catalog does not know declares nothing
        await using var v = await World.CreateAsync(World.Two, declared: new Declares("https://other.example", "demo.write"));
        await v.ConnectAsync();
        Assert.Equal("connect.widen_none", (await WidenAsync(v, v.Admin.Token, CalOrigin, "demo.write")).Error!.Code);
        Assert.Equal("demo.read", await ScopesOfAsync(v));

        // a mix adds only what is in both lists
        await using var x = await World.CreateAsync(new ConnectOptions { Scopes = [new("demo.read", "connect.scope.demo"), new("demo.write", "connect.scope.demo")] }, declared: new Declares(CalOrigin, "demo.read", "demo.write", "demo.admin"));
        await x.ConnectAsync();
        Assert.Equal(["demo.read", "demo.write"], (await WidenAsync(x, x.Admin.Token, CalOrigin, "demo.admin", "demo.write")).Value!.Scopes);          // declared but not offered stays out
    }

    [Fact]
    public async Task Widen_with_no_provider_registered_refuses_every_request()
    {
        await using var w = await World.CreateAsync(World.Two);                                                                   // the base registers no IDeclaredScopes
        Assert.Empty(w.Kit.App.Services.GetServices<IDeclaredScopes>());
        await w.ConnectAsync();
        foreach (var asked in new[] { "demo.write", "demo.read" })
            Assert.Equal("connect.widen_none", (await WidenAsync(w, w.Admin.Token, CalOrigin, asked)).Error!.Code);
        Assert.Equal("demo.read", await ScopesOfAsync(w));
        Assert.DoesNotContain("connect.widen", await w.HistoryAsync());
    }

    [Fact]
    public async Task Widen_of_a_declared_right_is_one_post_with_no_confirm_field()
    {
        await using var w = await WidenWorldAsync("demo.read", "demo.write");
        await w.ConnectAsync();
        var before = await w.PressesAsync();
        Assert.True((await WidenAsync(w, w.Admin.Token, CalOrigin, "demo.write")).Ok);                                          // no press, no _confirms: the one call is all
        Assert.Equal("demo.read,demo.write", await ScopesOfAsync(w));
        Assert.Equal(before, await w.PressesAsync());
    }
}
