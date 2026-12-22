using Base.Ui;

namespace Base.Tests;

/// <summary>MoreLink: a quiet link with its text first and the icon after it.</summary>
public class MoreLinkTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(("t.all", "All bookings")));

    [Fact]
    public void The_text_comes_before_the_icon_and_the_link_is_a_real_link()
    {
        var html = Render(new MoreLink("/bookings", "t.all"));
        Assert.StartsWith("<p class=\"more-link\"><a href=\"/bookings\">All bookings<svg", html);
        Assert.EndsWith("</svg></a></p>", html);
    }

    [Fact]
    public void Another_icon_can_be_named()
    {
        Assert.NotEqual(Render(new MoreLink("/b", "t.all")), Render(new MoreLink("/b", "t.all", Ic.Plus)));
    }
}
