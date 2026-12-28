using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Data;
using Caddy.Pages;
using Caddy.Protection;
using Caddy.Statistics;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>The arithmetic of the statistics page as pure code, at its edges: what the address says, the change against the period before, the cut of the chart.</summary>
public class StatsArithmeticTests
{
    [Theory]
    [InlineData(null, "24h")] [InlineData("", "24h")] [InlineData("7d", "7d")] [InlineData("all", "all")] [InlineData("1y", "365d")] [InlineData("365d", "24h")] [InlineData("2h", "24h")] [InlineData("7D", "24h")] [InlineData("7d;drop", "24h")]
    public void A_period_the_list_does_not_know_is_the_first_one(string? asked, string shown) => Assert.Equal(shown, StatsParams.From(asked, null, null).Period);

    [Theory]
    [InlineData("App.Example.com", "app.example.com")] [InlineData(" a.example.com ", "a.example.com")] [InlineData("a b", null)] [InlineData("a/b", null)] [InlineData("<script>", null)] [InlineData("", null)] [InlineData(null, null)] [InlineData("münchen.example", null)]
    public void A_host_is_a_name_or_none(string? asked, string? shown) => Assert.Equal(shown, StatsParams.CleanHost(asked));

    [Fact]
    public void A_host_of_253_characters_is_a_host_and_one_more_is_not()
    {
        Assert.NotNull(StatsParams.CleanHost(new string('a', 253)));
        Assert.Null(StatsParams.CleanHost(new string('a', 254)));
    }

    [Fact]
    public void Only_own_equal_one_counts_the_owners_requests_and_the_defaults_are_left_out_of_an_address()
    {
        Assert.True(StatsParams.From(null, null, "1").ShowOwn); Assert.False(StatsParams.From(null, null, "true").ShowOwn); Assert.False(StatsParams.From(null, null, "0").ShowOwn);
        var p = StatsParams.From("30d", "a.example.com", "1");
        Assert.Equal("/statistics?span=30d&host=a.example.com&own=1", p.Href());
        Assert.Equal("/statistics?host=a.example.com&own=1", p.Href(period: "24h"));
        Assert.Equal("/statistics?span=30d&own=1", p.Href(host: null));
        Assert.Equal("/statistics", StatsParams.From(null, null, null).Href());
        Assert.Equal("/statistics/view?span=7d", StatsParams.From("7d", null, null).Href("/statistics/view"));
    }

    [Fact]
    public void Only_hideblocked_equal_one_hides_the_blocked_requests_and_it_travels_with_the_other_choices()
    {
        Assert.True(StatsParams.From(null, null, null, "1").HideBlocked); Assert.False(StatsParams.From(null, null, null, "true").HideBlocked); Assert.False(StatsParams.From(null, null, null).HideBlocked);
        var p = StatsParams.From("30d", "a.example.com", "1", "1");
        Assert.Equal("/statistics?span=30d&host=a.example.com&own=1&hideblocked=1", p.Href());
        Assert.Equal("/statistics?span=30d&host=a.example.com&own=1", p.Href(hideBlocked: false));
        Assert.Equal("/statistics?hideblocked=1", StatsParams.From(null, null, null, "1").Href());
        Assert.Equal("/statistics?span=30d&host=a.example.com&own=1&hideblocked=1&list=slowest", p.Href(list: "slowest"));
        Assert.Equal("paths", StatsParams.From(null, null, null, null, "bogus").List);
    }

