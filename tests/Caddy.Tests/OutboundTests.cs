using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>What the app may contact on an administrator's word: the provider and the two address services (review of milestone 3, points 4 and 7 to 9).</summary>
public class OutboundTests
{
    private static DnsAccount Account(string endpoint, bool plain) => new(Guid.NewGuid(), "12345", endpoint, "k", "p", plain);

    [Fact]
    public async Task Plain_http_to_the_provider_is_refused_unless_the_development_setup_allows_it_and_the_setup_is_not_a_setting()
    {
        var refused = await new NetcupClient().RecordsAsync(Account("http://provider.example.com/x", plain: false), "example.com", default);
        Assert.Equal("dns.endpoint_insecure", refused.Error!.Code);
        // the flag of every account comes from the host environment: no row of the settings table can switch it on
        Assert.Equal(DevSetup.IsOn, new DnsAccount(Guid.Empty, "1", "", "", "", DevSetup.IsOn).AllowPlainHttp);
    }

    private sealed class Urls(params string[] urls) : Caddy.Proxy.IProxySettingsSource
    {
        public Task<Caddy.Proxy.ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(new Caddy.Proxy.ProxySettings(DdnsServicesV4: urls));
    }

    [Fact]
    public async Task An_address_service_that_sends_its_headers_and_then_waits_cannot_stall_the_question()
    {
        using var listener = new System.Net.HttpListener();
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start(); var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var stall = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch { return; }
                c.Response.SendChunked = true; c.Response.OutputStream.Write("1"u8); c.Response.OutputStream.Flush();   // the headers and one byte, then silence
                _ = stall.Task.ContinueWith(_ => { try { c.Response.Abort(); } catch { } });
            }
        });
        var finder = new AddressFinder(new Urls($"http://127.0.0.1:{port}/a", $"http://127.0.0.1:{port}/b")) { Timeout = TimeSpan.FromSeconds(1) };
        var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(20));                    // what the old code waited for
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var answers = await finder.FindAsync(false, allowPlainHttp: true, shutdown.Token);
        stall.SetResult(); listener.Stop();
        Assert.Equal((null, null), (answers.A, answers.B));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
    }

    [Theory]
    [InlineData("127.0.0.1", false)] [InlineData("10.1.2.3", false)] [InlineData("172.20.0.1", false)] [InlineData("192.168.0.9", false)] [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)] [InlineData("::1", false)] [InlineData("fe80::1", false)] [InlineData("fd00::5", false)] [InlineData("::ffff:10.0.0.1", false)] [InlineData("0.0.0.0", false)]
    [InlineData("203.0.113.5", true)] [InlineData("2001:db8::1", true)] [InlineData("192.0.0.9", false)] [InlineData("198.18.0.1", false)] [InlineData("198.19.255.254", false)] [InlineData("64:ff9b::cb00:7105", false)] [InlineData("::203.0.113.5", false)]
    public void Internal_targets_are_refused_outside_the_development_setup(string address, bool allowed) => Assert.Equal(allowed, Outbound.Allowed(System.Net.IPAddress.Parse(address), development: false));

    [Fact]
    public void In_the_development_setup_this_machine_and_the_fakes_are_allowed_but_never_the_unspecified_address()
    {
        Assert.True(Outbound.Allowed(System.Net.IPAddress.Loopback, development: true)); Assert.True(Outbound.Allowed(System.Net.IPAddress.Parse("172.20.0.5"), development: true));
        Assert.False(Outbound.Allowed(System.Net.IPAddress.Any, development: true));
    }

    private static System.Net.HttpListener Listen(out int port, Func<System.Net.HttpListenerContext, Task> answer)
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start(); port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var l = new System.Net.HttpListener(); l.Prefixes.Add($"http://127.0.0.1:{port}/"); l.Start();
        _ = Task.Run(async () => { while (l.IsListening) { try { var c = await l.GetContextAsync(); _ = answer(c); } catch { return; } } });
        return l;
    }

    [Fact]
    public async Task A_connection_to_this_machine_is_refused_outside_development_and_made_inside_it()
    {
        using var l = Listen(out var port, async c => { c.Response.OutputStream.Write("ok"u8); c.Response.Close(); await Task.CompletedTask; });
        using var strict = Outbound.Client(false, TimeSpan.FromSeconds(5), 1024);
        await Assert.ThrowsAsync<HttpRequestException>(() => strict.GetStringAsync($"http://127.0.0.1:{port}/"));
        using var dev = Outbound.Client(true, TimeSpan.FromSeconds(5), 1024);
        Assert.Equal("ok", await dev.GetStringAsync($"http://127.0.0.1:{port}/"));
    }

    [Fact]
    public async Task A_list_of_one_service_or_two_names_of_one_host_is_an_error_and_not_the_defaults()
    {
        foreach (var urls in new[] { new[] { "https://a.example.com/" }, ["https://a.example.com/x", "https://A.example.com/y"] })
        {
            var answers = await new AddressFinder(new Urls(urls)).FindAsync(false, false, default);
            Assert.Equal((null, null, "ddns.services_invalid"), (answers.A, answers.B, answers.Problem));
        }
    }

    [Fact]
    public async Task A_provider_answer_larger_than_the_limit_is_refused_without_being_taken_whole()
    {
        using var l = Listen(out var port, async c => { var big = new byte[3 << 20]; Array.Fill(big, (byte)'x'); try { c.Response.ContentLength64 = big.Length; await c.Response.OutputStream.WriteAsync(big); c.Response.Close(); } catch { } });
        var account = new DnsAccount(Guid.NewGuid(), "12345", $"http://127.0.0.1:{port}/", "k", "p", AllowPlainHttp: true);
        var r = await new NetcupClient().RecordsAsync(account, "example.com", default);
        Assert.False(r.Ok); Assert.Equal("dns.provider_error", r.Error!.Code);
    }

    [Fact]
    public async Task A_provider_body_that_stalls_ends_the_call_within_the_timeout_and_frees_the_account_lock()
    {
        var calls = 0; var release = new TaskCompletionSource();
        using var l = Listen(out var port, async c =>
        {
            if (Interlocked.Increment(ref calls) == 1) { c.Response.ContentLength64 = 1000; await c.Response.OutputStream.WriteAsync("{"u8.ToArray()); await c.Response.OutputStream.FlushAsync(); await release.Task; }
            else { c.Response.OutputStream.Write("{\"status\":\"error\",\"shortmessage\":\"x\"}"u8); c.Response.Close(); }
        });
        var account = new DnsAccount(Guid.NewGuid(), "12345", $"http://127.0.0.1:{port}/", "k", "p", AllowPlainHttp: true);
        var old = NetcupClient.CallTimeout; NetcupClient.CallTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            var first = await new NetcupClient().RecordsAsync(account, "example.com", default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("dns.unreachable", first.Error!.Code);
            var second = await new NetcupClient().RecordsAsync(account, "example.com", default).WaitAsync(TimeSpan.FromSeconds(5));   // would wait for ever if the lock were still held
            Assert.Equal("dns.provider_error", second.Error!.Code);
        }
        finally { NetcupClient.CallTimeout = old; release.TrySetResult(); }
    }

    [Fact]
    public async Task A_malformed_success_answer_is_a_provider_error_and_not_a_throw()
    {
        using var l = Listen(out var port, c => { c.Response.OutputStream.Write("{\"status\":\"success\",\"responsedata\":\"text\"}"u8); c.Response.Close(); return Task.CompletedTask; });
        var account = new DnsAccount(Guid.NewGuid(), "12345", $"http://127.0.0.1:{port}/", "k", "p", AllowPlainHttp: true);
        var r = await new NetcupClient().RecordsAsync(account, "example.com", default);
        Assert.Equal("dns.provider_error", r.Error!.Code);
    }

    [Fact]
    public void The_setting_of_the_address_services_refuses_plain_http_and_one_host_twice_and_takes_two_services()
    {
        string? Check(string key, string json) => ProxySettingRules.All.Single(r => r.Key == key).Normalize(System.Text.Json.JsonDocument.Parse(json).RootElement);
        foreach (var key in new[] { ProxySettingRules.DdnsServicesV4, ProxySettingRules.DdnsServicesV6 })
        {
            Assert.NotNull(Check(key, """["https://a.example.com/ip","https://b.example.com/ip"]"""));
            Assert.NotNull(Check(key, "[]"));                                                        // empty: the defaults
            Assert.Null(Check(key, """["https://a.example.com/x","https://A.example.com/y"]"""));   // one host twice
            Assert.Null(Check(key, """["https://a.example.com/ip",""]"""));                         // an empty entry
            if (!DevSetup.IsOn) Assert.Null(Check(key, """["https://a.example.com/ip","http://b.example.com/ip"]"""));
        }
    }
}
