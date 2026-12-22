using System.Net;
using System.Net.Sockets;
using System.Text;
using Base.Core;
using Base.Web.Net;
using Xunit;

namespace Base.Tests;

/// <summary>SEC-09: the one guard for connections to an address that a person or a hub names (<see cref="Outbound"/>). Pure logic, and real local sockets for the connection itself.</summary>
public sealed class OutboundTests
{
    private static IPAddress Ip(string text) => IPAddress.Parse(WebPushTests.Dotted(text));
    private static readonly OutboundRules Public = new(), Private = new(AllowPrivate: true), Everything = new(true, null, true, true);

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("0_1_2_3")]
    [InlineData("224_0_0_1")]
    [InlineData("239_255_255_250")]
    [InlineData("255_255_255_255")]
    [InlineData("ff02::1")]
    [InlineData("169_254_169_254")]                                          // the metadata address
    [InlineData("169_254_1_1")]
    [InlineData("fe80::1")]
    [InlineData("febf::1")]
    [InlineData("fec0::1")]                                                  // the old site-local range
    [InlineData("fd00:ec2::254")]                                            // the metadata address of AWS inside the private range
    [InlineData("fd00:ec2::23")]
    [InlineData("::ffff:169_254_169_254")]                                   // mapped
    [InlineData("::ffff:0.0.0.0")]
    [InlineData("64|ff9b::a9fe:a9fe")]                                       // NAT64 around the metadata address
    [InlineData("64|ff9b:1::a9fe:a9fe")]                                     // the local-use NAT64 prefix
    [InlineData("::a9fe:a9fe")]                                              // the old IPv4-compatible form
    [InlineData("64|ff9b:1:a9fe:a9:fe00::")]                                 // the metadata address in the local-use NAT64 range, built as RFC 6052 says for a /48
    [InlineData("100_100_100_200")]                                          // the metadata address of Alibaba
    [InlineData("192_0_0_192")]                                              // the metadata address of Oracle
    [InlineData("::ffff:100_100_100_200")]
    public void Some_addresses_are_refused_by_every_set_of_rules(string address)
    {
        Assert.False(Outbound.IsAllowed(Ip(address), Public), address);
        Assert.False(Outbound.IsAllowed(Ip(address), Private), address);
        Assert.False(Outbound.IsAllowed(Ip(address), Everything), address);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("10_0_0_5")]
    [InlineData("172_16_0_1")]
    [InlineData("172_31_255_255")]
    [InlineData("192_168_1_1")]
    [InlineData("fc00::1")]
    [InlineData("fd12::1")]
    [InlineData("::ffff:10_0_0_1")]                                          // mapped
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64|ff9b::a00:1")]                                           // NAT64 around 10.0.0.1
    [InlineData("64|ff9b:1:a01:2:300::")]                                    // the local-use NAT64 range around an address of 10/8: the IPv4 address is in bytes 6, 7, 9, 10
    [InlineData("::7f00:1")]                                                 // compatible, the loopback
    public void Private_addresses_pass_only_when_private_is_allowed(string address)
    {
        Assert.True(Outbound.IsPrivate(Ip(address)), address);
        Assert.True(Outbound.IsAllowed(Ip(address), Private), address);
        Assert.False(Outbound.IsAllowed(Ip(address), Public), address);
    }

    [Theory]
    [InlineData("8_8_8_8")]
    [InlineData("172_32_0_1")]                                               // just outside 172.16/12
    [InlineData("172_15_255_255")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8_8_8_8")]
    [InlineData("64|ff9b::808:808")]                                         // NAT64 around a public address is a public address
    public void Public_addresses_pass_and_are_not_private(string address)
    {
        Assert.True(Outbound.IsAllowed(Ip(address), Public), address);
        Assert.True(Outbound.IsAllowed(Ip(address), Private), address);
        Assert.False(Outbound.IsPrivate(Ip(address)), address);
    }

    [Theory]
    [InlineData("100_64_0_1")]                                               // CGNAT
    [InlineData("192_0_2_1")]                                                // the ranges for documentation
    [InlineData("198_51_100_1")]
    [InlineData("203_0_113_1")]
    [InlineData("198_18_0_1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:7f00:1::1")]                                           // 6to4
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]                     // Teredo
    public void What_is_not_public_is_refused_unless_private_is_allowed(string address)
    {
        Assert.False(Outbound.IsAllowed(Ip(address), Public), address);
        Assert.True(Outbound.IsAllowed(Ip(address), Private), address);
    }

    [Fact]
    public void The_local_use_NAT64_range_is_refused_completely_without_private_and_judged_by_what_it_holds_with_it()
    {
        var around = IPAddress.Parse("64:ff9b:1:808:8:800::");                                                  // a public address in it
        Assert.Equal(Ip("8_8_8_8"), Outbound.Unwrap(around));
        Assert.False(Outbound.IsAllowed(around, Public));
        Assert.True(Outbound.IsAllowed(around, Private));
        Assert.False(Outbound.IsAllowed(IPAddress.Parse("64:ff9b:1::1"), Private));                            // not a translation: nothing is read out of it
        Assert.False(Outbound.IsAllowed(IPAddress.Parse("64:ff9b:1:808:8:800::1"), Private));                  // the bits after the address must be zero
    }

    [Fact]
    public void Wrapped_IPv4_is_judged_as_the_IPv4_address()
    {
        Assert.Equal(Ip("10_1_2_3"), Outbound.Unwrap(IPAddress.Parse(WebPushTests.Dotted("::ffff:10_1_2_3"))));
        Assert.Equal(Ip("10_1_2_3"), Outbound.Unwrap(IPAddress.Parse("64:ff9b::a01:203")));
        Assert.Equal(Ip("10_1_2_3"), Outbound.Unwrap(IPAddress.Parse("64:ff9b:1:a01:2:300::")));              // RFC 6052 for a /48 prefix
        Assert.Equal(IPAddress.Parse("64:ff9b:1::a01:203"), Outbound.Unwrap(IPAddress.Parse("64:ff9b:1::a01:203")));   // not built that way: stays as it is (and is refused)
        Assert.Equal(Ip("10_1_2_3"), Outbound.Unwrap(IPAddress.Parse("::a01:203")));
        Assert.Equal(IPAddress.IPv6Loopback, Outbound.Unwrap(IPAddress.IPv6Loopback));
        Assert.Equal(IPAddress.IPv6Any, Outbound.Unwrap(IPAddress.IPv6Any));
        Assert.Equal(IPAddress.Parse("2606:4700:4700::1111"), Outbound.Unwrap(IPAddress.Parse("2606:4700:4700::1111")));
    }

    [Theory]
    [InlineData("mail.example.com", 993, true)]
    [InlineData("MAIL.example.com.", 993, true)]                             // case and a trailing dot do not matter
    [InlineData("mail.example.com", 25, false)]                              // not in the set
    [InlineData("mail.example.com", 0, false)]
    [InlineData("mail.example.com", 70000, false)]
    [InlineData("192.0.2.7", 993, false)]                                    // a number instead of a name
    [InlineData("[2001:db8::1]", 993, false)]
    [InlineData("2130706433", 993, false)]                                   // a number in disguise
    [InlineData("0x7f000001", 993, false)]
    [InlineData("localhost", 993, false)]
    [InlineData("localhost.", 993, false)]
    [InlineData("sub.localhost", 993, false)]
    [InlineData("nas.local", 993, false)]
    [InlineData("box.internal", 993, false)]
    [InlineData("printer.lan", 993, false)]
    [InlineData("router.home.arpa", 993, false)]
    [InlineData("intranet", 993, false)]                                     // a name without a dot
    [InlineData("", 993, false)]
    [InlineData("a b.example.com", 993, false)]
    public void The_form_of_a_typed_server_is_checked_against_the_rules(string host, int port, bool ok)
        => Assert.Equal(ok, Outbound.CheckHost(host, port, new OutboundRules(Ports: new HashSet<int> { 993, 465, 587 })).Ok);

    [Fact]
    public void Literals_and_local_names_are_allowed_only_when_the_rules_say_so()
    {
        Assert.False(Outbound.CheckHost(WebPushTests.Dotted("8_8_8_8"), 80, Public).Ok);
        Assert.True(Outbound.CheckHost(WebPushTests.Dotted("8_8_8_8"), 80, new OutboundRules(AllowLiterals: true)).Ok);
        Assert.False(Outbound.CheckHost(WebPushTests.Dotted("10_0_0_5"), 80, new OutboundRules(AllowLiterals: true)).Ok);            // a literal is judged at once: not public
        Assert.True(Outbound.CheckHost(WebPushTests.Dotted("10_0_0_5"), 80, new OutboundRules(AllowPrivate: true, AllowLiterals: true)).Ok);
        Assert.False(Outbound.CheckHost(WebPushTests.Dotted("169_254_169_254"), 80, Everything).Ok);                                 // never
        Assert.False(Outbound.CheckHost(WebPushTests.Dotted("[::ffff:169_254_169_254]"), 80, Everything).Ok);
        Assert.False(Outbound.CheckHost("nas.local", 80, Private).Ok);
        Assert.True(Outbound.CheckHost("nas.local", 80, new OutboundRules(AllowLocalNames: true)).Ok);
        Assert.True(Outbound.CheckHost("localhost", 80, Everything).Ok);
    }

    [Theory]
    [InlineData("https://paperless.example.com", true)]
    [InlineData("https://paperless.example.com:8000/path?x=1#frag", true)]
    [InlineData("http://paperless.example.com:8000/path", false)]            // plain http is refused at once without private (it would be refused at the connection)
    [InlineData("ftp://paperless.example.com", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("paperless.example.com", false)]                             // not an address
    [InlineData("https|//user:pw@paperless.example.com", false)]
    [InlineData("https|//192_0_2_7", false)]
    [InlineData("https://localhost:8000", false)]
    [InlineData("https://[::ffff:127.0.0.1]", false)]
    [InlineData("", false)]
    public void A_typed_address_is_checked(string text, bool ok) => Assert.Equal(ok, Outbound.CheckAddress(WebPushTests.Dotted(text), Public).Ok);

    [Fact]
    public void Plain_http_is_refused_with_its_own_code_unless_private_is_allowed()
    {
        Assert.Equal("outbound.plain_http", Outbound.CheckAddress("http://paperless.example.com", Public).Error!.Code);
        Assert.True(Outbound.CheckAddress("http://paperless.example.com:8000/x", Private).Ok);
        Assert.Equal("outbound.local_name", Outbound.CheckAddress(WebPushTests.Dotted("https|//runner"), Private).Error!.Code);
        Assert.True(Outbound.CheckAddress(WebPushTests.Dotted("http|//runner_lan:8000"), Everything).Ok);
    }

    [Fact]
    public void A_checked_address_comes_back_parsed_and_the_port_rule_uses_the_default_port()
    {
        var rules = new OutboundRules(Ports: new HashSet<int> { 443 });
        Assert.Equal("https://push.example.com/x", Outbound.CheckAddress(" https://push.example.com/x ", rules).Value.ToString());
        Assert.True(Outbound.CheckAddress("https://push.example.com:443/x", rules).Ok);
        Assert.False(Outbound.CheckAddress("https://push.example.com:8443/x", rules).Ok);
        Assert.False(Outbound.CheckAddress("http://push.example.com/x", rules).Ok);                             // http is port 80
    }

    // ---- real sockets ----

    /// <summary>A server on this machine that answers each request with one fixed answer and counts the requests.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _answer;
        private int _requests;
        public int Port { get; }
        public int Requests => Volatile.Read(ref _requests);

        public Server(string answer)
        {
            _answer = answer;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    if (await stream.ReadAsync(new byte[4096]) > 0) { Interlocked.Increment(ref _requests); await stream.WriteAsync(Encoding.ASCII.GetBytes(_answer)); }
                }
            }
            catch (Exception) { /* stopped */ }
        }

        public void Dispose() => _listener.Stop();
    }

    private const string Ok = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";
    private static readonly IPAddress ThePublic = Ip("8_8_8_8");

    private static async Task<(string? Body, Exception? Refused)> GetAsync(OutboundRules rules, string url, params IPAddress[] resolvesTo)
    {
        Outbound.TestResolve.Value = _ => resolvesTo;
        try
        {
            using var handler = Outbound.CreateHandler(rules);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            return (await http.GetStringAsync(url), null);
        }
        catch (HttpRequestException e) { return (null, e); }
        finally { Outbound.TestResolve.Value = null; }
    }

    [Fact]
    public async Task The_handler_connects_to_the_address_the_name_resolves_to_when_the_rules_allow_it()
    {
        using var server = new Server(Ok);
        var (body, refused) = await GetAsync(new OutboundRules(AllowPrivate: true), $"http://runner.example.com:{server.Port}/", IPAddress.Loopback);
        Assert.Null(refused);
        Assert.Equal("ok", body);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task The_handler_refuses_a_name_that_resolves_to_a_private_address_unless_private_is_allowed_and_never_connects()
    {
        using var server = new Server(Ok);
        var (body, refused) = await GetAsync(Public, $"https://runner.example.com:{server.Port}/", IPAddress.Loopback);
        Assert.Null(body);
        Assert.IsType<OutboundRefusedException>(refused!.GetBaseException());
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task A_name_with_a_public_and_a_private_address_is_refused_as_a_whole()
    {
        using var server = new Server(Ok);
        var (body, refused) = await GetAsync(Public, $"https://runner.example.com:{server.Port}/", ThePublic, IPAddress.Loopback);
        Assert.Null(body);
        Assert.NotNull(refused);
        (body, refused) = await GetAsync(Public, $"https://runner.example.com:{server.Port}/", IPAddress.Loopback, ThePublic);
        Assert.Null(body);
        Assert.NotNull(refused);
        (body, refused) = await GetAsync(Private, $"https://runner.example.com:{server.Port}/", IPAddress.Loopback, IPAddress.Parse(WebPushTests.Dotted("169_254_169_254")));
        Assert.Null(body);
        Assert.NotNull(refused);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task With_skip_refused_the_addresses_that_pass_are_used()
    {
        using var server = new Server(Ok);
        var (body, refused) = await GetAsync(new OutboundRules(AllowPrivate: true, SkipRefused: true), $"http://runner.example.com:{server.Port}/", ThePublic, IPAddress.Loopback);
        Assert.Null(refused);
        Assert.Equal("ok", body);
    }

    [Fact]
    public async Task Plain_http_goes_only_to_a_private_address()
    {
        using var server = new Server(Ok);
        // a public address (here the one of a name that resolves to it) is not reached in clear, whatever the rules
        Assert.NotNull((await GetAsync(Private, $"http://runner.example.com:{server.Port}/", ThePublic)).Refused);
        // and without private allowed there is no plain http at all
        Assert.NotNull((await GetAsync(Public, $"http://runner.example.com:{server.Port}/", IPAddress.Loopback)).Refused);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task The_handler_checks_the_port_and_the_name_again_on_its_own()
    {
        using var server = new Server(Ok);
        var rules = new OutboundRules(AllowPrivate: true, Ports: new HashSet<int> { 1 });
        Assert.NotNull((await GetAsync(rules, $"http://runner.example.com:{server.Port}/", IPAddress.Loopback)).Refused);
        Assert.NotNull((await GetAsync(new OutboundRules(AllowPrivate: true), $"http://localhost:{server.Port}/", IPAddress.Loopback)).Refused);   // a local name, not allowed
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using var other = new Server(Ok);
        using var server = new Server($"HTTP/1.1 302 Found\r\nLocation: http://runner.example.com:{other.Port}/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        Outbound.TestResolve.Value = _ => [IPAddress.Loopback];
        try
        {
            using var handler = Outbound.CreateHandler(Private);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            using var response = await http.GetAsync($"http://runner.example.com:{server.Port}/");
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        }
        finally { Outbound.TestResolve.Value = null; }
        Assert.Equal(1, server.Requests);
        Assert.Equal(0, other.Requests);
    }

    [Fact]
    public void A_client_with_the_handler_asks_for_HTTP_1_1_and_never_for_a_higher_version()
    {
        // HTTP/3 does not use the connect check; the framework asks for it only when the version of the client or the request is raised (SEC-09)
        using var http = new HttpClient(Outbound.CreateHandler(Public));
        Assert.Equal(HttpVersion.Version11, http.DefaultRequestVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, http.DefaultVersionPolicy);
    }

    [Fact]
    public void The_handler_has_no_redirect_proxy_or_cookie()
    {
        using var handler = Outbound.CreateHandler(Public);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task ConnectAsync_gives_the_bare_connection_to_a_checked_address_and_refuses_the_others()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accepted = Task.Run(async () => { using var c = await listener.AcceptTcpClientAsync(); await c.GetStream().WriteAsync("* OK ready\r\n"u8.ToArray()); await Task.Delay(300); });
            Outbound.TestResolve.Value = _ => [IPAddress.Loopback];
            try
            {
                var rules = new OutboundRules(AllowPrivate: true, Ports: new HashSet<int> { port });
                await using (var stream = await Outbound.ConnectAsync("mail.example.com", port, rules, default))
                {
                    var buffer = new byte[64];
                    var n = await stream.ReadAsync(buffer);
                    Assert.Equal("* OK ready\r\n", Encoding.ASCII.GetString(buffer, 0, n));
                }
                await accepted;
                // the public-only rules, a port outside the set, a number and a local name are refused before any connection
                Assert.Equal("outbound.private", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("mail.example.com", port, new OutboundRules(Ports: new HashSet<int> { port }), default))).Code);
                Assert.Equal("outbound.port", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("mail.example.com", port + 1, rules, default))).Code);
                Assert.Equal("outbound.literal", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("127.0.0.1", port, rules, default))).Code);
                Assert.Equal("outbound.local_name", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("mail.local", port, rules, default))).Code);
                // a name with a public and a private address
                Outbound.TestResolve.Value = _ => [ThePublic, IPAddress.Loopback];
                await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("mail.example.com", port, new OutboundRules(Ports: new HashSet<int> { port }), default));
                // a name that resolves to nothing
                Outbound.TestResolve.Value = _ => [];
                Assert.Equal("outbound.unresolved", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("mail.example.com", port, rules, default))).Code);
            }
            finally { Outbound.TestResolve.Value = null; }
        }
        finally { listener.Stop(); }
    }

    // ---- BlockOwn: the server itself and the networks of its own interfaces (SEC-09, Remote decision 24); no real interface is read ----

    private static IPNetwork Net(string cidr) => IPNetwork.Parse(cidr);
    private static readonly IPNetwork[] OwnNets = [Net("192.0.2.0/24"), Net("2001:db8:1::/64")];       // "the database network" and an IPv6 one
    private static readonly OutboundRules BlockOwnRules = new(AllowPrivate: true, BlockOwn: true);

    private static T WithOwn<T>(IReadOnlyList<IPNetwork> own, Func<T> run)
    {
        Outbound.TestOwnNetworks.Value = () => own;
        try { return run(); }
        finally { Outbound.TestOwnNetworks.Value = null; }
    }

    [Fact]
    public void BlockOwn_refuses_an_address_in_an_own_network_and_allows_another_private_network()
    {
        WithOwn(OwnNets, () =>
        {
            Assert.False(Outbound.IsAllowed(Ip("192_0_2_9"), BlockOwnRules));
            Assert.False(Outbound.IsAllowed(Ip("2001:db8:1::5"), BlockOwnRules));
            Assert.True(Outbound.IsAllowed(Ip("198_51_100_7"), BlockOwnRules));         // a LAN machine
            Assert.True(Outbound.IsAllowed(Ip("10_20_30_40"), BlockOwnRules));
            Assert.True(Outbound.IsAllowed(Ip("8_8_8_8"), BlockOwnRules));
            return 0;
        });
    }

    [Fact]
    public void BlockOwn_refuses_the_loopback_even_with_private_allowed_and_even_without_own_networks()
    {
        WithOwn([], () =>
        {
            foreach (var a in new[] { "127_0_0_1", "127_8_8_8", "::1", "::ffff:127_0_0_1" })
            {
                Assert.False(Outbound.IsAllowed(Ip(a), BlockOwnRules), a);
                Assert.True(Outbound.IsAllowed(Ip(a), Private), a);                      // without BlockOwn unchanged
            }
            Assert.True(Outbound.IsAllowed(Ip("198_51_100_7"), BlockOwnRules));         // an empty read blocks nothing else
            return 0;
        });
    }

    [Fact]
    public void An_exception_lifts_the_own_network_refusal_only()
    {
        var rules = BlockOwnRules with { OwnExceptions = [Net("192.0.2.0/25")] };
        WithOwn(OwnNets, () =>
        {
            Assert.True(Outbound.IsAllowed(Ip("192_0_2_9"), rules));
            Assert.False(Outbound.IsAllowed(Ip("192_0_2_200"), rules));                 // in the own network, outside the exception
            return 0;
        });
    }

    [Fact]
    public void An_exception_never_lifts_an_own_address_a_gateway_or_the_loopback()
    {
        // the LAN is excepted; the server's own address and its gateway (the /32 entries) and the loopback stay refused, the rest of the subnet passes
        var rules = BlockOwnRules with { OwnExceptions = [Net("192.0.2.0/24"), Net("127.0.0.0/8"), Net("2001:db8:1::/64")] };
        var own = new[] { Net("192.0.2.0/24"), Net("192.0.2.5/32"), Net("192.0.2.1/32"), Net("2001:db8:1::/64"), Net("2001:db8:1::5/128") };
        WithOwn(own, () =>
        {
            Assert.False(Outbound.IsAllowed(Ip("192_0_2_5"), rules));                   // the server
            Assert.False(Outbound.IsAllowed(Ip("192_0_2_1"), rules));                   // its gateway
            Assert.False(Outbound.IsAllowed(Ip("::ffff:192_0_2_5"), rules));
            Assert.False(Outbound.IsAllowed(Ip("2001:db8:1::5"), rules));
            Assert.False(Outbound.IsAllowed(Ip("127_0_0_1"), rules));
            Assert.False(Outbound.IsAllowed(Ip("::1"), rules));
            Assert.True(Outbound.IsAllowed(Ip("192_0_2_9"), rules));                    // another machine of the LAN
            Assert.True(Outbound.IsAllowed(Ip("2001:db8:1::9"), rules));
            Assert.Equal("outbound.own_network", Outbound.CheckHost("192.0.2.5", 443, rules with { AllowLiterals = true }).Error!.Code);
            return 0;
        });
    }

    [Theory]
    [InlineData("2002:c000:205::1")]                  // 6to4
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]   // Teredo
    [InlineData("::ffff:0:c000:205")]                 // SIIT
    public void BlockOwn_refuses_tunnel_addresses_outright_even_with_an_exception(string address)
    {
        var rules = BlockOwnRules with { OwnExceptions = [Net("2002::/16"), Net("2001::/32"), Net("::ffff:0:0:0/96")] };
        WithOwn([], () =>
        {
            Assert.False(Outbound.IsAllowed(Ip(address), rules), address);
            Assert.True(Outbound.IsAllowed(Ip(address), Private), address);             // not BlockOwn: as before
            Assert.Equal("outbound.own_network", Outbound.CheckHost("[" + address + "]", 443, rules with { AllowLiterals = true }).Error!.Code);
            return 0;
        });
    }

    [Fact]
    public void A_failed_or_partial_read_of_the_interfaces_never_replaces_a_good_list_and_is_not_kept_without_one()
    {
        var calls = 0;
        var step = 0;
        var good = new List<IPNetwork> { Net("192.0.2.0/24") };
        var partial = new List<IPNetwork> { Net("198.51.100.0/24") };
        var cache = new Outbound.OwnNetworkCache(() => { calls++; return step switch { 0 => (partial, false), 1 => (good, true), 2 => (partial, false), _ => ([], true) }; }, TimeSpan.FromHours(1));
        var first = cache.Get();                 // nothing good yet: served once, failing closed (every private range counts as own)
        Assert.Contains(partial[0], first);
        Assert.All(Outbound.OwnNetworkCache.Unread, n => Assert.Contains(n, first));
        step = 1;
        Assert.Same(good, cache.Get());          // read again (the failed one was not kept), now kept
        Assert.Equal(2, calls);
        Assert.Same(good, cache.Get());          // from the cache: no read
        Assert.Equal(2, calls);
        var again = new Outbound.OwnNetworkCache(() => { calls++; return step == 2 ? (partial, false) : (good, true); }, TimeSpan.Zero);
        step = 1; Assert.Same(good, again.Get());
        step = 2; Assert.Same(good, again.Get());    // the read is due, fails, and the last good list stays
    }

    [Fact]
    public void A_prefix_of_0_or_an_invalid_one_falls_back_to_the_ipv4_mask_and_then_to_the_address()
    {
        var a = Ip("192_0_2_5");
        Assert.Equal(24, Outbound.EffectivePrefix(a, 24, null));
        Assert.Equal(24, Outbound.EffectivePrefix(a, 0, IPAddress.Parse(WebPushTests.Dotted("255_255_255_0"))));
        Assert.Equal(20, Outbound.EffectivePrefix(a, 99, IPAddress.Parse(WebPushTests.Dotted("255_255_240_0"))));
        Assert.Equal(32, Outbound.EffectivePrefix(a, 0, null));
        Assert.Equal(32, Outbound.EffectivePrefix(a, 0, IPAddress.Any));
        Assert.Equal(128, Outbound.EffectivePrefix(Ip("2001:db8:1::5"), 0, null));
    }

    [Fact]
    public void An_exception_never_lifts_link_local_metadata_multicast_any_or_the_refusal_of_a_private_address()
    {
        var everything = new[] { Net("0.0.0.0/0"), Net("::/0") };
        var own = new[] { Net("0.0.0.0/0"), Net("::/0") };
        var rules = new OutboundRules(AllowPrivate: true, BlockOwn: true, OwnExceptions: everything);
        var publicOnly = new OutboundRules(AllowPrivate: false, BlockOwn: true, OwnExceptions: everything);
        WithOwn(own, () =>
        {
            foreach (var a in new[] { "169_254_1_1", "169_254_169_254", "fe80::1", "fd00:ec2::254", "224_0_0_1", "ff02::1", "0.0.0.0", "::", "100_100_100_200", "192_0_0_192", "::ffff:169_254_169_254" })
                Assert.False(Outbound.IsAllowed(Ip(a), rules), a);
            foreach (var a in new[] { "192_0_2_9", "10_0_0_5", "127_0_0_1", "::1", "198_51_100_7" })
                Assert.False(Outbound.IsAllowed(Ip(a), publicOnly), a);                 // AllowPrivate=false stays refused
            Assert.True(Outbound.IsAllowed(Ip("8_8_8_8"), publicOnly));                  // a public address that is excepted passes
            return 0;
        });
    }

    [Fact]
    public void An_IPv4_address_inside_an_IPv6_one_is_judged_unwrapped_against_the_own_networks()
    {
        WithOwn(OwnNets, () =>
        {
            Assert.False(Outbound.IsAllowed(Ip("::ffff:192_0_2_9"), BlockOwnRules));
            Assert.False(Outbound.IsAllowed(Ip("64|ff9b::c000:209"), BlockOwnRules));    // NAT64 around 192.0.2.9
            Assert.True(Outbound.IsAllowed(Ip("::ffff:198_51_100_7"), BlockOwnRules));
            Assert.True(Outbound.IsAllowed(Ip("::ffff:192_0_2_9"), BlockOwnRules with { OwnExceptions = [Net("192.0.2.9/32")] }));
            return 0;
        });
    }

    [Fact]
    public void A_typed_number_in_an_own_network_has_its_own_code()
    {
        var rules = BlockOwnRules with { AllowLiterals = true };
        WithOwn(OwnNets, () =>
        {
            Assert.Equal("outbound.own_network", Outbound.CheckHost("192.0.2.9", 443, rules).Error!.Code);
            Assert.Equal("outbound.own_network", Outbound.CheckHost("[2001:db8:1::5]", 443, rules).Error!.Code);
            Assert.Equal("outbound.own_network", Outbound.CheckHost("127.0.0.1", 443, rules).Error!.Code);
            Assert.True(Outbound.CheckHost("198.51.100.7", 443, rules).Ok);
            Assert.Equal("outbound.private", Outbound.CheckHost(WebPushTests.Dotted("169_254_169_254"), 443, rules).Error!.Code);
            Assert.Equal("outbound.private", Outbound.CheckHost("127.0.0.1", 443, rules with { AllowPrivate = false }).Error!.Code);
            Assert.True(Outbound.CheckHost("192.0.2.9", 443, rules with { OwnExceptions = [Net("192.0.2.0/24")] }).Ok);
            return 0;
        });
    }

    [Fact]
    public async Task A_name_with_an_own_and_a_LAN_address_is_refused_as_a_whole_with_the_own_network_code()
    {
        var lan = IPAddress.Parse("198.51.100.7");
        Outbound.TestOwnNetworks.Value = () => OwnNets;
        Outbound.TestResolve.Value = _ => [lan, Ip("192_0_2_9")];
        try
        {
            foreach (var rules in new[] { BlockOwnRules, BlockOwnRules with { OwnExceptions = [Net("203.0.113.0/24")] } })
            {
                Assert.Equal("outbound.own_network", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("db.example.com", 5432, rules, default))).Code);
                var (body, refused) = await GetAsync(rules, "https://db.example.com/", lan, Ip("192_0_2_9"));
                Assert.Null(body);
                Assert.Equal("outbound.own_network", ((OutboundRefusedException)refused!.GetBaseException()).Code);
            }
            // only own addresses, with SkipRefused: still refused with the same code
            Outbound.TestResolve.Value = _ => [Ip("192_0_2_9")];
            Assert.Equal("outbound.own_network", (await Assert.ThrowsAsync<OutboundRefusedException>(() => Outbound.ConnectAsync("db.example.com", 5432, BlockOwnRules with { SkipRefused = true }, default))).Code);
        }
        finally { Outbound.TestResolve.Value = null; Outbound.TestOwnNetworks.Value = null; }
    }

    [Fact]
    public void With_skip_refused_and_BlockOwn_only_the_addresses_that_pass_are_used()
    {
        var lan = IPAddress.Parse("198.51.100.7");
        var mixed = new[] { Ip("192_0_2_9"), lan, IPAddress.Loopback };
        WithOwn(OwnNets, () =>
        {
            Assert.Equal([lan], Outbound.Select(mixed, BlockOwnRules with { SkipRefused = true }, plain: false));
            Assert.Empty(Outbound.Select(mixed, BlockOwnRules, plain: false));                              // as a whole refused
            Assert.Empty(Outbound.Select([Ip("192_0_2_9"), IPAddress.Loopback], BlockOwnRules with { SkipRefused = true }, plain: false));
            Assert.Equal(mixed, Outbound.Select(mixed, Private with { SkipRefused = true }, plain: false)); // without BlockOwn all pass
            return 0;
        });
    }

    [Fact]
    public void Without_BlockOwn_nothing_changes_whatever_the_own_networks_and_exceptions_are()
    {
        WithOwn(OwnNets, () =>
        {
            foreach (var a in new[] { "192_0_2_9", "127_0_0_1", "::1", "198_51_100_7", "8_8_8_8", "169_254_1_1" })
            {
                Assert.Equal(Outbound.IsAllowed(Ip(a), Private), Outbound.IsAllowed(Ip(a), new OutboundRules(AllowPrivate: true, OwnExceptions: [Net("192.0.2.0/24")])));
                Assert.Equal(Outbound.IsAllowed(Ip(a), Public), Outbound.IsAllowed(Ip(a), new OutboundRules(BlockOwn: false)));
            }
            Assert.True(Outbound.IsAllowed(Ip("192_0_2_9"), Private));
            Assert.True(Outbound.IsAllowed(Ip("127_0_0_1"), Private));
            return 0;
        });
    }

    [Fact]
    public void ParseNetworks_reads_networks_and_single_addresses_and_names_every_wrong_entry()
    {
        var good = Outbound.ParseNetworks("192.0.2.0/24, 198.51.100.7  2001:db8::/32\n2001:db8::1\r\n 10.0.0.0/8,");
        Assert.True(good.Ok);
        Assert.Equal(["192.0.2.0/24", "198.51.100.7/32", "2001:db8::/32", "2001:db8::1/128", "10.0.0.0/8"], good.Value.Select(n => n.ToString()));
        Assert.Equal("192.0.2.0/24", Outbound.ParseNetworks("192.0.2.77/24").Value[0].ToString());       // host bits are cleared
        Assert.Empty(Outbound.ParseNetworks("").Value);
        Assert.Empty(Outbound.ParseNetworks("  , \n").Value);

        var nonsense = WebPushTests.Dotted("999_1_1_1");
        var bad = Outbound.ParseNetworks($"192.0.2.0/24 example.com 10.0.0.0/33 {nonsense} 192.0.2.0/ ::1/129 fe80::1%eth0 198.51.100.0/-1");
        Assert.False(bad.Ok);
        Assert.Equal("outbound.networks", bad.Error!.Code);
        Assert.Equal(ErrorKind.Invalid, bad.Error.Kind);
        Assert.Equal(["10.0.0.0/33", "192.0.2.0/", "198.51.100.0/-1", nonsense, "::1/129", "example.com", "fe80::1%eth0"], bad.Error.Fields!.Keys.Order(StringComparer.Ordinal));
        Assert.All(["example.com", "10.0.0.0/33", nonsense], w => Assert.Contains(w, bad.Error.Message));
        Assert.DoesNotContain("192.0.2.0/24", bad.Error.Message);
    }

    [Fact]
    public void ParseNetworks_refuses_loose_forms_wide_prefixes_loopback_and_IPv4_inside_IPv6()
    {
        foreach (var entry in new[] { "192.0.2", "10", WebPushTests.Dotted("3232235777"), WebPushTests.Dotted("0x7f_0_0_1"), WebPushTests.Dotted("010_0_0_1"), "10.0.0.0/7", "0.0.0.0/0", "::/0", "2001:db8::/15",
                     "127.0.0.0/8", "127.0.0.1", "::1", "::/16", "::ffff:192.0.2.1", "::ffff:c000:201", "64:ff9b::c000:201", "::c000:201", "192.0.2.1/24/1" })
        {
            var result = Outbound.ParseNetworks("198.51.100.0/24 " + entry);
            Assert.False(result.Ok, entry);
            Assert.Equal("outbound.networks", result.Error!.Code);
            Assert.Equal([entry], result.Error.Fields!.Keys);
        }
        Assert.True(Outbound.ParseNetworks("10.0.0.0/8 2001:db8::/16 192.0.2.1 2001:db8::5").Ok);
    }

    [Fact]
    public void ParseNetworks_takes_at_most_50_entries()
    {
        string List(int n) => string.Join(',', Enumerable.Range(1, n).Select(i => $"192.0.2.{i}"));
        Assert.Equal(50, Outbound.ParseNetworks(List(50)).Value.Count);
        Assert.Equal("outbound.networks", Outbound.ParseNetworks(List(51)).Error!.Code);
    }
}
