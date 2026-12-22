using Base.Ui;

namespace Base.Tests;

public partial class Parts7aTests
{
    [Fact]
    public void A_folding_card_takes_an_id_data_attributes_and_a_plural_sub_line()
    {
        var html = R(new FoldCard("t.a", new Text("x")) { Id = "f<1>", Data = [("data-kind", "a\"b"), ("data-n", "2")], SubPlural = ("t.cnt", 3) });
        Assert.StartsWith("<details id=\"f&lt;1&gt;\" class=\"panel fold-card\" data-kind=\"a&quot;b\" data-n=\"2\"><summary", html);
        Assert.Contains("<strong>Alpha &lt;&amp;&gt;</strong><span>3 changes</span></span>", html);
        Assert.Contains("<span>1 change</span>", R(new FoldCard("t.a") { SubPlural = ("t.cnt", 1) }));
        Assert.Contains("<span>Own</span>", R(new FoldCard("t.a") { SubText = "Own", SubPlural = ("t.cnt", 1) }));   // the text wins
        Assert.Throws<ArgumentException>(() => R(new FoldCard("t.a") { Data = [("class", "x")] }));
        Assert.Throws<ArgumentException>(() => R(new FoldCard("t.a") { Data = [("onclick", "x")] }));
    }

    [Fact]
    public void A_link_button_takes_data_attributes_and_a_rel()
    {
        var html = R(new LinkButton("/more", "t.b", ButtonKind.Quiet) { Rel = "next", Data = [("data-part", "/rows")] });
        Assert.Contains("href=\"/more\" rel=\"next\" data-part=\"/rows\"", html);
        Assert.DoesNotContain("rel=", R(new LinkButton("/x", "t.b", ButtonKind.Quiet)));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(R(new LinkButton("/x", "t.b", ButtonKind.Quiet) { NewTab = true, Rel = "next" }), "rel="));
    }

    [Fact]
    public void A_card_takes_data_attributes()
    {
        var html = R(new Card("t.a", new Text("x")) { Id = "c", Data = [("data-marker", "m&1")] });
        Assert.StartsWith("<section id=\"c\" class=\"card pad stack\" data-marker=\"m&amp;1\">", html);
        Assert.StartsWith("<section class=\"card pad stack\">", R(new Card("t.a", new Text("x"))));
    }
}
