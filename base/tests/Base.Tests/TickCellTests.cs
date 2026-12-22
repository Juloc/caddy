using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The task cell of a row (<see cref="TickCell"/>) and the main and side layout (<see cref="MainSide"/>): their markup, and that kit.css holds their rules.</summary>
public class TickCellTests
{
    private static readonly (string, string)[] Words = [("t.tick", "Tick off {title}"), ("t.undo", "Take {title} back")];

    private static string R(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "tok", null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void An_open_cell_has_the_ring_with_its_tone_the_title_as_a_link_and_the_meta_parts()
    {
        var html = R(new TickCell("Pay <it>", "/items/1", "/items/1/done", "t.tick")
        {
            Tone = TickTone.Danger,
            AnchorId = "item-1",
            Fields = [("next", "/today")],
            Meta = [new("3 days late", null, TickPartKind.Late), new("18:30", Ic.Clock, TickPartKind.Accent), new("Home", null, TickPartKind.Label, 2), new("Odd", null, TickPartKind.Label, 77)],
        });
        Assert.StartsWith("<span class=\"tick-cell tone-danger\" id=\"item-1\">", html);
        Assert.Contains("action=\"/items/1/done\"", html);
        Assert.Contains("<input type=\"hidden\" name=\"done\" value=\"true\">", html);
        Assert.Contains("name=\"next\" value=\"/today\"", html);
        Assert.Contains("class=\"tick-button\"", html);
        Assert.Contains("aria-label=\"Tick off Pay &lt;it&gt;\"", html);
        Assert.Contains("<a class=\"tick-main\" href=\"/items/1\"><span class=\"tick-title\">Pay &lt;it&gt;</span>", html);
        Assert.Contains("<span class=\"tick-sub\">", html);
        Assert.Contains("<span class=\"late-text\">3 days late</span>", html);
        Assert.Contains("<span class=\"tm\">", html);
        Assert.Contains("<span class=\"badge cat-soft cat-2\">Home</span>", html);
        Assert.Contains("cat-0\">Odd", html);      // a colour out of 0 to 9 is 0
        Assert.DoesNotContain("is-done", html);
        Assert.DoesNotMatch(@"\sstyle=|\son[a-z]+=", html);
    }

    [Fact]
    public void A_done_cell_is_the_filled_ring_with_a_struck_title_and_posts_its_own_address()
    {
        var html = R(new TickCell("Water", "/items/2", "/items/2/done", "t.tick") { Done = true, DoneAction = "/completions/9/remove", DoneLabelKey = "t.undo", Tone = TickTone.Accent });
        Assert.StartsWith("<span class=\"tick-cell tone-accent is-done\">", html);
        Assert.Contains("class=\"tick-button done\"", html);
        Assert.Contains("action=\"/completions/9/remove\"", html);
        Assert.Contains("aria-label=\"Take Water back\"", html);
        Assert.Contains("<span class=\"tick-title done\">Water</span>", html);
        Assert.DoesNotContain("tick-sub", html);      // no parts: no line
    }

    [Fact]
    public void A_plain_compact_cell_has_no_tone_class_and_a_compact_one()
    {
        var html = R(new TickCell("A", "/a", "/a/done", "t.tick") { Compact = true });
        Assert.StartsWith("<span class=\"tick-cell compact\">", html);
    }

    [Fact]
    public void Main_and_side_write_two_columns_in_a_container_and_each_component_in_its_own()
    {
        var html = R(new MainSide([new Text("a"), new Text("b")], [new Text("c")]));
        Assert.Equal("<div class=\"main-side\"><div class=\"main-side-grid\"><div class=\"main-side-main\">ab</div><div class=\"main-side-side\">c</div></div></div>", html);
    }

    [Fact]
    public void Kit_css_holds_the_rules_of_both_parts()
    {
        var css = Repo.KitCss();
        foreach (var rule in new[] { ".tick-cell", ".tick-cell.tone-danger .tick-button", ".tick-cell.tone-accent .tick-button", ".tick-title.done", ".tick-sub", ".tick-cell.compact", ".main-side { container: main-side / inline-size; }", "@container main-side (min-width: 1000px)", "grid-template-columns: minmax(0, 1fr) 320px" })
            Assert.Contains(rule, css);
    }
}
