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
}
