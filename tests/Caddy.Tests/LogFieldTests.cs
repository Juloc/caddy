using Caddy.Protection;
using Caddy.Statistics;

namespace Caddy.Tests;

/// <summary>A line of the access log without headers: the values stand in fields of their own; a line written before the last apply is still read.</summary>
public class LogFieldTests
{
    private static string Line(string fields) =>
        "{\"level\":\"info\",\"ts\":1764072000.5,\"request\":{\"remote_ip\":\"198.51.100.9\",\"client_ip\":\"198.51.100.9\",\"method\":\"GET\",\"host\":\"app.example.com\",\"uri\":\"/x\"},\"duration\":0.5,\"size\":77,\"status\":200" + fields + "}";

    [Fact]
    public void The_values_of_a_line_without_headers_are_read()
    {
        var e = AccessLine.TryParse(Line(",\"user_agent\":\"Mozilla/5.0\",\"content_type\":\"text/html; charset=utf-8\",\"location\":\"https://example.com/next\",\"refused\":\"country\""))!;
        Assert.Equal(("Mozilla/5.0", "text/html; charset=utf-8", "https://example.com/next", "country"), (e.UserAgent, e.ContentType, e.Location, e.Refused));
        Assert.True(e.IsPageView);
    }

    [Fact]
    public void A_request_without_an_agent_is_still_judged_and_a_line_that_says_nothing_about_it_is_not()
    {
        Assert.True(ProtectionRules.IsBadAgent(AccessLine.TryParse(Line(",\"user_agent\":\"\""))!.UserAgent));
        // the proxy's own redirect from http to https: its line has neither the field nor headers
        var redirect = AccessLine.TryParse(Line(""))!;
        Assert.Equal(AccessLine.AgentNotLogged, redirect.UserAgent);
        Assert.False(ProtectionRules.IsBadAgent(redirect.UserAgent));
    }

    [Fact]
    public void The_marker_is_read_from_a_line_that_was_cut()
    {
        var line = "{\"ts\":1764072000.5,\"request\":{\"remote_ip\":\"198.51.100.9\",\"method\":\"GET\",\"host\":\"app.example.com\",\"uri\":\"/x\"}" + LogTail.TruncatedMarker
            + "aaaa\"},\"duration\":0.5,\"size\":77,\"status\":403,\"user_agent\":\"x\",\"refused\":\"list\"}";
        Assert.Equal("list", AccessLine.TryParse(line)!.Refused);
    }
}
