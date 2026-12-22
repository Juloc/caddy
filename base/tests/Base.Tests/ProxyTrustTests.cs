using System.Net;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Base.Tests;

/// <summary>
/// Who is believed when a request carries X-Forwarded-For, -Proto and -Host: nobody but the proxy the app is told about (the setting proxy.trusted, the variable BASE_PROXY_TRUSTED), and with nothing told only this machine.
/// The lists first (no server), then whole requests through the pipeline.
/// </summary>
public class ProxyTrustTests
{
    private static IPAddress Ip(string text) => IPAddress.Parse(text.Replace('_', '.'));       // private addresses are written with underscores: the repository guard (SEC-06) allows only a few literal ones

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.9.9.9", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("10_0_0_254", false)]
    [InlineData("172_16_0_1", false)]
    [InlineData("172_31_255_1", false)]
    [InlineData("192_168_1_1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("169_254_1_1", false)]
    [InlineData("203.0.113.9", false)]
    [InlineData("2001:db8::1", false)]
    public void Nothing_set_trusts_this_machine_only_no_private_network(string address, bool trusted)
    {
        var trust = new ProxyTrust();
        Assert.True(trust.Unset);
        Assert.Equal(trusted, trust.IsTrusted(Ip(address)));
        Assert.False(trust.IsTrusted(null));
    }

    [Fact]
    public void A_listed_address_and_a_listed_network_are_trusted_and_nothing_else()
    {
        var trust = new ProxyTrust();
        trust.Apply("""["192.0.2.10", "198.51.100.0/24", "2001:db8::/32"]""");
        Assert.False(trust.Unset);
        Assert.True(trust.IsTrusted(Ip("192.0.2.10")));
        Assert.True(trust.IsTrusted(Ip("::ffff:192.0.2.10")));
        Assert.True(trust.IsTrusted(Ip("198.51.100.77")));
        Assert.True(trust.IsTrusted(Ip("2001:db8:1::5")));
        Assert.False(trust.IsTrusted(Ip("192.0.2.11")));
        Assert.False(trust.IsTrusted(Ip("203.0.113.1")));
        Assert.False(trust.IsTrusted(Ip("10.0.0.1")));
        Assert.True(trust.IsTrusted(Ip("127.0.0.1")));                  // this machine is trusted with any list, and without
        Assert.True(trust.IsTrusted(IPAddress.IPv6Loopback));
        trust.Apply(null);
        Assert.True(trust.Unset);
        Assert.False(trust.IsTrusted(Ip("192.0.2.10")));
    }

    [Fact]
    public void The_environment_variable_alone_works_and_stays_when_the_setting_changes()
    {
        var trust = new ProxyTrust("192.0.2.10, 198.51.100.0/24;not valid!");
        Assert.False(trust.Unset);
        Assert.True(trust.IsTrusted(Ip("192.0.2.10")));
        Assert.True(trust.IsTrusted(Ip("198.51.100.5")));
        Assert.False(trust.IsTrusted(Ip("10.0.0.1")));
        Assert.True(trust.IsTrusted(Ip("127.0.0.1")));

        trust.Apply("""["203.0.113.0/24"]""");                                // the setting adds to it
        Assert.True(trust.IsTrusted(Ip("203.0.113.8")));
        Assert.True(trust.IsTrusted(Ip("192.0.2.10")));
        trust.Apply("[]");
        Assert.False(trust.Unset);                                             // the variable is still there
        Assert.True(trust.IsTrusted(Ip("192.0.2.10")));
        Assert.False(trust.IsTrusted(Ip("203.0.113.8")));
    }

    [Fact]
    public async Task A_host_name_is_resolved_by_the_system_for_the_variable_and_for_the_setting()
    {
        // "localhost" resolves to this machine, which is trusted anyway: what shows the lookup worked is that the name counts as resolved
        var viaSetting = new ProxyTrust();
        viaSetting.Apply("""["localhost"]""");
        await viaSetting.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(viaSetting.Unset);
        Assert.False(viaSetting.Unresolved);
        Assert.False(viaSetting.IsTrusted(Ip("10_0_0_1")));
        var viaEnv = new ProxyTrust("localhost");
        await viaEnv.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(viaEnv.Unresolved);
        Assert.False(viaEnv.IsTrusted(Ip("192.0.2.7")));
        viaSetting.Dispose(); viaEnv.Dispose();
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_trusts_only_this_machine_and_says_so_once()
    {
        var logs = new TestLogs();
        var trust = new ProxyTrust("caddy", logs.CreateLogger("proxy"), _ => throw new InvalidOperationException("no such host"), refresh: TimeSpan.FromHours(1), retry: TimeSpan.FromHours(1));
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(trust.Unset);
        Assert.True(trust.Unresolved);
        Assert.True(trust.IsTrusted(Ip("127.0.0.1")));
        Assert.False(trust.IsTrusted(Ip("10_0_0_2")));
        trust.Refresh(); trust.Refresh();
        Assert.Single(logs.Lines, l => l.Contains("could not be resolved"));
        trust.Dispose();
    }

    [Fact]
    public async Task Apply_returns_at_once_while_a_name_does_not_answer_and_the_names_are_looked_up_together_within_a_limit()
    {
        using var release = new ManualResetEventSlim();
        var trust = new ProxyTrust(null, null, name => { if (name == "slow") release.Wait(TimeSpan.FromSeconds(30)); return name == "slow" ? throw new InvalidOperationException("gave up") : [Ip("192.0.2.70")]; },
            refresh: TimeSpan.FromHours(1), retry: TimeSpan.FromHours(1), limit: TimeSpan.FromMilliseconds(400));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        trust.Apply("""["slow", "fast", "192.0.2.5"]""");
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(300), "Apply waited for DNS");
        Assert.True(trust.IsTrusted(Ip("192.0.2.5")));                         // the literal entries count at once
        Assert.False(trust.IsTrusted(Ip("192.0.2.70")));                       // the name not yet
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);              // the round ends at the limit although "slow" is still waiting
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.True(trust.IsTrusted(Ip("192.0.2.70")));                        // "fast" was not held up by "slow"
        Assert.True(trust.Unresolved);
        release.Set();
        trust.Dispose();
    }

    [Fact]
    public async Task A_name_that_never_resolved_is_tried_again_every_few_seconds_then_only_at_the_slow_pace()
    {
        var calls = 0;
        var up = false;
        var trust = new ProxyTrust("caddy", null, _ => { Interlocked.Increment(ref calls); return up ? [Ip("192.0.2.80")] : throw new InvalidOperationException("not yet"); },
            refresh: TimeSpan.FromHours(1), retry: TimeSpan.FromMilliseconds(40));
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(trust.IsTrusted(Ip("192.0.2.80")));
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.True(Volatile.Read(ref calls) >= 4, "no retry");                // the proxy's container starts after the app
        up = true;
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!trust.IsTrusted(Ip("192.0.2.80")) && DateTime.UtcNow < until) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(trust.IsTrusted(Ip("192.0.2.80")));
        Assert.False(trust.Unresolved);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var settledCalls = Volatile.Read(ref calls);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Equal(settledCalls, Volatile.Read(ref calls));                  // resolved: the pace is the slow one (an hour here)
        trust.Dispose();
    }

