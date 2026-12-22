using Base.Service;
using Microsoft.AspNetCore.Http;

namespace Base.Tests;

/// <summary>The one place the Cross-Origin-Opener-Policy of an answer is decided (SEC-01, decision 759): same-origin unless server code names one of two other values, and the paths a hub names for its pages.</summary>
public class OpenerPolicyTests
{
    private static string Coop(Action<HttpContext>? before = null)
    {
        var ctx = new DefaultHttpContext();
        before?.Invoke(ctx);
        SecurityHeaders.Apply(ctx);
        return ctx.Response.Headers["Cross-Origin-Opener-Policy"].ToString();
    }

    [Fact]
    public void An_answer_sends_same_origin_unless_server_code_names_unsafe_none_or_same_origin_allow_popups()
    {
        Assert.Equal("same-origin", Coop());
        Assert.Equal("unsafe-none", Coop(c => c.Items[SecurityHeaders.OpenerKey] = "unsafe-none"));
        Assert.Equal("same-origin-allow-popups", Coop(c => c.Items[SecurityHeaders.OpenerKey] = "same-origin-allow-popups"));
        Assert.Equal("unsafe-none", Coop(SecurityHeaders.KeepOpener));
        // anything else is ignored: another value, a longer text, a header injection, a flag, nothing
        foreach (var bad in new object?[] { "same-origin", "unsafe-none; report-to=x", "same-origin-allow-popups, unsafe-none", "UNSAFE-NONE", "", " unsafe-none", "unsafe-none\r\nX: y", true, 1, null })
            Assert.Equal("same-origin", Coop(c => c.Items[SecurityHeaders.OpenerKey] = bad));
        Assert.Throws<ArgumentException>(() => SecurityHeaders.SetOpener(new DefaultHttpContext(), "same-origin"));
        Assert.Throws<ArgumentException>(() => SecurityHeaders.SetOpener(new DefaultHttpContext(), "unsafe-none; x"));
    }

    [Fact]
    public void A_hub_s_opener_paths_match_only_a_local_target_that_begins_with_one_of_them_at_a_boundary()
    {
        var paths = new OpenerPaths(["/oidc/authorize", "/popup"]);
        Assert.All(new[] { "/oidc/authorize", "/oidc/authorize?client_id=x", "/oidc/authorize/", "/oidc/authorize#f", "/popup", "/popup/x" }, t => Assert.True(paths.Matches(t), t));
        Assert.All(new[] { "/oidc/authorize-evil", "/oidc/authorized", "/oidc", "/", "", "/x/oidc/authorize", "//evil.example/oidc/authorize", "https://evil.example/oidc/authorize", "/\\evil/oidc/authorize" }, t => Assert.False(paths.Matches(t), t));
        Assert.False(paths.Matches(null));
        Assert.False(new OpenerPaths(null).Matches("/oidc/authorize"));
        Assert.False(new OpenerPaths([]).Any);
        // a wrong declaration stops the start
        foreach (var bad in new[] { "oidc", "//evil", "https://x.example/a", "/a?b=1", "/a#f", "/a b", "/a,b", "/a;b", "" })
            Assert.Throws<ArgumentException>(() => new OpenerPaths([bad]));
    }
}
