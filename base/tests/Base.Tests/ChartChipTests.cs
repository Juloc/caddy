using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The chip of a series in the selector has the colour its bars have, not its index.</summary>
public class ChartChipTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Base.Web.Catalogue.Catalogue).Assembly);

    private static string Render(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "test-token", null, null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void The_chip_of_a_series_has_the_colour_the_series_is_drawn_in()
    {
        var pick = ChartPick.Read("k", _ => null, 2);
        var select = pick.Select("/p", null, ["Now", "Before"], colours: [0, 4]);
        var html = Render(select);
        Assert.Contains("ch-s0", html);
        Assert.Contains("ch-s4", html);
        Assert.DoesNotContain("ch-s1", html);
        Assert.Contains("ch-s1", Render(pick.Select("/p", null, ["Now", "Before"])));      // without colours the index is the colour, as before
    }

    [Fact]
    public void A_horizontal_chart_with_wide_numbers_writes_only_nought_the_middle_and_the_top_under_the_plot()
    {
        var html = Render(new Chart("h", [new("A")], [new ChartPoint("x", [30000]), new ChartPoint("y", [12000])]) { Kind = ChartKind.BarsHorizontal });
        var axis = html[html.IndexOf("ch-axis")..html.IndexOf("</div>", html.IndexOf("ch-axis"))];
        Assert.Equal(3, axis.Split("<span").Length - 1);
        Assert.DoesNotContain("ch-x-25", axis);
        var small = Render(new Chart("s", [new("A")], [new ChartPoint("x", [30]), new ChartPoint("y", [12])]) { Kind = ChartKind.BarsHorizontal });
        Assert.Contains("ch-x-25", small);
    }
}