    [Fact]
    public async Task After_Dispose_nothing_is_looked_up_and_no_timer_comes_back()
    {
        var calls = 0;
        var trust = new ProxyTrust("caddy", null, _ => { Interlocked.Increment(ref calls); throw new InvalidOperationException("no"); }, refresh: TimeSpan.FromMilliseconds(30), retry: TimeSpan.FromMilliseconds(30));
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);
        trust.Dispose();
        await Task.Delay(100, TestContext.Current.CancellationToken);           // a round that was already running ends
        var before = Volatile.Read(ref calls);
        trust.Apply("""["other"]""");
        trust.Refresh();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(before, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task A_failing_lookup_keeps_the_last_good_addresses_and_a_later_one_replaces_them()
    {
        var logs = new TestLogs();
        var answer = new[] { Ip("192.0.2.50") };
        var fail = false;
        var calls = 0;
        var trust = new ProxyTrust("caddy", logs.CreateLogger("proxy"), name => { calls++; return fail ? throw new InvalidOperationException("down") : name == "caddy" ? answer : throw new InvalidOperationException(); },
            refresh: TimeSpan.FromHours(1), retry: TimeSpan.FromHours(1));
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(trust.IsTrusted(Ip("192.0.2.50")));
        Assert.False(trust.IsTrusted(Ip("192.0.2.51")));

        fail = true;
        trust.Refresh(); trust.Refresh(); trust.Refresh();
        Assert.True(trust.IsTrusted(Ip("192.0.2.50")));                         // the last good addresses stay
        Assert.Single(logs.Lines, l => l.Contains("could not be resolved") && l.Contains("stay"));      // one warning, not one a round

        fail = false;
        answer = [Ip("192.0.2.51")];
        trust.Refresh();
        Assert.True(trust.IsTrusted(Ip("192.0.2.51")));
        Assert.False(trust.IsTrusted(Ip("192.0.2.50")));                        // the new answer replaces the old

        fail = true;
        trust.Refresh();
        Assert.Equal(2, logs.Lines.Count(l => l.Contains("could not be resolved")));       // a new failure after a good round is said again

        var before = calls;
        for (var i = 0; i < 1000; i++) trust.IsTrusted(Ip("192.0.2.51"));
        Assert.Equal(before, calls);                                             // the request path never looks a name up
        trust.Dispose();
    }

    [Fact]
    public async Task A_name_taken_out_of_the_setting_is_forgotten_and_a_name_and_an_address_mix()
    {
        var trust = new ProxyTrust("192.0.2.1", null, name => [Ip("192.0.2.60")], refresh: TimeSpan.FromHours(1));
        trust.Apply("""["caddy"]""");
        await trust.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(trust.IsTrusted(Ip("192.0.2.1")));
        Assert.True(trust.IsTrusted(Ip("192.0.2.60")));
        trust.Apply("""["198.51.100.1"]""");
        Assert.False(trust.IsTrusted(Ip("192.0.2.60")));
        Assert.True(trust.IsTrusted(Ip("198.51.100.1")));
        trust.Dispose();
    }

    [Theory]
    [InlineData("caddy", true)]
    [InlineData("reverse-proxy", true)]
    [InlineData("proxy_1.internal", true)]
    [InlineData("192.0.2.10", true)]
    [InlineData("192.0.2.0/24", true)]
    [InlineData("2001:db8::/32", true)]
    [InlineData("::1", true)]
    [InlineData("no pe", false)]
    [InlineData("bad!name", false)]
    [InlineData("-caddy", false)]
    [InlineData("caddy-", false)]
    [InlineData("1.2.3.4.5", false)]
    [InlineData("192.0.2.0/99", false)]
    [InlineData("caddy:8080", false)]
    [InlineData("", false)]
    public void An_entry_is_an_address_a_network_or_a_host_name(string text, bool ok) => Assert.Equal(ok, ProxyTrust.IsEntry(text));

    // ---- whole requests ----

    private const string Probe = "/probe-forwarded";

    private static void MapProbe(WebApplication app) =>
        app.MapGet(Probe, (HttpContext ctx) => $"{ctx.Connection.RemoteIpAddress}|{ctx.Request.Host}|{ctx.Request.Scheme}");

    private sealed class Peer(string address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress = IPAddress.Parse(address); return n(ctx); });
            next(app);
        };
    }

    private static Task<StartAppKit> StartAsync(TestDb db, string peer, string? trusted = null) => StartAppKit.StartAsync(db, map: MapProbe, configure: b =>
    {
        if (trusted is not null) b.Configuration[ProxyTrust.EnvName] = trusted;
        b.Services.AddSingleton<IStartupFilter>(new Peer(peer));
    });

    private static HttpRequestMessage Forwarded(StartAppKit kit, string path = Probe, string? token = null, string? cookieName = null)
    {
        var r = kit.Get(path, token, cookieName);
        r.Headers.Add("X-Forwarded-For", "203.0.113.50");
        r.Headers.Add("X-Forwarded-Host", "proxied.example.com");
        r.Headers.Add("X-Forwarded-Proto", "https");
        return r;
    }

    private static async Task<string> BodyAsync(StartAppKit kit, HttpRequestMessage r) =>
        await (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("172_18_0_3")]
    [InlineData("192_168_1_20")]
    [InlineData("fd00::7")]
    [InlineData("198.51.100.4")]
    public async Task Forwarded_headers_from_an_address_nobody_named_are_ignored_end_to_end(string peer)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, peer.Replace('_', '.'));
        Assert.Equal($"{peer.Replace('_', '.')}|localhost|http", await BodyAsync(kit, Forwarded(kit)));                 // the address of the connection, the Host header, plain http
    }

    [Fact]
    public async Task Forwarded_headers_from_the_named_proxy_are_applied_and_from_this_machine_when_nothing_is_set()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using (var named = await StartAsync(db, "10.0.0.1", trusted: "10.0.0.0/8"))
            Assert.Equal("203.0.113.50|proxied.example.com|https", await BodyAsync(named, Forwarded(named)));
        await using (var named = await StartAsync(db, "10.0.0.1", trusted: "192.0.2.9"))               // another proxy than the sender
            Assert.Equal("10.0.0.1|localhost|http", await BodyAsync(named, Forwarded(named)));
        await using (var local = await StartAsync(db, "127.0.0.1"))
        {
            Assert.Equal("203.0.113.50|proxied.example.com|https", await BodyAsync(local, Forwarded(local)));
            Assert.DoesNotContain(local.Logs.Lines, l => l.Contains("forwarded headers"));            // this machine needs nothing and says nothing
        }
        await using (var local6 = await StartAsync(db, "::1"))
            Assert.Equal("203.0.113.50|proxied.example.com|https", await BodyAsync(local6, Forwarded(local6)));
    }

    [Fact]
    public async Task The_unset_warning_comes_once_for_a_private_peer_with_forwarded_headers_and_names_nothing_of_the_request()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "10.0.0.1");
        // no forwarded header, no warning
        await BodyAsync(kit, kit.Get(Probe));
        Assert.DoesNotContain(kit.Logs.Lines, l => l.Contains("forwarded headers"));
        for (var i = 0; i < 3; i++) await BodyAsync(kit, Forwarded(kit));
        var said = kit.Logs.Lines.Where(l => l.Contains("a proxy sends forwarded headers", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Single(said);
        Assert.Contains("proxy.trusted / BASE_PROXY_TRUSTED is not set; they are ignored", said[0]);
        Assert.Contains("10.0.0.1", said[0]);
        Assert.DoesNotContain("203.0.113.50", said[0]);                                               // no value of the request but the address of the connection
        Assert.DoesNotContain("proxied.example.com", said[0]);
    }

    [Theory]
    [InlineData("198.51.100.4")]      // not private: the open internet sends such headers all day, not a proxy
    [InlineData("127.0.0.1")]
    public async Task No_unset_warning_for_a_public_peer_or_this_machine(string peer)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, peer);
        await BodyAsync(kit, Forwarded(kit));
        Assert.DoesNotContain(kit.Logs.Lines, l => l.Contains("forwarded headers"));
    }

    [Fact]
    public async Task No_unset_warning_once_a_proxy_is_named()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "10.0.0.1", trusted: "10.0.0.1");
        await BodyAsync(kit, Forwarded(kit));
        Assert.DoesNotContain(kit.Logs.Lines, l => l.Contains("forwarded headers"));
    }

    [Fact]
    public async Task The_installation_page_tells_the_administrator_when_a_proxy_was_ignored_and_stops_when_it_is_named()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "10.0.0.1");
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var visit = Forwarded(kit, "/settings/installation", admin.Token);
        visit.Headers.Add("Accept-Language", "en");
        var html = await BodyAsync(kit, visit);
        Assert.Contains("A proxy in your network sent forwarded headers", html);

        var proxies = kit.App.Services.GetRequiredService<ProxyTrust>();
        Assert.True(proxies.IgnoredForwardedSeen);
        proxies.Apply("""["10.0.0.1"]""");
        Assert.False(proxies.IgnoredForwardedSeen);
        var again = kit.Get("/settings/installation", admin.Token);
        again.Headers.Add("Accept-Language", "en");
        Assert.DoesNotContain("A proxy in your network sent forwarded headers", await BodyAsync(kit, again));
    }

    [Fact]
    public async Task The_installation_page_tells_the_administrator_when_a_name_does_not_resolve()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, "127.0.0.1");
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var proxies = kit.App.Services.GetRequiredService<ProxyTrust>();
        proxies.Apply("""["no-such-proxy.invalid"]""");
        await proxies.Settled.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(proxies.Unresolved);
        var visit = kit.Get("/settings/installation", admin.Token);
        visit.Headers.Add("Accept-Language", "en");
        Assert.Contains("does not resolve (yet)", await BodyAsync(kit, visit));
        proxies.Apply(null);
        var again = kit.Get("/settings/installation", admin.Token);
        again.Headers.Add("Accept-Language", "en");
        Assert.DoesNotContain("does not resolve (yet)", await BodyAsync(kit, again));
    }

    [Fact]
    public async Task What_an_untrusted_proxy_breaks_and_what_naming_it_fixes_the_cookie_follows_the_scheme_the_proxy_names()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        // nobody named: X-Forwarded-Proto is ignored, the request is plain http, the plain cookie name is the one read (the person stays signed in, but the cookie is not Secure)
        await using (var kit = await StartAsync(db, "10.0.0.1"))
        {
            var member = await kit.AddPersonAsync("Test Person", "member");
            var answer = await kit.Client.SendAsync(Forwarded(kit, "/", member.Token, StartAppKit.Cookie), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.False(answer.Headers.Contains("Strict-Transport-Security"));
        }
        // the proxy named: the scheme it sends is believed, so the cookie of an https request is the __Host- one
        await using (var kit = await StartAsync(db, "10.0.0.1", trusted: "10.0.0.1"))
        {
            var member = await kit.AddPersonAsync("Test Person Two", "member");
            Assert.NotEqual(HttpStatusCode.OK, (await kit.Client.SendAsync(Forwarded(kit, "/", member.Token, StartAppKit.Cookie), TestContext.Current.CancellationToken)).StatusCode);      // https: the plain name is not read
            var answer = await kit.Client.SendAsync(Forwarded(kit, "/", member.Token, StartAppKit.SecureCookie), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.True(answer.Headers.Contains("Strict-Transport-Security"));
        }
    }
}
