using System.Buffers;
using System.Text;
using Base.Core;
using Base.Ui;

namespace Base.Tests;

/// <summary>The card of the door is public: an app's own public page writes the very same card (one card, no twin).</summary>
public class AuthCardTests
{
    [Fact]
    public void An_apps_own_page_writes_the_card_of_the_door()
    {
        var words = HtmlWriterTests.Texts(("t", "Signed in"), ("l", "Go on"), ("b", "Continue"), ("err.failed", "Something went wrong."));
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, words);
        new AuthCard(Glyph.Alert, "t", new T("l"), Error.Invalid("failed", "x"), 0, 0, new LinkButton("/next", "b", ButtonKind.Primary)).Write(ref h);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("class=\"auth-card\"", html);
        Assert.Contains("class=\"auth-title\">Signed in", html);
        Assert.Contains("class=\"auth-line\">Go on", html);
        Assert.Contains("class=\"auth-note\"", html);
        Assert.Contains("href=\"/next\"", html);
    }
}