    [Fact]
    public void The_change_is_none_without_a_period_before_new_without_a_before_and_flat_under_half_a_percent()
    {
        Assert.Equal(StatChange.None, StatChange.Of(5, null).Kind);                                  // "all" has no period before it
        Assert.Equal(StatChange.None, StatChange.Of(0, 0).Kind);                                     // two zeros are no change
        Assert.Equal(StatChange.New, StatChange.Of(7, 0).Kind);                                      // something where there was nothing
        Assert.Equal(StatChange.Flat, StatChange.Of(1004, 1000).Kind);                               // 0.4 %
        Assert.Equal(StatChange.Percent, StatChange.Of(1005, 1000).Kind);                            // 0.5 % is a change
        var up = StatChange.Of(150, 100); Assert.True(up.Up); Assert.Equal(50, up.Amount, 6); Assert.Equal("", up.Tone);
        var down = StatChange.Of(50, 100); Assert.False(down.Up); Assert.Equal(50, down.Amount, 6);
        Assert.Equal(0, StatChange.Of(0, 100).Amount - 100, 6);                                      // everything gone: minus a hundred percent
    }

    [Fact]
    public void For_errors_a_rise_is_bad_and_a_fall_is_good_and_a_share_is_counted_in_points()
    {
        var worse = StatChange.OfShare(0.06, 0.02, badWhenUp: true);
        Assert.Equal((StatChange.Points, true, "bad"), (worse.Kind, worse.Up, worse.Tone)); Assert.Equal(4, worse.Amount, 6);
        var better = StatChange.OfShare(0.01, 0.02, badWhenUp: true);
        Assert.Equal((false, "good"), (better.Up, better.Tone));
        Assert.Equal(StatChange.None, StatChange.OfShare(0, 0).Kind);
        Assert.Equal(StatChange.Flat, StatChange.OfShare(0.0204, 0.02).Kind);                        // a fifth of a point
        Assert.Equal(1, StatChange.Decimals(9.99)); Assert.Equal(0, StatChange.Decimals(10));        // one decimal below ten, none from ten on
    }

    [Theory]
    [InlineData("24h", true)] [InlineData("7d", true)] [InlineData("30d", false)] [InlineData("90d", false)] [InlineData("365d", false)] [InlineData("all", false)]
    public void The_two_shortest_periods_are_cut_by_the_hour_and_the_others_by_the_day(string period, bool byHour) => Assert.Equal(byHour, StatsSpan.ByHour(period));

    [Fact]
    public void The_chart_of_a_period_has_as_many_places_as_its_span_cuts_and_the_cut_matches_the_query()
    {
        Assert.Equal(25, StatsSpan.MaxPoints("24h")); Assert.Equal(169, StatsSpan.MaxPoints("7d")); Assert.Equal(366, StatsSpan.MaxPoints("365d")); Assert.Null(StatsSpan.MaxPoints("all"));
        foreach (var period in StatsQuery.Periods) Assert.Equal(StatsSpan.ByHour(period), period is "24h" or "7d");   // the same cut as StatsQuery.View
    }
}

/// <summary>
/// The statistics on 1.0: the guard of the page, its part and the block page, the filters in the address without script, the chart's data against known rows, the lists (capped, with their host in front, a link to filter and a way to block), the part that carries what is
/// read from the file, and the live log's first rows and stream.
/// </summary>
public class StatisticsPageTests
{
    private static readonly TailCheckpoint Cp = new([1, 2, 3], 3, 100);

    private static AccessEvent Ev(string host, string path, int status, DateTimeOffset at, string client = "198.51.100.7", int ms = 12, long bytes = 1000) =>
        new(at, client, host, "GET", path, path, status, bytes, ms, "Mozilla/5.0", "text/html");

    /// <summary>One column of the lists, found by the tab it opens with: "Hosts", or "Pages" for the one with the tabs.</summary>
    private static string Column(string html, string first) =>
        html.Split("<section class=\"tab-panel").Skip(1).First(c => Regex.IsMatch(c[..c.IndexOf("</nav>", StringComparison.Ordinal)], "<span>" + first + "</span>"));

    private static async Task<AppKit> StartAsync() => (await ProxyKit.StartAsync()).Kit;

    private static Task WriteAsync(AppKit kit, params AccessEvent[] events) => kit.App.Services.GetRequiredService<StatsStore>().WriteAsync(events, Cp, level1: true, default);

