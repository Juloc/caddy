using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Caddy.Gate;
using Caddy.Proxy;
using Microsoft.AspNetCore.Http;

namespace Caddy.Tests;

/// <summary>The pure rules of the gate (TEST-01, SEC): return paths, hosts, the comparison of the secret, the cookie.</summary>
public class GateRuleTests
{
    [Theory]
    [InlineData("/", "/")] [InlineData("/a/b?c=d#e", "/a/b?c=d#e")] [InlineData("/x%20y", "/x%20y")]
    [InlineData(null, "/")] [InlineData("", "/")] [InlineData("a", "/")] [InlineData("//evil.example", "/")] [InlineData("/\\evil.example", "/")] [InlineData("\\\\evil.example", "/")]
    [InlineData("https://evil.example/", "/")] [InlineData("/a\\b", "/")] [InlineData("/a\nb", "/")] [InlineData("/a\rb", "/")] [InlineData("/a\U00000000b", "/")] [InlineData("/a\U00002028b", "/")]
    public void A_return_path_is_a_plain_path_of_the_same_host_or_it_is_the_root(string? input, string expected) => Assert.Equal(expected, GateRules.SafeReturn(input));

    [Fact]
    public void A_very_long_return_path_is_the_root() => Assert.Equal("/", GateRules.SafeReturn("/" + new string('a', 2000)));

    [Theory]
    [InlineData("App.Example.com", "app.example.com", null)] [InlineData("app.example.com:443", "app.example.com", 443)] [InlineData("app.example.com.:18443", "app.example.com", 18443)]
    public void An_authority_is_split_into_host_and_port(string input, string host, int? port) => Assert.Equal((host, port), GateRules.SplitAuthority(input));

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("a b")] [InlineData("a/b")] [InlineData("a:0")] [InlineData("a:99999")] [InlineData("a:x")] [InlineData("evil.example@a")] [InlineData("[::1]:80")] [InlineData("{env.X}")]
    public void Anything_that_is_not_a_host_with_a_port_is_refused(string? input) => Assert.Null(GateRules.SplitAuthority(input));

    [Theory]
    [InlineData("app.example.com", "app.example.com", true)] [InlineData("APP.example.com", "app.EXAMPLE.com", true)] [InlineData("*.example.com", "app.example.com", true)]
    [InlineData("*.example.com", "a.b.example.com", false)] [InlineData("*.example.com", "example.com", false)] [InlineData("app.example.com", "other.example.com", false)] [InlineData("app.example.com", "xapp.example.com", false)]
    public void A_host_matches_a_route_by_name_and_a_wildcard_matches_one_label(string pattern, string host, bool match) => Assert.Equal(match, GateRules.HostMatches(pattern, host));

    [Fact]
    public void Only_the_public_port_or_none_is_accepted()
    {
        Assert.True(GateRules.PortAllowed(null, 443)); Assert.True(GateRules.PortAllowed(443, 443)); Assert.True(GateRules.PortAllowed(18443, 18443));
        Assert.False(GateRules.PortAllowed(8443, 443)); Assert.False(GateRules.PortAllowed(443, 18443));
    }

    [Fact]
    public void The_secret_is_compared_whole_and_a_missing_one_never_matches()
    {
        Assert.True(GateRules.SecretEquals("abc", "abc"));
        Assert.False(GateRules.SecretEquals("abd", "abc")); Assert.False(GateRules.SecretEquals("ab", "abc")); Assert.False(GateRules.SecretEquals("abcd", "abc")); Assert.False(GateRules.SecretEquals("", "abc")); Assert.False(GateRules.SecretEquals(null, "abc"));
    }

    [Fact]
    public void The_gate_cookie_is_host_only_secure_http_only_and_lax()
    {
        var ctx = new DefaultHttpContext();
        GateEndpoints.SetCookie(ctx, GateRules.SessionCookie, "value", GateRules.SessionLifetime);
        var cookie = ctx.Response.Headers.SetCookie.ToString().ToLowerInvariant();
        Assert.StartsWith("__host-gate=value", cookie);
        Assert.Contains("secure", cookie); Assert.Contains("httponly", cookie); Assert.Contains("samesite=lax", cookie); Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);   // a __Host- cookie has none, so no other host can read it
        Assert.Contains("max-age=43200", cookie);
    }

    [Fact]
    public void Nothing_that_is_a_secret_goes_into_the_configuration()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var r = new RouteData(Guid.NewGuid(), d.Id, "p", "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null, Protected: true);
        var built = ConfigBuilder.Build(new Snapshot([], [d], [r]), new ProxySettings(AppUrl: "https://a.example.com"));
        Assert.True(built.Ok);
        Assert.Contains("{file./run/caddy/secrets/GATE_SECRET}", built.Value.Json);   // the proxy reads the file at every request
    }
}

