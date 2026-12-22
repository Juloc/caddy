using Base.Service;
using Microsoft.AspNetCore.Http;

namespace Base.Tests;

/// <summary>
/// What the browser's headers say about a request decides the silent sign-in (decision 758) and the framed cookie (decision 759). The script start of a page in a frame (decision 467, the marker <c>bd_auto</c> in the way back) is gone: the server sends a frame of the same
/// site silently, and a frame of another site shows the button of a window.
/// </summary>
public class FramedSignInTests
{
    private static HttpRequest Request(string method = "GET", params (string Name, string Value)[] headers)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        foreach (var (name, value) in headers) ctx.Request.Headers[name] = value;
        return ctx.Request;
    }

    [Theory]
    [InlineData("document", "none", true)]                // an address typed, a bookmark
    [InlineData("document", "cross-site", true)]          // a link from another site, at top level
    [InlineData("document", "same-origin", true)]
    [InlineData("iframe", "same-origin", true)]
    [InlineData("iframe", "same-site", true)]
    [InlineData("iframe", "cross-site", false)]           // a frame of another site cannot go to the hub: it shows the button of a window
    [InlineData("empty", "same-origin", false)]           // a fetch
    [InlineData("image", "same-origin", false)]
    [InlineData("iframe", "", false)]                     // a frame that does not say where it comes from
    public void A_silent_start_is_for_a_top_level_document_or_a_frame_of_the_same_site(string dest, string site, bool silent)
    {
        var headers = new List<(string, string)> { ("Sec-Fetch-Dest", dest), ("Sec-Fetch-Mode", "navigate") };
        if (site.Length > 0) headers.Add(("Sec-Fetch-Site", site));
        Assert.Equal(silent, RequestChecks.IsSilentCandidate(Request("GET", [.. headers])));
    }

    [Fact]
    public void A_post_a_prefetch_a_request_without_fetch_metadata_and_a_non_navigation_are_never_silent()
    {
        Assert.False(RequestChecks.IsSilentCandidate(Request("POST", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Site", "none"))));
        Assert.False(RequestChecks.IsSilentCandidate(Request("GET", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Site", "none"), ("Sec-Purpose", "prefetch;prerender"))));
        Assert.False(RequestChecks.IsSilentCandidate(Request("GET", ("Sec-Fetch-Dest", "document"), ("Purpose", "prefetch"))));
        Assert.False(RequestChecks.IsSilentCandidate(Request()));
        Assert.False(RequestChecks.IsSilentCandidate(Request("GET", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Mode", "cors"))));
        Assert.True(RequestChecks.IsSilentCandidate(Request("GET", ("Sec-Fetch-Dest", "document"))));
    }

    [Fact]
    public void A_frame_of_another_site_and_a_frame_navigation_are_what_the_browser_says_they_are()
    {
        Assert.True(RequestChecks.IsCrossSiteFrame(Request("GET", ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Site", "cross-site"))));
        Assert.False(RequestChecks.IsCrossSiteFrame(Request("GET", ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Site", "same-site"))));
        Assert.False(RequestChecks.IsCrossSiteFrame(Request("GET", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Site", "cross-site"))));
        Assert.False(RequestChecks.IsCrossSiteFrame(Request()));
        Assert.True(RequestChecks.IsFrameNavigation(Request("GET", ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Mode", "navigate"))));
        Assert.False(RequestChecks.IsFrameNavigation(Request("GET", ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Mode", "no-cors"))));
        Assert.False(RequestChecks.IsFrameNavigation(Request("GET", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Mode", "navigate"))));
        Assert.False(RequestChecks.IsFrameNavigation(Request()));
    }

    [Fact]
    public void The_framed_cookie_is_read_only_without_a_normal_one_and_only_for_the_own_origin_or_a_frame_navigation()
    {
        var app = new AppId("startapp");
        HttpRequest With(string? normal, string? framed, params (string, string)[] headers)
        {
            var r = Request("GET", headers);
            var cookies = new List<string>();
            if (normal is not null) cookies.Add("startapp_sid=" + normal);
            if (framed is not null) cookies.Add("startapp_fsid=" + framed);
            if (cookies.Count > 0) r.Headers.Cookie = string.Join("; ", cookies);
            return r;
        }
        Assert.Equal(new Cookies.SessionRead("n", false), Cookies.ReadSession(app, With("n", "f", ("Sec-Fetch-Site", "same-origin"))));       // the normal one first
        Assert.Equal(new Cookies.SessionRead("f", true), Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Site", "same-origin"))));
        Assert.Equal(new Cookies.SessionRead("f", true), Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Site", "none"))));
        Assert.Equal(new Cookies.SessionRead("f", true), Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Dest", "iframe"), ("Sec-Fetch-Site", "cross-site"))));
        Assert.Equal(default, Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Site", "cross-site"))));    // never on a cross-site request that is no frame
        Assert.Equal(default, Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Dest", "image"), ("Sec-Fetch-Site", "cross-site"))));
        Assert.Equal(default, Cookies.ReadSession(app, With(null, "f", ("Sec-Fetch-Site", "same-site"))));
        Assert.Equal(default, Cookies.ReadSession(app, With(null, "f")));                                                                      // a browser that says nothing
        Assert.Equal(default, Cookies.ReadSession(app, With(null, null, ("Sec-Fetch-Site", "same-origin"))));
    }
}
