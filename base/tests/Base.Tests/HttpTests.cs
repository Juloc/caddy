using System.Net;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// The two rules over HTTP of 0.x that need no server: the content policy and who is believed as a proxy. The rest of what this class held (headers, the cookie, the guard, the body limits, health,
/// settings, errors) is proved against the pages of 1.0 in <see cref="PageGuardTests"/>, <see cref="DoorPageTests"/>, <see cref="ContractPwaTests"/>, <see cref="SettingsPageTests"/>,
/// <see cref="StartAppPageTests"/> and <see cref="ErrorPageTests"/>; <see cref="RulebookTests"/> names where each test of 0.x went.
/// </summary>
public class HttpTests
{
    [Fact]
    public void The_content_policy_allows_only_the_app_itself()
    {
        var csp = Base.Service.SecurityHeaders.Csp;
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("http:", csp);
        Assert.DoesNotContain("https:", csp);
        Assert.DoesNotContain("*", csp);
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.Contains("style-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.Contains("base-uri 'none'", csp);
    }

    [Fact]
    public void Only_a_trusted_proxy_is_believed()
    {
        var trust = new ProxyTrust();
        Assert.True(trust.Unset);
        Assert.True(trust.IsTrusted(IPAddress.Loopback));                          // not set: this machine only
        Assert.True(trust.IsTrusted(IPAddress.IPv6Loopback));
        Assert.False(trust.IsTrusted(IPAddress.Parse("10.0.0.1")));                  // no private network by default
        Assert.False(trust.IsTrusted(IPAddress.Parse("203.0.113.9")));              // never the open internet
        Assert.False(trust.IsTrusted(null));

        trust.Apply("""["192.0.2.10", "2001:db8::/32"]""");
        Assert.False(trust.Unset);
        Assert.True(trust.IsTrusted(IPAddress.Parse("192.0.2.10")));
        Assert.True(trust.IsTrusted(IPAddress.Parse("::ffff:192.0.2.10")));
        Assert.True(trust.IsTrusted(IPAddress.Parse("2001:db8::1")));
        Assert.False(trust.IsTrusted(IPAddress.Parse("10.0.0.1")));
        Assert.False(trust.IsTrusted(IPAddress.Parse("192.0.2.11")));
        Assert.True(trust.IsTrusted(IPAddress.Loopback));                           // this machine is trusted with any list

        trust.Apply("[]");
        Assert.True(trust.Unset);
        Assert.False(trust.IsTrusted(IPAddress.Parse("192.0.2.10")));
    }
}