/// <summary>The gate against a real database: what each wrong case answers, the single use of a ticket, its binding, and that a gate session ends with the base session.</summary>
public sealed class GateFlowTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.UtcNow);
    private GateService _gate = null!;
    private readonly FakeSettings _settings = new();
    private const string Host = "p.example.com", Origin = "https://a.example.com";
    private Guid _user, _session, _route, _other;
    private SecretBox _box = null!;
    private RevisionStore _revisions = null!;

    /// <summary>What is in the tables becomes what the proxy runs (an apply): the gate decides from that, not from the tables.</summary>
    private async Task GoLive()
    {
        var snapshot = await new ProxyStore(_t.Db, _box).SnapshotAsync();
        var rev = await _revisions.InsertAsync(new NewRevision(null, "test", "", "apply", null, snapshot, null, "d" + Guid.NewGuid().ToString("N"), "applying", null, null), default);
        await _revisions.SealAppliedAsync(rev.Id, rev.Digest, default);
    }

    public GateFlowTests(TestDb t) { _t = t; }

    private sealed class FakeSettings : IProxySettingsSource
    {
        public ProxySettings Value = new(AppUrl: Origin);
        public Task<ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(Value);
    }

    private async Task<(Guid User, Guid Session)> Person(string name, string role = "admin", string state = "active")
    {
        var user = Ids.New(); var session = Ids.New();
        await _t.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values ($1, $2, 'x', 'x', true, $3, $4)", default, user, name, new[] { role }, state);
        await _t.Db.ExecAsync("insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at, form_token) values ($1, $2, $3, now(), now(), now(), $4)", default, session, Ids.Token(8), user, Ids.Token(32));
        return (user, session);
    }

    private async Task<GateService> Setup()
    {
        _t.SkipIfMissing();
        // every test starts from nothing (the schema is shared by the tests of this class, which run one after another)
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate gate_handoffs, gate_sessions, routes, domains, sessions, users, gate_secret, revision_steps, revisions cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        _box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        _revisions = new RevisionStore(_t.Db);
        _gate = new GateService(_t.Db, _box, _settings, _clock, _revisions);
        (_user, _session) = await Person("owner" + Ids.Token(4));
        var domain = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, domain);
        _route = Ids.New(); _other = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'p', 'proxy', 'up', 9000, true)", default, _route, domain);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'open', 'proxy', 'up', 9000, false)", default, _other, domain);
        await GoLive();
        return _gate;
    }

    private async Task<string> Passed(string host = Host)
    {
        var nonce = Ids.Token(32);
        var t = await _gate.IssueTicketAsync(_user, _session, host, "/deep?x=1", nonce, default);
        Assert.True(t.Ok);
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(t.Value.Url).Query)["t"]!;
        var a = await _gate.AcceptAsync(token, host, nonce, default);
        Assert.True(a.Ok); Assert.Equal("/deep?x=1", a.Value.ReturnPath);
        return a.Value.SessionToken;
    }

    private static string? Code(GateDecision d) => (d as GateDecision.Closed)?.Code;

    [Fact]
    public async Task Without_a_gate_session_the_browser_is_sent_to_sign_in_at_the_app_with_a_safe_return_path()
    {
        await Setup();
        var d = await _gate.CheckAsync(_route.ToString(), Host, "//evil.example/x", null, default);
        var si = Assert.IsType<GateDecision.SignIn>(d);
        Assert.StartsWith(Origin + "/gate/", si.Location);
        var packed = System.Text.Json.JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(si.Location.AsSpan((Origin + "/gate/").Length))).RootElement;
        Assert.Equal((Host, "/", si.Nonce), (packed.GetProperty("host").GetString(), packed.GetProperty("ret").GetString(), packed.GetProperty("n").GetString()));   // '//evil' became '/'
        Assert.True(si.Nonce.Length >= 40);
        var ok = Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/a/b?c=1", "not-a-session", default));
        var packed2 = System.Text.Json.JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(ok.Location.AsSpan((Origin + "/gate/").Length))).RootElement;
        Assert.Equal("/a/b?c=1", packed2.GetProperty("ret").GetString());
    }

    [Fact]
    public async Task A_second_check_with_the_nonce_cookie_keeps_it_and_the_first_tabs_ticket_is_accepted()
    {
        await Setup();
        var first = Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/a", null, default));
        Assert.True(first.Minted);
        var second = Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/b", null, default, first.Nonce));
        Assert.False(second.Minted);
        Assert.Equal(first.Nonce, second.Nonce);
        var third = Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/c", null, default, "not-a-nonce"));   // a malformed one is replaced
        Assert.True(third.Minted); Assert.NotEqual("not-a-nonce", third.Nonce);
        var url = (await _gate.IssueTicketAsync(_user, _session, Host, "/a", first.Nonce, default)).Value.Url;   // the first tab's ticket
        var t = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        Assert.True((await _gate.AcceptAsync(t, Host, second.Nonce, default)).Ok);
    }

    [Fact]
    public async Task The_cache_of_routes_follows_the_live_revision()
    {
        await Setup();
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default));   // fills the cache
        await _t.Db.ExecAsync("update routes set protected = false where id = $1", default, _route);
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default));   // an edit closes or opens nothing before an apply
        await GoLive();
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default)));   // the new revision replaces the cached one whole
    }

    [Fact]
    public async Task Every_wrong_request_is_closed_with_its_own_code_and_never_lets_anybody_in()
    {
        await Setup();
        var token = await Passed();
        Assert.IsType<GateDecision.Allow>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        Assert.Equal("gate.bad_request", Code(await _gate.CheckAsync("not-a-guid", Host, "/", token, default)));
        Assert.Equal("gate.bad_request", Code(await _gate.CheckAsync(null, Host, "/", token, default)));
        Assert.Equal("gate.bad_request", Code(await _gate.CheckAsync(_route.ToString(), null, "/", token, default)));
        Assert.Equal("gate.bad_request", Code(await _gate.CheckAsync(_route.ToString(), "a b", "/", token, default)));
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(Guid.NewGuid().ToString(), Host, "/", token, default)));          // no such route
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(_other.ToString(), "open.example.com", "/", token, default)));    // a route that is not protected
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(_route.ToString(), "other.example.com", "/", token, default)));   // the route of another host
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(_route.ToString(), Host + ":8443", "/", token, default)));        // another port than the public one
        _settings.Value = new ProxySettings();
        Assert.Equal("gate.not_configured", Code(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default)));                 // no address to sign in at
    }

    [Fact]
    public async Task A_gate_session_belongs_to_its_host_and_is_not_valid_for_another()
    {
        await Setup();
        var domain = await _t.Db.ScalarAsync<Guid>("select id from domains limit 1", default);
        var second = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'q', 'proxy', 'up', 9000, true)", default, second, domain);
        await GoLive();
        var token = await Passed();
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(second.ToString(), "q.example.com", "/", token, default));
    }

    public static TheoryData<string, string?, string?, bool, bool> Sources => new()
    {
        // what must go on working
        { "a link, a redirect, the way back from a sign-in, a frame in the desk, a picture", null, "same-site", false, true },
        { "a link from another website", null, "cross-site", false, true },
        { "an address typed in", null, "none", false, true },
        { "the app's own form or script", "https://p.example.com", "same-origin", false, true },
        { "the app's own form in a browser without Sec-Fetch-Site", "https://p.example.com", null, false, true },
        { "the app's own socket", "https://p.example.com", null, true, true },
        { "the app's own form under a strict referrer policy", "null", "same-origin", false, true },
        { "the same in an old browser", "null", null, false, true },
        { "a program that is no browser", null, null, false, true },
        { "a program that opens a socket", null, null, true, true },
        // a page of another address
        { "a form or script of a neighbour", "https://q.example.com", "same-site", false, false },
        { "the same without Sec-Fetch-Site", "https://q.example.com", null, false, false },
        { "a socket of a neighbour", "https://q.example.com", null, true, false },
        { "a page of another website", "https://evil.example.net", "cross-site", false, false },
        { "a sealed frame", "null", "cross-site", false, false },
        { "a socket of a sealed frame", "null", null, true, false },
        { "the same host without encryption", "http://p.example.com", "cross-site", false, false },
        { "the same host on another port", "https://p.example.com:8443", "same-site", false, false },
        { "a host that only begins the same", "https://p.example.com.evil.example.net", "cross-site", false, false },
        { "no address at all", "not an address", null, false, false },
    };

    [Theory, MemberData(nameof(Sources))]
    public async Task A_valid_session_passes_from_the_hosts_own_pages_from_links_and_from_programs(string what, string? origin, string? site, bool socket, bool passes)
    {
        await Setup();
        var token = await Passed();
        var d = await _gate.CheckAsync(_route.ToString(), Host, "/", token, default, null, new RequestSource(origin, site, socket));
        if (passes) Assert.True(d is GateDecision.Allow, what);
        else Assert.True(Code(d) == "gate.other_site", what);
    }

    [Fact]
    public async Task Without_a_session_the_sign_in_comes_first_wherever_the_request_is_from()
    {
        await Setup();
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default, null, new RequestSource("https://q.example.com", "same-site")));
    }

    [Theory]
    [InlineData("https://p.example.com:18443", 18443, true)] [InlineData("https://p.example.com", 18443, false)] [InlineData("https://P.example.com", null, true)] [InlineData("https://p.example.com:443", 443, true)]
    public void The_port_of_the_page_counts(string origin, int? port, bool own) => Assert.Equal(own, GateRules.FromOwnPages(new(origin), "p.example.com", port));

    [Fact]
    public async Task A_gate_session_runs_out_after_twelve_hours()
    {
        await Setup();
        var token = await Passed();
        _clock.Advance(TimeSpan.FromHours(11));
        Assert.IsType<GateDecision.Allow>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
    }

    [Fact]
    public async Task A_gate_session_ends_with_the_base_session_with_a_block_and_with_the_loss_of_the_role()
    {
        await Setup();
        var token = await Passed();
        await _t.Db.ExecAsync("update users set state = 'blocked' where id = $1", default, _user);
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        await _t.Db.ExecAsync("update users set state = 'active', roles = '{member}' where id = $1", default, _user);
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        await _t.Db.ExecAsync("update users set roles = '{admin}' where id = $1", default, _user);
        Assert.IsType<GateDecision.Allow>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        // sign-out of the app deletes the base session: the gate session goes in the same moment (cascade)
        await _t.Db.ExecAsync("delete from sessions where id = $1", default, _session);
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from gate_sessions", default));
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
    }

    [Fact]
    public async Task An_account_whose_access_ended_in_the_hub_passes_no_gate_even_with_a_session_left()
    {
        await Setup();
        var token = await Passed();
        var nonce = Ids.Token(32);
        var ticket = System.Web.HttpUtility.ParseQueryString(new Uri((await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url).Query)["t"]!;
        await _t.Db.ExecAsync("update users set hub_ended_at = now() where id = $1", default, _user);
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        Assert.Equal("gate.not_allowed", (await _gate.AcceptAsync(ticket, Host, nonce, default)).Error!.Code);
    }

    [Fact]
    public async Task A_base_session_that_is_idle_for_too_long_no_longer_opens_the_gate()
    {
        await Setup();
        var token = await Passed();
        await _t.Db.ExecAsync("update sessions set last_seen = now() - interval '31 days' where id = $1", default, _session);
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
    }

    [Fact]
    public async Task A_ticket_is_made_only_for_a_protected_host_of_this_installation_never_for_an_arbitrary_one()
    {
        await Setup();
        foreach (var host in new[] { "evil.example.net", "open.example.com", "a.b.example.com", "p.example.com:8443", "", "p.example.com/x" })
            Assert.False((await _gate.IssueTicketAsync(_user, _session, host, "/", Ids.Token(32), default)).Ok, host);
        Assert.False((await _gate.IssueTicketAsync(_user, _session, Host, "/", "short", default)).Ok);   // a nonce is required
        var ok = await _gate.IssueTicketAsync(_user, _session, Host, "https://evil.example/", Ids.Token(32), default);
        Assert.True(ok.Ok);
        Assert.StartsWith("https://p.example.com/__gate/accept?t=", ok.Value.Url);
        Assert.EndsWith("&return=%2F", ok.Value.Url);   // a return path that is not a path of this host became the root
    }

    [Fact]
    public async Task A_ticket_works_once()
    {
        await Setup();
        var nonce = Ids.Token(32);
        var url = (await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url;
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        Assert.True((await _gate.AcceptAsync(token, Host, nonce, default)).Ok);
        var again = await _gate.AcceptAsync(token, Host, nonce, default);
        Assert.False(again.Ok); Assert.Equal("gate.ticket_invalid", again.Error!.Code);
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from gate_sessions", default));
    }

    [Fact]
    public async Task A_ticket_that_is_planted_in_a_browser_that_does_not_hold_its_nonce_is_refused_and_is_spent()
    {
        await Setup();
        var url = (await _gate.IssueTicketAsync(_user, _session, Host, "/", Ids.Token(32), default)).Value.Url;
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        var foreign = await _gate.AcceptAsync(token, Host, Ids.Token(32), default);   // the victim's browser has another nonce
        Assert.Equal("gate.ticket_foreign", foreign.Error!.Code);
        Assert.False((await _gate.AcceptAsync(token, Host, Ids.Token(32), default)).Ok);
        Assert.False((await _gate.AcceptAsync(token, Host, null, default)).Ok);
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from gate_sessions", default));
    }

    [Fact]
    public async Task A_ticket_is_bound_to_its_host_and_runs_out_after_sixty_seconds()
    {
        await Setup();
        var domain = await _t.Db.ScalarAsync<Guid>("select id from domains limit 1", default);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'q', 'proxy', 'up', 9000, true)", default, Ids.New(), domain);
        await GoLive();
        var nonce = Ids.Token(32);
        string Token(string url) => System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        var t1 = Token((await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url);
        Assert.False((await _gate.AcceptAsync(t1, "q.example.com", nonce, default)).Ok);   // made for p, offered at q
        var t2 = Token((await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False((await _gate.AcceptAsync(t2, Host, nonce, default)).Ok);
        var t3 = Token((await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url);
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True((await _gate.AcceptAsync(t3, Host, nonce, default)).Ok);
    }

    [Fact]
    public async Task A_ticket_of_a_session_that_ended_or_of_a_person_who_is_not_an_administrator_is_refused()
    {
        await Setup();
        var nonce = Ids.Token(32);
        string Token(string url) => System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["t"]!;
        var (member, memberSession) = await Person("member" + Ids.Token(4), "member");
        var asMember = Token((await _gate.IssueTicketAsync(member, memberSession, Host, "/", nonce, default)).Value.Url);
        Assert.Equal("gate.not_allowed", (await _gate.AcceptAsync(asMember, Host, nonce, default)).Error!.Code);
        var t = Token((await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default)).Value.Url);
        await _t.Db.ExecAsync("delete from sessions where id = $1", default, _session);   // signed out before the ticket was used (the ticket goes with it)
        Assert.False((await _gate.AcceptAsync(t, Host, nonce, default)).Ok);
    }

    [Fact]
    public async Task The_gate_secret_is_made_once_kept_encrypted_and_only_the_proxy_with_it_passes_the_door()
    {
        await Setup();
        var secret = await _gate.SecretAsync(default);
        Assert.True(secret.Length >= 40);
        var stored = await _t.Db.ScalarAsync<byte[]>("select secret_box from gate_secret where id = 1", default);
        Assert.DoesNotContain(secret, System.Text.Encoding.UTF8.GetString(stored!));   // not readable in the database
        Assert.Equal(secret, await new GateService(_t.Db, _box, _settings, _clock, _revisions).SecretAsync(default));   // a second process reads the same one, it is not made again
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from gate_secret", default));

        static DefaultHttpContext With(string? header) { var c = new DefaultHttpContext(); if (header is not null) c.Request.Headers["X-Gate-Secret"] = header; return c; }
        Assert.True(await _gate.DoorAsync(With(secret)));
        Assert.False(await _gate.DoorAsync(With(null)));
        Assert.False(await _gate.DoorAsync(With("")));
        Assert.False(await _gate.DoorAsync(With(secret + "x")));
        Assert.False(await _gate.DoorAsync(With(secret[..^1])));
    }

    [Fact]
    public async Task The_answers_never_contain_the_secret_or_a_token()
    {
        await Setup();
        var secret = await _gate.SecretAsync(default);
        var nonce = Ids.Token(32);
        var ticket = await _gate.IssueTicketAsync(_user, _session, Host, "/", nonce, default);
        Assert.DoesNotContain(secret, ticket.Value.Url);
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(ticket.Value.Url).Query)["t"]!;
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from gate_handoffs where token_hash = $1", default, System.Text.Encoding.UTF8.GetBytes(token)));   // only the hash is stored
        Assert.False((await _gate.AcceptAsync("x", Host, nonce, default)).Ok);
        var si = Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default));
        Assert.DoesNotContain(secret, si.Location);
    }

    [Fact]
    public async Task The_gate_decides_from_what_the_proxy_runs_not_from_the_draft()
    {
        await Setup();
        var token = await Passed();
        // an edit in the tables: the route is no longer protected there, but nothing was applied
        await _t.Db.ExecAsync("update routes set protected = false where id = $1", default, _route);
        Assert.IsType<GateDecision.Allow>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(_route.ToString(), Host, "/", null, default));   // still asks for a sign-in
        // a protected route that was only added in the tables is not live: closed, not open
        var domain = await _t.Db.ScalarAsync<Guid>("select id from domains limit 1", default);
        var added = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'new', 'proxy', 'up', 9000, true)", default, added, domain);
        Assert.Equal("gate.not_protected", Code(await _gate.CheckAsync(added.ToString(), "new.example.com", "/", null, default)));
        Assert.False((await _gate.IssueTicketAsync(_user, _session, "new.example.com", "/", Ids.Token(32), default)).Ok);
        await GoLive();   // an apply
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(added.ToString(), "new.example.com", "/", null, default));
        Assert.IsType<GateDecision.Closed>(await _gate.CheckAsync(_route.ToString(), Host, "/", token, default));   // and now the unprotected route is no gate route any more
    }

    [Fact]
    public async Task The_revision_that_is_being_applied_already_counts_so_that_its_verify_can_ask_the_gate()
    {
        await Setup();
        var domain = await _t.Db.ScalarAsync<Guid>("select id from domains limit 1", default);
        var added = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected) values ($1, $2, 'fresh', 'proxy', 'up', 9000, true)", default, added, domain);
        var snapshot = await new ProxyStore(_t.Db, _box).SnapshotAsync();
        await _revisions.InsertAsync(new NewRevision(null, "t", "", "apply", null, snapshot, null, "dd", "applying", null, null), default);   // loaded, not yet sealed
        Assert.IsType<GateDecision.SignIn>(await _gate.CheckAsync(added.ToString(), "fresh.example.com", "/", null, default));
    }

    [Fact]
    public async Task Only_failed_hand_offs_count_against_an_address()
    {
        await Setup();
        for (var i = 0; i < GateService.FailuresPerMinute - 1; i++) { Assert.True(_gate.HandoffAllowed("192.0.2.7", out _)); _gate.RecordFailure("192.0.2.7"); }
        Assert.True(_gate.HandoffAllowed("192.0.2.7", out _));   // the 20th try is still allowed
        _gate.RecordFailure("192.0.2.7");
        Assert.False(_gate.HandoffAllowed("192.0.2.7", out var wait)); Assert.InRange(wait, 1, 60);
        Assert.True(_gate.HandoffAllowed("192.0.2.8", out _));    // another address is not held up
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(_gate.HandoffAllowed("192.0.2.7", out _));    // a new minute
    }
}



