using Base.Ui;

namespace Base.Tests;

/// <summary>WidgetGrid: the items of a start page in a grid; a span of 2 is a class, nothing else is checked here (the columns are CSS).</summary>
public class WidgetGridTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts());

    [Fact]
    public void Items_are_written_in_order_and_span_two_is_a_class()
    {
        var html = Render(new WidgetGrid((1, new Text("a")), (2, new Text("b"))));
        Assert.Equal("<div class=\"widget-grid\"><div class=\"widget-grid-item\">a</div><div class=\"widget-grid-item w2\">b</div></div>", html);
    }

    [Fact]
    public void An_item_that_writes_nothing_leaves_an_empty_item_the_css_hides()
    {
        var html = Render(new WidgetGrid((1, new El(Tag.Span).Class("x")), (1, new Text(""))));
        Assert.EndsWith("<div class=\"widget-grid-item\"></div></div>", html);
    }

    [Fact]
    public void A_span_outside_one_or_two_and_an_empty_grid_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(new WidgetGrid((3, new Text("a")))));
        Assert.Throws<ArgumentException>(() => Render(new WidgetGrid()));
    }
}
