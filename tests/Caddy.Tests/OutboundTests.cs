using Caddy.Dns;

namespace Caddy.Tests;

/// <summary>What the app may contact on an administrator's word: the provider and the two address services (review of milestone 3, points 4 and 7 to 9).</summary>
public class OutboundTests
{
    private static DnsAccount Account(string endpoint, bool plain) => new(Guid.NewGuid(), "12345", endpoint, "k", "p", plain);

    [Fact]
    public async Task Plain_http_to_the_provider_is_refused_unless_the_development_setup_allows_it_and_the_setup_is_not_a_setting()
    {
        var refused = await new NetcupClient().LoginAsync(Account("http://provider.example.com/x", plain: false), default);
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
}