public class GateHostTests
{
    private static ProxyConfig Build(params RouteData[] routes)
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var r = ConfigBuilder.Build(new Snapshot([], [d], [.. routes.Select(x => x with { DomainId = d.Id })]), new ProxySettings(AppUrl: "https://a.example.com"));
        Assert.True(r.Ok); return r.Value;
    }
    private static RouteData R(string label, string prefix, bool prot) =>
        new(Guid.NewGuid(), Guid.Empty, label, prefix, "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null, Protected: prot);

    [Fact]
    public void The_gate_cookies_are_taken_out_on_every_route_of_a_host_that_has_a_protected_one_and_only_there()
    {
        var c = Build(R("p", "/", true), R("p", "/open", false), R("other", "/", false));
        var routes = System.Text.Json.Nodes.JsonNode.Parse(c.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
        string HandlersOf(string host, string prefix) => routes.First(x => x!["match"]?[0]?["host"]?[0]?.ToString() == host && (x["match"]![0]!["path"]?[0]?.ToString() ?? "/") == prefix && x["match"]![0]!["path"]?.ToString() != "/__gate/accept")!["handle"]!.ToJsonString();
        Assert.Contains("__Host-gate", HandlersOf("p.example.com", "/open"));
        Assert.DoesNotContain("__Host-gate", HandlersOf("other.example.com", "/"));
        Assert.Contains("(?i)", HandlersOf("p.example.com", "/"));   // case-insensitive, like the proxy's cookie handling
        Assert.Contains("(?:-nonce|-out)?=", HandlersOf("p.example.com", "/"));   // every cookie of the gate
    }

    [Fact]
    public void Identity_headers_from_outside_are_dropped_on_every_route_of_a_host_with_a_sign_in_and_only_there()
    {
        var c = Build(R("p", "/", true), R("p", "/open", false), R("other", "/", false));
        var routes = System.Text.Json.Nodes.JsonNode.Parse(c.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
        string[] Dropped(string host, string prefix) => [.. routes.Where(x => x!["match"]?[0]?["host"]?[0]?.ToString() == host && (x["match"]![0]!["path"]?[0]?.ToString() ?? "/") == prefix)
            .SelectMany(x => x!["handle"]!.AsArray()).Where(h => (string)h!["handler"]! == "headers").SelectMany(h => h!["request"]!["delete"]?.AsArray().Select(n => (string)n!) ?? [])];
        foreach (var path in new[] { "/", "/open" })
        {
            var gone = Dropped("p.example.com", path);
            foreach (var header in new[] { "Remote-Email", "Remote-Groups", "X-Forwarded-User", "X-Forwarded-Email", "X-Auth-Request-*", "X-Authentik-*", "X-WebAuth-*" }) Assert.Contains(header, gone);
            Assert.DoesNotContain("Remote-User", gone);   // on the protected route the gate's own answer stands there by then
        }
        Assert.Empty(Dropped("other.example.com", "/"));
    }

    [Fact]
    public void A_yes_of_the_gate_without_a_user_does_not_pass()
    {
        var routes = System.Text.Json.Nodes.JsonNode.Parse(Build(R("p", "/", true)).Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
        var check = routes.Select(x => x!["handle"]![0]!).Single(h => h["handle_response"] is not null);
        var steps = check["handle_response"]![0]!["routes"]!.AsArray();
        var refusal = steps.Single(s => (string)s!["handle"]![0]!["handler"]! == "static_response")!;
        Assert.Equal(403, (int)refusal["handle"]![0]!["status_code"]!);
        Assert.Equal("", (string)refusal["match"]![0]!["vars"]!["{http.reverse_proxy.header.Remote-User}"]![0]!);
        Assert.True((bool)refusal["terminal"]!);
        // before anything is put on the request for the upstream
        Assert.True(steps.IndexOf(refusal) < steps.ToList().FindIndex(s => s!["handle"]![0]!["request"]?["set"] is not null));
    }

    [Fact]
    public void The_underscore_spellings_of_the_gate_headers_are_removed_from_every_request()
    {
        var first = System.Text.Json.Nodes.JsonNode.Parse(Build(R("p", "/", true)).Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]![1]!.ToJsonString();
        foreach (var h in new[] { "Remote_User", "X_Gate_Secret", "Remote-User", "X-Gate-Secret" }) Assert.Contains(h, first);
    }

    [Fact]
    public void One_host_with_protected_and_open_routes_is_warned_about()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var snap = new Snapshot([], [d], [R("p", "/", true) with { DomainId = d.Id }, R("p", "/open", false) with { DomainId = d.Id }, R("q", "/", false) with { DomainId = d.Id }]);
        Assert.Equal(["p.example.com"], Changes.Warnings(null, snap).Where(w => w.Code == "host.mixed").Select(w => w.Subject).ToArray());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("same-origin", true)]
    [InlineData("none", true)]
    [InlineData("cross-site", false)]
    [InlineData("same-site", false)]
    [InlineData("other", false)]
    public void Only_a_request_that_is_not_cross_site_ends_the_session(string? site, bool ends) => Assert.Equal(ends, GateRules.MayEndSession(site));

    [Fact]
    public void A_cookie_is_read_by_its_exact_name()
    {
        string[] header = ["a=1; __Host-gate=TOKEN; b=2"];
        Assert.Equal("TOKEN", GateRules.CookieValue(header, "__Host-gate"));
        Assert.Null(GateRules.CookieValue(["__host-gate=TOKEN"], "__Host-gate"));   // another spelling is not the gate cookie
        Assert.Null(GateRules.CookieValue(["x__Host-gate=TOKEN"], "__Host-gate"));
        Assert.Equal("N", GateRules.CookieValue(["__Host-gate-nonce=N; __Host-gate=T"], "__Host-gate-nonce"));
    }

    [Fact]
    public void The_app_s_own_host_cannot_be_protected()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var own = R("a", "/", true) with { DomainId = d.Id };
        var r = ConfigBuilder.Build(new Snapshot([], [d], [own]), new ProxySettings(AppUrl: "https://a.example.com"));
        Assert.False(r.Ok); Assert.Equal("gate.own_host", r.Error!.Fields!.Single().Value);
        var wild = R("*", "/", true) with { DomainId = d.Id };   // a wildcard covers it too
        Assert.False(ConfigBuilder.Build(new Snapshot([], [d], [wild]), new ProxySettings(AppUrl: "https://a.example.com")).Ok);
        Assert.True(ConfigBuilder.Build(new Snapshot([], [d], [R("b", "/", true) with { DomainId = d.Id }]), new ProxySettings(AppUrl: "https://a.example.com")).Ok);
    }
}