    [Fact]
    public async Task Every_page_part_and_post_of_the_statistics_demands_the_permission_and_a_session()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var other = await kit.OtherAsync();
        string[] pages = ["/statistics", "/statistics/view", "/statistics/block?address=198.51.100.9"];
        foreach (var url in pages)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);
            var anon = (await kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
            Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync(url, admin)).Response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/statistics/block?address=198.51.100.9", other)).Response.StatusCode);
        var none = (await kit.PostAsync("/statistics/block?address=198.51.100.9", null)).Response.StatusCode;
        Assert.True(none is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther);
        Assert.Equal(0, await kit.CountAsync("blocks"));                                                       // nothing was blocked by the refused posts
    }

    [Fact]
    public async Task The_page_has_the_filters_in_the_address_the_hosts_the_box_for_the_view_and_the_live_log_without_script()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        await kit.DomainWithRoutesAsync("example.com");
        var now = DateTimeOffset.UtcNow;
        await WriteAsync(kit, Ev("a.example.com", "/x", 200, now.AddMinutes(-5)), Ev("b.example.com", "/y", 200, now.AddMinutes(-4)));
        var (_, html) = await kit.VisitAsync("/statistics", admin);
        PageKit.Dump("statistics", html);
        // the period is a row of tabs, links; the first is the one that is on
        Assert.Contains("href=\"/statistics?span=7d\"", html); Assert.Matches("aria-current=\"page\"[^>]*><span>24 h", Regex.Replace(html, @"\s+", " "));
        // the host is a form that only asks, with the hosts of the file; the period and the owner's choice travel with it
        Assert.Contains("<form class=\"fb-form\" method=\"get\" action=\"/statistics\"", html);
        Assert.Contains("<option value=\"a.example.com\">a.example.com</option>", html); Assert.Contains("<option value=\"b.example.com\">b.example.com</option>", html);
        // what is read from the file is a part in a box of its height, with the same state of the address; the live log follows the stream that hides the owner's own requests
        Assert.Contains("a.example.com", Column(html, "Hosts"));                                               // the view of the file is in the page
        Assert.DoesNotContain("data-stream=\"/api/live/log\"", html);                                            // the live requests are on "Protokoll" only (C6)
        Assert.Contains("href=\"/statistics/log?cat=requests\"", html);                                          // and the head leads there
    }

    [Fact]
    public async Task The_address_carries_the_period_the_host_and_the_owners_own_requests_into_the_view_and_the_switches()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        await kit.DomainWithRoutesAsync("example.com");
        var now = DateTimeOffset.UtcNow;
        await WriteAsync(kit, Ev("a.example.com", "/only-a", 200, now.AddMinutes(-5)), Ev("b.example.com", "/only-b", 200, now.AddMinutes(-4)));
        var (_, html) = await kit.VisitAsync("/statistics?span=7d&host=a.example.com&own=1", admin);
        Assert.Contains("/only-a", html); Assert.DoesNotContain("/only-b", html);                               // the view in the page is the one of the host
        Assert.Contains("href=\"/statistics?span=7d&amp;host=a.example.com\"", html);                          // the switch "hide my requests" leads back to hiding them
        Assert.Contains("href=\"/statistics?span=7d&amp;own=1\"", html);                                       // and the way out of the host (the chip behind the filter key)
        Assert.Contains("<option value=\"a.example.com\" selected>", html);                                      // a host without a row is the one that was asked for all the same
        // an address that is not valid is the default, never an error page
        var (response, bad) = await kit.VisitAsync("/statistics?span=bogus&host=%3Cscript%3E&own=yes", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/only-a", bad); Assert.Contains("/only-b", bad); Assert.DoesNotContain("<script>", bad.Replace("<script type=\"module\"", ""));
    }

    [Fact]
    public async Task The_switch_hide_blocked_requests_is_off_by_default_leads_to_the_address_that_hides_them_and_travels_with_the_other_choices()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (_, html) = await kit.VisitAsync("/statistics?span=7d&own=1", admin);
        Assert.Contains("Hide blocked", html);
        Assert.Contains("href=\"/statistics?span=7d&amp;own=1&amp;hideblocked=1\"", html);                       // the switch that switches it on
        Assert.DoesNotContain("name=\"hideblocked\"", html);
        var (_, hidden) = await kit.VisitAsync("/statistics?span=7d&own=1&hideblocked=1", admin);
        Assert.Contains("href=\"/statistics?span=7d&amp;own=1\"", hidden);                                          // the switch that switches it off again
        Assert.Contains("name=\"hideblocked\" value=\"1\"", hidden);                                               // the host form keeps it
        var (_, empty) = await kit.VisitAsync("/statistics?own=1&hideblocked=1", admin);
        Assert.Contains("Nothing has been counted without the blocked requests.", empty);                           // the view in the page was asked with it
    }

    [Fact]
    public async Task The_chart_of_the_part_holds_the_known_rows_per_hour_and_kind_and_the_numbers_add_up()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        await kit.DomainWithRoutesAsync("example.com");
        var hour = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.AddHours(-5).Date.AddHours(DateTimeOffset.UtcNow.UtcDateTime.AddHours(-5).Hour), TimeSpan.Zero);
        await WriteAsync(kit,
            Ev("a.example.com", "/ok", 200, hour.AddMinutes(10)), Ev("a.example.com", "/ok", 200, hour.AddMinutes(20)), Ev("a.example.com", "/moved", 301, hour.AddMinutes(30)),
            Ev("a.example.com", "/gone", 404, hour.AddMinutes(40)), Ev("b.example.com", "/boom", 500, hour.AddMinutes(50)), Ev("b.example.com", "/boom", 503, hour.AddHours(1).AddMinutes(5)));
        var (response, html) = await kit.PartAsync("/statistics/view", admin);
        PageKit.Dump("statistics-view", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // the table behind the chart (what a screen reader reads, and the script of the tip): one row per hour with a value per series (answered, redirects, client errors, server errors, blocked) and the total
        var label = hour.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        var next = hour.AddHours(1).UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Matches(Regex.Escape($"<th scope=\"row\" data-title=") + "[^>]*>" + label + "</th><td>2</td><td>1</td><td>1</td><td>1</td><td>0</td><td>5</td>", html);
        Assert.Matches("<th scope=\"row\"[^>]*>" + next + "</th><td>0</td><td>0</td><td>0</td><td>1</td><td>0</td><td>1</td>", html);
        var text = PageKit.Plain(html);
        Assert.Contains("6", text);                                                                                  // the requests
        Assert.Matches("33\\s?%", text);                                                                             // 500 and 503 are two of six; the 404 is no fault of an app
    }

    [Fact]
    public async Task The_lists_are_capped_ranked_by_their_count_and_every_host_and_client_has_its_link()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        await kit.DomainWithRoutesAsync("example.com");
        var now = DateTimeOffset.UtcNow.AddMinutes(-30);
        var events = new List<AccessEvent>();
        for (var h = 0; h < 20; h++)                                                                              // twenty hosts: host h has h + 1 requests
            for (var i = 0; i <= h; i++) events.Add(Ev($"h{h:00}.example.com", "/p/" + (i % 14), 200, now.AddSeconds(i), client: "198.51.100." + (h + 1), ms: 5 + h));
        await WriteAsync(kit, [.. events]);
        var (_, html) = await kit.PartAsync("/statistics/view", admin);
        PageKit.Dump("statistics-lists", html);
        var hostsList = Column(html, "Hosts");
        Assert.Equal(StatsViewBody.HostRows, Regex.Matches(hostsList, "<(?:a|div) class=\"row wrap").Count);                // capped
        Assert.True(hostsList.IndexOf("title=\"h19.example.com", StringComparison.Ordinal) < hostsList.IndexOf("title=\"h18.example.com", StringComparison.Ordinal));   // the busiest first
        Assert.DoesNotContain("h00.example.com", hostsList);                                                      // the quietest is not among the first ten
        Assert.Contains("href=\"/statistics?host=h19.example.com\"", hostsList);                                   // a press on a host chooses it
        Assert.Contains("More hosts: 10.", PageKit.Plain(hostsList));                                               // and the list says that there are more
        var pathsList = Column(html, "Pages");
        Assert.Equal(10, Regex.Matches(pathsList, "<(?:a|div) class=\"row wrap").Count);                                      // ten paths of the fourteen
        Assert.Matches("title=\"/p/\\d+ h\\d\\d\\.example\\.com\"", pathsList);                                        // the path first, its host behind it
        var (_, visitors) = await kit.PartAsync("/statistics/view?list=clients", admin);
        var clientsList = Column(visitors, "Pages");
        Assert.Equal(10, Regex.Matches(clientsList, "<(?:a|div) class=\"row wrap").Count);
        Assert.Contains("href=\"/statistics/block?address=198.51.100.20\"", clientsList);                           // the loudest client: h19 has twenty requests
        Assert.True(clientsList.IndexOf("198.51.100.20", StringComparison.Ordinal) < clientsList.IndexOf("198.51.100.19", StringComparison.Ordinal));
        // the host that is the filter is marked, and its row leads back out of the filter
        var (_, one) = await kit.PartAsync("/statistics/view?host=h19.example.com", admin);
        Assert.Contains("href=\"/statistics\"", Column(one, "Hosts"));
        Assert.Equal(20, long.Parse(Regex.Match(PageKit.Plain(one), @"([\d.,]+)\s+(?:[a-z]+\s+){0,2}Requests").Groups[1].Value.Replace(".", "").Replace(",", "")));   // the numbers are those of the one host
    }

    [Fact]
    public async Task Blocking_a_client_from_the_list_is_a_question_first_and_a_block_of_an_hour_then()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (question, html) = await kit.VisitAsync("/statistics/block?address=198.51.100.9", admin);
        Assert.Equal(HttpStatusCode.OK, question.StatusCode);
        Assert.Contains("198.51.100.9", html); Assert.Contains("action=\"/statistics/block?address=198.51.100.9\"", html);
        Assert.Equal(0, await kit.CountAsync("blocks"));                                                         // asking changes nothing
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/statistics/block?address=not-an-address", admin)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/statistics/block", admin)).Response.StatusCode);
        var (post, _) = await kit.PostAsync("/statistics/block?address=198.51.100.9", admin);
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode); Assert.Equal("/statistics", PageKit.Location(post));
        var minutes = (double)await kit.Data.ScalarAsync<decimal>("select extract(epoch from expires_at - created_at) / 60 from blocks where address = '198.51.100.9'", default);
        Assert.InRange(minutes, 59, 61);
        Assert.Equal("From the statistics", await kit.Data.ScalarAsync<string>("select reason from blocks where address = '198.51.100.9'", default));
        // the address this person is using right now (the test server's 192.0.2.7) is refused by the service, and nothing is blocked
        var (own, ownHtml) = await kit.PostAsync("/statistics/block?address=192.0.2.7", admin);
        Assert.NotEqual(HttpStatusCode.SeeOther, own.StatusCode);
        Assert.Contains("lock you out", ownHtml); Assert.Contains("192.0.2.7", ownHtml);   // the question is shown again, with the reason at its top
        Assert.Equal(1, await kit.CountAsync("blocks"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await kit.PostAsync("/statistics/block?address=198.51.100.9", admin)).Response.StatusCode);   // the same address again: blocked already, never a second block
        Assert.Equal(1, await kit.CountAsync("blocks"));
    }
}
