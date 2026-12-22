using Base.Ui;

namespace Base.Tests;

/// <summary>Card.Action: a part beside the title in one card-head; no Action leaves the markup as it was.</summary>
public class CardActionTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(("t.title", "Title"), ("t.go", "Go")));

    private static readonly IComponent Body = new El(Tag.P, new Text("body"));

    [Fact]
    public void The_action_stands_in_the_head_right_after_the_title()
    {
        var html = Render(new Card("t.title", Body) { Action = new LinkButton("/x", "t.go", ButtonKind.Quiet) });
        Assert.Matches("<div class=\"card-head\"><h2 class=\"ct\">Title</h2>.*<a [^>]*href=\"/x\".*Go.*</a>.*</div>.*<p>body</p>", html);
        Assert.True(html.IndexOf("</div>") < html.IndexOf("<p>body</p>"));
    }

    [Fact]
    public void Without_an_action_the_markup_is_as_it_was()
    {
        var html = Render(new Card("t.title", Body));
        Assert.DoesNotContain("card-head", html);
        Assert.Contains("<h2 class=\"ct\">Title</h2>", html);
        Assert.Equal(Render(new Card("t.title", Body)), Render(new Card("t.title", Body) { Action = null }));
    }

    [Fact]
    public void An_action_without_a_title_writes_nothing_extra()
    {
        var html = Render(new Card(null, Body) { Action = new LinkButton("/x", "t.go", ButtonKind.Quiet) });
        Assert.DoesNotContain("card-head", html);
        Assert.DoesNotContain("href=\"/x\"", html);
    }
}
