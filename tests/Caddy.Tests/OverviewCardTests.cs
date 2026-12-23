using System.Buffers;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base.Ui;
using Caddy.Pages;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>The small curves and the rows of the overview's cards: the hours in the person's time zone and the number with its word.</summary>
public class OverviewCardTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 20, 0, TimeSpan.Zero);

    private static string Write(string language, string zone, IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Sets[language], format: new FormatContext(TimeZoneInfo.FindSystemTimeZoneById(zone), Now));
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // every hour of the curve as "span: value", from the table the script and a screen reader read
    private static List<string> Hours(string html) => [.. Regex.Matches(html, "<th[^>]*>(.*?)</th><td>(.*?)</td>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value + ": " + m.Groups[2].Value))];
    private static List<string> Axis(string html) => [.. Regex.Matches(Regex.Match(html, "class=\"spark-x\".*?</span></span>").Value, "<span>(.*?)</span>").Select(m => m.Groups[1].Value)];

    [Fact]
    public void The_curve_names_its_hours_in_the_persons_time_zone_with_the_number_and_its_word()
    {
        long[] hours = [0, 1, 1363, 0, 5, 0, 0, 0, 156, 99, 0];                 // counted in UTC; it is 08:20 UTC, so the hours after 8 are not there yet
        var curve = HourCurve.Of(hours, Now, "ov.hour.requests")!;
        var berlin = Write("de", "Europe/Berlin", curve);
        Assert.Equal(9, Hours(berlin).Count);
        Assert.Equal("01:00 bis 02:00: 0 Anfragen", Hours(berlin)[0]); Assert.Equal("02:00 bis 03:00: 1 Anfrage", Hours(berlin)[1]); Assert.Equal("03:00 bis 04:00: 1.363 Anfragen", Hours(berlin)[2]);
        Assert.Equal("09:00 bis 10:00: 156 Anfragen", Hours(berlin)[^1]);
        Assert.Equal(["01:00", "05:00", "09:00"], Axis(berlin));
        var tokyo = Write("en", "Asia/Tokyo", curve);
        Assert.Equal(["09:00", "13:00", "17:00"], Axis(tokyo)); Assert.Equal("10:00 to 11:00: 1 request", Hours(tokyo)[1]);
        Assert.Equal("19:00 to 20:00: 0 requests", Hours(Write("en", "America/New_York", curve))[0]);      // the day before, there
        Assert.Equal("09:00 bis 10:00: 156 abgelehnt", Hours(Write("de", "Europe/Berlin", HourCurve.Of(hours, Now, "ov.hour.refused")!))[^1]);
    }

    [Fact]
    public void A_day_without_a_number_draws_no_curve()
    {
        Assert.Null(HourCurve.Of(new long[24], Now, "ov.hour.requests"));
        Assert.Null(HourCurve.Of([.. Enumerable.Range(0, 24).Select(i => i == 12 ? 7L : 0L)], Now, "ov.hour.requests"));     // an hour that has not come yet
    }

    [Fact]
    public void A_blocked_address_shows_the_flag_of_its_country_and_the_shield_when_that_is_not_known()
    {
        OverviewBlock Block(string address, string? country) => new(Guid.CreateVersion7(), address, "Scanning", Now.AddHours(5), Country: country);
        var data = new OverviewData([], 0, 0, 0, 0, [], [], 0, 0, 3, 0, 0, [], [Block("198.51.100.9", "NL"), Block("198.51.100.44", null), Block("203.0.113.77", "XX")]);
        var rows = Regex.Matches(Write("de", "Europe/Berlin", new DataCards(data)), "<li>(.*?)</li>", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Contains("flag-lead", rows[0]); Assert.Contains("flags/nl.svg", rows[0]);
        foreach (var plain in rows.Skip(1)) { Assert.DoesNotContain("flag-lead", plain); Assert.Contains("<svg", plain); }     // not loaded yet, or no country of the list
    }
}
