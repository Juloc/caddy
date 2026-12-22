using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Base.Tests;

/// <summary>A person's own label as a chip (<see cref="Badge.OfCategory"/>) and labels as chips to tick (<see cref="CheckChips"/>): the markup, what is encoded, the colour fallback and what a failed post keeps.</summary>
public class CheckChipsTests
{
    private static string Render(IComponent c, params (string, string)[] texts) =>
        HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(texts));

    private static readonly (string, string)[] Words = [("t.labels", "Labels"), ("t.bad", "Choose one")];

    [Fact]
    public void A_label_badge_has_the_category_class_and_its_words_from_data_encoded()
    {
        var html = Render(Badge.OfCategory("Home <&>", 3));
        Assert.Contains("class=\"badge cat-3 cat-soft\"", html);
        Assert.Contains("Home &lt;&amp;&gt;", html);
        Assert.DoesNotContain("<&>", html);
        Assert.DoesNotContain("<svg", html);
    }

    [Theory]
    [InlineData(-1, 9)]
    [InlineData(10, 0)]
    [InlineData(99, 9)]
    public void A_label_colour_outside_0_to_9_wraps_like_the_cell_writer(int cat, int shown)
    {
        Assert.Contains($"class=\"badge cat-{shown} cat-soft\"", Render(Badge.OfCategory("x", cat)));
    }

    [Fact]
    public void Check_chips_write_one_box_per_item_under_one_name_with_the_ticked_ones_checked_and_the_dot()
    {
        var html = Render(new CheckChips("labels", "t.labels", [new("a1", "Home <&>", 3), new("b2", "Work"), new("c3", "Far", 42)], ["b2"]), Words);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "type=\"checkbox\" name=\"labels\"").Count);
        Assert.Contains("value=\"a1\"", html);
        Assert.Contains("value=\"b2\" checked", html);
        Assert.DoesNotContain("value=\"a1\" checked", html);
        Assert.Contains("Home &lt;&amp;&gt;", html);
        Assert.Contains("class=\"tint-dot cat-3\"", html);
        Assert.Contains("class=\"tint-dot cat-2\"", html);                      // 42 wraps like TintDot does
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "tint-dot").Count);   // "Work" has no colour, no dot
        Assert.Contains("role=\"group\" aria-label=\"Labels\"", html);
        Assert.Contains("chips wraps cchips", html);
        Assert.DoesNotMatch(@"\sstyle=|\son[a-z]+=", html);
    }

    [Fact]
    public void Check_chips_as_a_field_keep_what_was_entered_after_a_failed_post_and_show_the_error()
    {
        CheckChip[] items = [new("a", "A", 1), new("b", "B", 2)];
        var start = Render(new CheckChips("labels", "t.labels", items, ["a"]) { State = FormState.Empty }, Words);
        Assert.Contains("class=\"field-label\">Labels", start);
        Assert.Contains("value=\"a\" checked", start);

        var posted = new FormState(new FormData(new FormCollection(new Dictionary<string, StringValues> { ["labels"] = new[] { "b" } })), new Dictionary<string, string> { ["labels"] = "invalid" });
        var html = Render(new CheckChips("labels", "t.labels", items, ["a"]) { State = posted }, [("t.labels", "Labels"), ("form.error.invalid", "Choose one")]);
        Assert.Contains("Choose one", html);
        Assert.Contains("value=\"b\" checked", html);
        Assert.DoesNotContain("value=\"a\" checked", html);                      // the start is not shown again after a post

        var none = new FormState(new FormData(new FormCollection(new Dictionary<string, StringValues> { ["other"] = "1" })), null);
        Assert.DoesNotContain("checked", Render(new CheckChips("labels", "t.labels", items, ["a"]) { State = none }, Words));   // posted with nothing ticked: nothing is
    }

    [Fact]
    public void The_kit_css_holds_the_check_chips_and_they_share_the_weekday_chips_look_without_a_copy()
    {
        var css = Repo.KitCss();
        Assert.Contains(".chips.cchips:not(.start-chips) > .chip:has(input:checked)", css);
        Assert.Contains(".chips:is(.wdays, .cchips):not(.start-chips) > .chip:not(:has(input:checked))", css);
        Assert.Contains("min-height: var(--touch)", System.Text.RegularExpressions.Regex.Match(css, @"@media \(pointer: coarse\), \(max-width: 899px\) \{ \.chips\.cchips[^\n]*").Value);
    }
}
