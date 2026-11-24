using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The pure rules of the certificate list (TEST-01): what a served certificate covers, and its state from the expiry and the thresholds.</summary>
public class CertificateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static CertificateInfo Cert(double daysLeft, params string[] names) => new("CN=Test CA", Now.AddDays(-30), Now.AddDays(daysLeft), names, null);

    [Theory]
    [InlineData("*.example.com", "caddy-probe.example.com")]
    [InlineData("example.com", "example.com")]
    [InlineData("app.example.com", "app.example.com")]
    public void A_wildcard_is_asked_with_a_name_directly_below_it(string subject, string expected) => Assert.Equal(expected, CertificateRules.ProbeHost(subject));

    [Theory]
    [InlineData("*.example.com", "app.example.com", true)]
    [InlineData("*.example.com", "a.b.example.com", false)]     // one label only
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("example.com", "example.com", true)]
    [InlineData("EXAMPLE.com", "example.COM", true)]
    [InlineData("other.example.com", "app.example.com", false)]
    [InlineData("*.example.com", "app.example.org", false)]
    public void A_certificate_covers_a_name_by_its_names(string cert, string host, bool covers) => Assert.Equal(covers, CertificateRules.Covers([cert], host));

    [Fact]
    public void The_state_follows_the_days_left_and_the_thresholds()
    {
        string S(double days) => CertificateRules.State(Cert(days, "*.example.com"), "*.example.com", Now, 21, 7);
        Assert.Equal("ok", S(60));
        Assert.Equal("ok", S(21.5));
        Assert.Equal("warning", S(21));
        Assert.Equal("warning", S(8));
        Assert.Equal("critical", S(7));
        Assert.Equal("critical", S(0.5));
        Assert.Equal("expired", S(-1));
    }

    [Fact]
    public void A_missing_certificate_is_not_an_error_of_the_proxy_but_a_state()
    {
        Assert.Equal("missing", CertificateRules.State(null, "app.example.com", Now, 21, 7));
        Assert.Equal("missing", CertificateRules.State(new(null, null, null, [], "no certificate"), "app.example.com", Now, 21, 7));
        // the proxy answered with the certificate of another name (it has only that one): that is none for this name
        Assert.Equal("missing", CertificateRules.State(Cert(60, "other.example.com"), "app.example.com", Now, 21, 7));
    }

    [Fact]
    public void Days_left_is_rounded_down()
    {
        Assert.Equal(19, CertificateRules.DaysLeft(Now.AddDays(19.9), Now));
        Assert.Null(CertificateRules.DaysLeft(null, Now));
    }
}
