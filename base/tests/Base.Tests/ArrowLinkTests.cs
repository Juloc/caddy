using Base.Ui;

namespace Base.Tests;

/// <summary>ArrowLink: the words of the caller, then the arrow, inside one link.</summary>
public class ArrowLinkTests
{
    [Fact]
    public void The_words_come_first_then_the_arrow_in_one_link()
    {
        var html = HtmlWriterTests.Render((ref Html h) => new ArrowLink("/plan", new T("t.plan")).Write(ref h), HtmlWriterTests.Texts(("t.plan", "the plan")));
        Assert.StartsWith("<a class=\"arrow-link\" href=\"/plan\">the plan<svg", html);
        Assert.EndsWith("</svg></a>", html);
    }
}
