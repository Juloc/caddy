using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The three fixes of the Overview charts: one legend (the selector's chips when they pick series), headroom above the tallest value, evenly spaced axis labels.</summary>
public class ChartLookFixTests
{
    private static string Render(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "test-token", null, null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Base.Web.Catalogue.Catalogue).Assembly);

    private static ChartPoint[] Points(int n) => Enumerable.Range(0, n).Select(i => new ChartPoint("P" + i, [10 + i, 5])).ToArray();

    [Fact]
    public void The_key_row_is_not_written_when_the_selector_picks_series_and_stays_without_one()
    {
        var pick = new ChartSelect([new ChartChoice("7d", "/p?r=7d", true)], [new ChartChoice("A", "/p?s=01", true), new ChartChoice("B", "/p?s=10", true)]);
        Assert.DoesNotContain("ch-legend", Render(new Chart("a", [new("A"), new("B")], Points(4)) { Kind = ChartKind.BarsStacked, Select = pick }));
        var rangeOnly = new ChartSelect([new ChartChoice("7d", "/p?r=7d", true)]);
        Assert.Contains("ch-legend", Render(new Chart("b", [new("A"), new("B")], Points(4)) { Kind = ChartKind.BarsStacked, Select = rangeOnly }));
        Assert.Contains("ch-legend", Render(new Chart("c", [new("A"), new("B")], Points(4)) { Kind = ChartKind.Lines }));
    }

    [Theory]
    [InlineData(7900, true)]
    [InlineData(318, true)]
    [InlineData(100, true)]
    [InlineData(33.1, false)]
    public void The_scale_top_leaves_at_least_eight_percent_above_the_highest_value(double value, bool whole)
    {
        Assert.True(ChartMath.TopWithRoom(value, whole) >= value * 1.08, $"{value}");
        Assert.Equal(4, ChartMath.TopWithRoom(0, true));
    }

    [Fact]
    public void A_stacked_chart_writes_the_scale_with_room()
    {
        // two series of 3950 and 3950 stack to 7900: the top is above 8000 (the guide numbers say it)
        var html = Render(new Chart("d", [new("A"), new("B")], [new ChartPoint("x", [3950, 3950])]) { Kind = ChartKind.BarsStacked });
        Assert.DoesNotContain(">8,000<", html);
    }

    [Theory]
    [InlineData(12, new[] { 0, 3, 6, 9 })]
    [InlineData(7, new[] { 0, 2, 4, 6 })]
    [InlineData(30, new[] { 0, 8, 16, 24 })]
    [InlineData(5, new[] { 0, 1, 2, 3, 4 })]
    [InlineData(1, new[] { 0 })]
    public void Axis_labels_sit_at_an_even_step(int n, int[] expected)
    {
        var got = ChartMath.AxisIndices(n);
        Assert.Equal(expected, got);
        for (var k = 2; k < got.Length; k++) Assert.Equal(got[1] - got[0], got[k] - got[k - 1]);
    }

    [Fact]
    public void The_axis_of_a_line_chart_of_twelve_months_labels_every_third_point()
    {
        var html = Render(new Chart("e", [new("A"), new("B")], Points(12)) { Kind = ChartKind.Lines });
        foreach (var l in new[] { "P0", "P3", "P6", "P9" }) Assert.Contains(">" + l + "<", html.Substring(html.IndexOf("ch-axis", StringComparison.Ordinal)));
        Assert.DoesNotContain("<span class=\"ch-x-100 last\">P11", html);
    }
}
