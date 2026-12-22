using Base.Ui;

namespace Base.Tests;

/// <summary>MonoText: fixed-width text in a line, the class of the base, the text encoded.</summary>
public class MonoTextTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts());

    [Fact]
    public void A_string_is_written_in_a_span_with_the_mono_class_and_encoded()
    {
        var html = Render(new MonoText("<b>a</b> & \"x\""));
        Assert.Contains("<span class=\"mono\">", html);
        Assert.Contains("&lt;b&gt;a&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Fact]
    public void A_component_is_wrapped_as_it_is()
    {
        var html = Render(new MonoText(new El(Tag.Strong, new Text("x"))));
        Assert.Contains("<span class=\"mono\"><strong>x</strong></span>", html);
    }
}
