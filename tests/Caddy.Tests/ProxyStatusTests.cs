using Base.Core;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>A new Caddy without its saved state runs nothing while a revision is live: the overview must say so (it said "running" on the owner's server, 2026-11-28).</summary>
public class ProxyStatusTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("""{"admin":{"listen":"unix//run/caddy/admin/admin.sock|0660"}}""")]
    public void A_proxy_without_apps_is_empty_while_a_revision_is_live(string running)
    {
        Assert.True(ProxyStatusService.LiveEmpty(running, "digest"));
        Assert.Equal("empty", ProxyStatusService.Banner("applied", true));
    }

    [Fact]
    public void A_proxy_that_runs_something_is_not_empty()
    {
        Assert.False(ProxyStatusService.LiveEmpty("""{"admin":{},"apps":{"http":{}}}""", "digest"));
        Assert.Equal("none", ProxyStatusService.Banner("applied", false));
    }

    [Fact]
    public void Nothing_applied_yet_or_an_unreachable_proxy_is_not_empty()
    {
        Assert.False(ProxyStatusService.LiveEmpty("null", null));                                                   // a fresh installation: nothing to load again
        Assert.False(ProxyStatusService.LiveEmpty(new Error(ErrorKind.Failed, "proxy.unreachable", "down"), "digest"));   // that is the fault banner, not this one
    }

    [Fact]
    public void A_failed_or_unknown_apply_comes_before_an_empty_proxy()
    {
        Assert.Equal("failed", ProxyStatusService.Banner("failed", true));
        Assert.Equal("unknown", ProxyStatusService.Banner("unknown", true));
    }
}
