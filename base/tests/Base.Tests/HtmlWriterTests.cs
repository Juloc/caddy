using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The writer of the pages: what it encodes, and what it refuses to make (SEC-02, SEC-05).</summary>
public class HtmlWriterTests
{
    internal delegate void Write(ref Html h);

    internal static TextSet Texts(params (string Key, string Value)[] values) =>
        new("de", values.ToFrozenDictionary(v => v.Key, v => Html.EncodeToBytes(v.Value)));

    internal static string Render(Write write, TextSet? texts = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, texts ?? TextSet.Empty);
        write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void Text_and_attribute_values_are_encoded()
    {
        var html = Render((ref Html h) =>
        {
            h.Open(Tag.Div);
            h.Set(Attr.Title, "a\"b'c<d>&e");
            h.Text("<script>alert('x')</script> & \"q\" Grüße €");
            h.Close(Tag.Div);
        });
        Assert.Equal("<div title=\"a&quot;b&#39;c&lt;d&gt;&amp;e\">&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; &quot;q&quot; Grüße €</div>", html);
    }

    [Fact]
    public void A_text_of_the_page_is_encoded_once_and_a_missing_key_throws()
    {
        var texts = Texts(("a.b", "Tom & Jerry <3"));
        Assert.Equal("<p>Tom &amp; Jerry &lt;3</p>", Render((ref Html h) => { h.Open(Tag.P); h.T("a.b"); h.Close(Tag.P); }, texts));
        Assert.Throws<KeyNotFoundException>(() => Render((ref Html h) => h.T("no.such.key"), texts));
    }

    [Fact]
    public void Style_and_handler_attributes_cannot_be_made()
    {
        Assert.Throws<ArgumentException>(() => Attr.Of("style"));
        Assert.Throws<ArgumentException>(() => Attr.Of("onclick"));
        Assert.Throws<ArgumentException>(() => Attr.Of("onerror"));
        Assert.Throws<ArgumentException>(() => Attr.Of("data-X"));
        Assert.Throws<ArgumentException>(() => Attr.Of("a b"));
        Assert.Throws<ArgumentException>(() => Attr.Of("x\"y"));
        Assert.Throws<ArgumentException>(() => Attr.Of(""));
        Assert.Equal("data-hint", Attr.Data("hint").Name);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JaVaScRiPt:alert(1)")]
    [InlineData(" javascript:alert(1)")]
    [InlineData("data:text/html;base64,AAAA")]
    [InlineData("vbscript:x")]
    [InlineData("//example.com/x")]
    [InlineData("\\\\example.com")]
    [InlineData("java\tscript:alert(1)")]
    public void An_unsafe_address_is_refused(string url)
    {
        Assert.False(Html.IsSafeUrl(url));
        Assert.Throws<ArgumentException>(() => Render((ref Html h) => { h.Open(Tag.A); h.Set(Attr.Href, url); }));
    }

    [Theory]
    [InlineData("/items?after=abc")]
    [InlineData("?after=abc")]
    [InlineData("items/1:2")]
    [InlineData("https://example.com/a")]
    [InlineData("http://example.com")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("#top")]
    public void A_safe_address_is_written(string url) =>
        Assert.Equal($"<a href=\"{url}\"></a>", Render((ref Html h) => { h.Open(Tag.A); h.Set(Attr.Href, url); h.Close(Tag.A); }));

    [Fact]
    public void Class_adds_and_a_void_element_ends_by_itself()
    {
        var html = Render((ref Html h) =>
        {
            h.Open(Tag.Div);
            h.Class("a"u8);
            h.Class("b"u8);
            h.Class("c d");
            h.Set(Attr.Id, "x");
            h.Text("t");
            h.Close(Tag.Div);
            h.Open(Tag.Input);
            h.Flag(Attr.Disabled);
            h.Close(Tag.Input);
        });
        Assert.Equal("<div class=\"a b c d\" id=\"x\">t</div><input disabled>", html);
    }

    [Fact]
    public void Class_after_another_attribute_is_a_mistake()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Render((ref Html h) =>
        {
            h.Open(Tag.Div);
            h.Class("a"u8);
            h.Set(Attr.Id, "x");
            h.Class("b"u8);
        }));
        Assert.Contains("together", ex.Message);
    }

    [Fact]
    public void An_element_component_adds_its_classes_and_checks_its_address()
    {
        var link = new El(Tag.A, new Text("<go>")).Class("btn").Class("go").Set(Attr.Href, "/x");
        Assert.Equal("<a class=\"btn go\" href=\"/x\">&lt;go&gt;</a>", Render((ref Html h) => link.Write(ref h)));
        var bad = new El(Tag.A).Set(Attr.Href, "javascript:alert(1)");
        Assert.Throws<ArgumentException>(() => Render((ref Html h) => bad.Write(ref h)));
    }
}

public class CustomElementTests
{
    [Theory]
    [InlineData("app-tiles")]
    [InlineData("x-1")]
    [InlineData("my-long-name-2")]
    public void An_app_may_name_its_own_element(string name)
    {
        var tag = Base.Ui.Tag.Custom(name);
        Assert.Same(tag, Base.Ui.Tag.Custom(name));
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Base.Ui.Html(buffer, HtmlWriterTests.Texts(("x", "x")));
        h.Open(tag); h.Text("a<b"); h.Close(tag);
        Assert.Equal($"<{name}>a&lt;b</{name}>", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Theory]
    [InlineData("div")]
    [InlineData("b-feed")]
    [InlineData("b-mine")]
    [InlineData("font-face")]
    [InlineData("App-Tiles")]
    [InlineData("a-b>")]
    [InlineData("a-b onclick=x")]
    [InlineData("a--b")]
    [InlineData("a-")]
    [InlineData("-a")]
    [InlineData("1-a")]
    [InlineData("")]
    public void A_name_that_the_platform_or_the_base_does_not_allow_is_refused(string name) =>
        Assert.Throws<ArgumentException>(() => Base.Ui.Tag.Custom(name));
}
