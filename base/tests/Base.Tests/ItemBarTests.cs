using Base.Ui;

namespace Base.Tests;

/// <summary>The item bar (decision 652): empty parts are not written, a button has its label for a screen reader, a value of a fact is encoded.</summary>
public class ItemBarTests
{
    private static string Render(IComponent c) =>
        HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(("bar.live", "Live"), ("x.label", "Restart"), ("x.fact", "Kernel {kernel}"), ("x.n", "{n} things")));

    [Fact]
    public void An_empty_bar_writes_only_its_frame()
    {
        var html = Render(new ItemBar());
        Assert.StartsWith("<div class=\"item-bar\">", html);
        foreach (var part in new[] { "ib-name", "ib-facts", "ib-live", "ib-ic", "ib-i\"", "chips" }) Assert.DoesNotContain(part, html);
    }

    [Fact]
    public void A_button_has_its_label_for_a_screen_reader()
    {
        var html = Render(new ItemBar { Buttons = [new BarButton("/soon/restart", "refresh", "x.label")] });
        Assert.Contains("href=\"/soon/restart\"", html);
        Assert.Contains("aria-label=\"Restart\"", html);
        Assert.Contains("title=\"Restart\"", html);
        Assert.Contains("btn sm quiet icon-only", html);
    }

    [Fact]
    public void Fact_values_are_encoded()
    {
        var html = Render(new ItemBar { Name = new BarFact("x.n", ("n", "<script>alert(1)</script>")), Facts = [new BarFact("x.fact", ("kernel", "<b>6.1</b>"))], Live = true });
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("<span class=\"ib-live\"><i></i>Live</span>", html);
    }
}
