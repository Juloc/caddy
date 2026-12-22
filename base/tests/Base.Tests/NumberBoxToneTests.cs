using Base.Ui;

namespace Base.Tests;

/// <summary>The tone of a number tile: a class and a round icon badge, and a value that is not a tone throws. Pure markup, no database.</summary>
public class NumberBoxToneTests
{
    private static string Render(IComponent c)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("n.l", "Label")), "form-token");
        c.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("warn")]
    [InlineData("danger")]
    [InlineData("info")]
    [InlineData("accent")]
    public void A_tone_writes_its_class_and_the_icon_in_a_number_icon_badge(string tone)
    {
        var html = Render(new NumberBox(Ic.Check, 3, "n.l") { Tone = tone });
        Assert.Contains("class=\"tone " + tone + "\"", html);
        Assert.Contains("<span class=\"number-icon\">", html);
    }

    [Fact]
    public void No_tone_writes_the_plain_tile_and_an_unknown_tone_throws()
    {
        var html = Render(new NumberBox(Ic.Check, 3, "n.l"));
        Assert.DoesNotContain("tone", html);
        Assert.DoesNotContain("number-icon", html);
        Assert.Throws<ArgumentException>(() => Render(new NumberBox(Ic.Check, 3, "n.l") { Tone = "purple" }));
    }
}
