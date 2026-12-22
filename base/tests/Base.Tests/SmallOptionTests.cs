using Base.Ui;

namespace Base.Tests;

/// <summary>The small options apps wrote by hand before: a link button with words and an id, a check box outside its form, the number of a widget.</summary>
public class SmallOptionTests
{
    private static string R(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([("t.words", "To {n}"), ("t.next", "Next")]));

    [Fact]
    public void A_link_button_fills_the_places_of_its_text_escaped_and_carries_its_id()
    {
        var html = R(new LinkButton("/x", "t.words", ButtonKind.Primary) { Words = [("n", "<5>")], Id = "go" });
        Assert.Contains("id=\"go\"", html); Assert.Contains("&lt;5&gt;", html); Assert.DoesNotContain("<5>", html);
        Assert.DoesNotContain(" id=", R(new LinkButton("/x", "t.next", ButtonKind.Quiet)));
    }

    [Fact]
    public void A_check_box_outside_its_form_names_it()
    {
        Assert.Contains("form=\"apply-form\"", R(new FormCheck("drift", "t.next", FormState.Empty) { FormId = "apply-form" }));
        Assert.DoesNotContain("form=", R(new FormCheck("drift", "t.next", FormState.Empty)));
    }

    [Fact]
    public void The_number_of_a_widget_stands_over_its_words() =>
        Assert.Matches("<div class=\"d-big\"><b>1[,.]?234</b><span>[^<]+</span></div>", R(new WidgetNumber(1234, "t.next")));

    [Fact]
    public void Quiet_words_stay_in_the_line_and_are_encoded() =>
        Assert.Equal("<span class=\"muted\">&lt;b&gt;</span><p class=\"muted\">x</p>", R(new Muted(new Text("<b>")) { Inline = true }) + R(new Muted(new Text("x"))));

    [Fact]
    public void A_column_that_wraps_says_so_on_its_cell_and_the_title_keeps_its_own_mark()
    {
        static void Cell(ref Html h, string s) => h.Text(s);
        var html = R(new Table<string>(["a"], [new("t.next", Cell) { Wrap = true }, new("t.next", Cell) { Wrap = true }, new("t.next", Cell)], "t.next"));
        Assert.Equal(2, html.Split("c-wrap").Length); Assert.Contains("t-text wrap", html);
    }

    [Theory]
    [InlineData("a.example.com", "a.<wbr>example.<wbr>com")]
    [InlineData("https://example.com/in/", "https://<wbr>example.<wbr>com/<wbr>in/")]
    [InlineData("nas", "nas")]
    [InlineData("<x>.y", "&lt;x&gt;.<wbr>y")]
    [InlineData("", "")]
    [InlineData("..", "..")]
    public void An_address_breaks_after_its_dots_and_slashes(string address, string html) => Assert.Equal(html, R(new AddressText(address)));

    [Fact]
    public void A_badge_around_a_part_is_the_badge_of_its_kind() =>
        Assert.Equal(R(Badge.OfText("4 <routes>", BadgeKind.Ok)), R(Badge.Of(new Text("4 <routes>"), BadgeKind.Ok)));
}
