using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Base.Tests;

/// <summary>The round mark choice (decision 680): none first and shown, what was entered wins after a failed post, and the answer is read strictly.</summary>
public class MarkChoiceTests
{
    private static readonly string[] Symbols = ["bookmark", "key", "user"];

    private static string Render(MarkChoice c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h),
        HtmlWriterTests.Texts(("markchoice.color", "Colour"), ("markchoice.symbol", "Symbol"), ("markchoice.none", "None")));

    private static FormData Form(string color, string icon) => new(new FormCollection(new Dictionary<string, StringValues> { ["color"] = color, ["icon"] = icon }));

    [Fact]
    public void None_is_first_and_checked_when_empty()
    {
        var html = Render(new MarkChoice(FormState.Empty, Symbols));
        Assert.Contains("<input type=\"radio\" name=\"color\" value=\"\" aria-label=\"None\" checked><span class=\"swatch-dot none\">", html);
        Assert.Contains("<input type=\"radio\" name=\"icon\" value=\"\" aria-label=\"None\" checked>", html);
        Assert.True(html.IndexOf("name=\"color\" value=\"\"", StringComparison.Ordinal) < html.IndexOf("name=\"color\" value=\"0\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("name=\"icon\" value=\"\"", StringComparison.Ordinal) < html.IndexOf("name=\"icon\" value=\"bookmark\"", StringComparison.Ordinal));
        Assert.Equal(2, html.Split(" checked").Length - 1);
        Assert.Contains("<span class=\"swatch-dot cat-9 swatch-cat\">", html);
        Assert.Contains("name=\"color\" value=\"9\" aria-label=\"#10\"", html);

        var chosen = Render(new MarkChoice(FormState.Empty, Symbols, "3", "key"));
        Assert.Contains("name=\"color\" value=\"3\" aria-label=\"#4\" checked", chosen);
        Assert.Contains("name=\"icon\" value=\"key\" aria-label=\"key\" checked", chosen);
        Assert.Equal(2, chosen.Split(" checked").Length - 1);
    }

    [Fact]
    public void Entered_value_wins_after_a_failed_post()
    {
        var failed = FormState.Failed(new Dictionary<string, string> { ["color"] = "5", ["icon"] = "user" }, new Dictionary<string, string>());
        var html = Render(new MarkChoice(failed, Symbols, "3", "key"));
        Assert.Contains("name=\"color\" value=\"5\" aria-label=\"#6\" checked", html);
        Assert.Contains("name=\"icon\" value=\"user\" aria-label=\"user\" checked", html);
        Assert.DoesNotContain("value=\"3\" aria-label=\"#4\" checked", html);
        Assert.Equal(2, html.Split(" checked").Length - 1);
    }

    [Fact]
    public void Read_accepts_none_0_to_9_and_listed_symbols()
    {
        Assert.Equal(((int?)null, (string?)null, true), MarkChoice.Read(Form("", ""), Symbols));
        for (var i = 0; i <= 9; i++) Assert.Equal(((int?)i, (string?)"key", true), MarkChoice.Read(Form(i.ToString(), "key"), Symbols));
        Assert.Equal(((int?)null, (string?)"user", true), MarkChoice.Read(Form("", "user"), Symbols));
        Assert.Equal(((int?)null, (string?)null, true), MarkChoice.Read(FormData.Empty, Symbols));
    }

    [Fact]
    public void Read_refuses_10_minus_one_and_unknown_symbol()
    {
        foreach (var bad in new[] { "10", "-1", "a", " 1", "01" }) Assert.False(MarkChoice.Read(Form(bad, ""), Symbols).Valid, bad);
        Assert.False(MarkChoice.Read(Form("", "trash"), Symbols).Valid);
        Assert.False(MarkChoice.Read(Form("2", "KEY"), Symbols).Valid);
    }

    [Fact]
    public void Unknown_symbol_in_the_list_throws_at_write()
    {
        Assert.Throws<ArgumentException>(() => Render(new MarkChoice(FormState.Empty, ["bookmark", "no-such-icon"])));
    }

    [Fact]
    public void Symbols_only_writes_no_colour_row_and_posts_under_its_own_name_and_label()
    {
        var html = HtmlWriterTests.Render((ref Html h) => new MarkChoice(FormState.Empty, Symbols, icon: "key").SymbolsOnly("conn_icon", "own.label").Write(ref h),
            HtmlWriterTests.Texts(("own.label", "Own icon"), ("markchoice.none", "None")));
        Assert.DoesNotContain("name=\"color\"", html);
        Assert.DoesNotContain("swatch-cat", html);
        Assert.DoesNotContain("name=\"icon\"", html);
        Assert.Contains("aria-label=\"Own icon\"", html);
        Assert.Contains(">Own icon</span>", html);
        Assert.Contains("name=\"conn_icon\" value=\"key\" aria-label=\"key\" checked", html);
        Assert.Equal(1, html.Split(" checked").Length - 1);
        Assert.True(html.IndexOf("name=\"conn_icon\" value=\"\"", StringComparison.Ordinal) < html.IndexOf("value=\"bookmark\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Symbols_only_reads_the_posted_value_and_refuses_a_wrong_name()
    {
        FormData Of(string v) => new(new FormCollection(new Dictionary<string, StringValues> { ["conn_icon"] = v }));
        Assert.Equal(((string?)"user", true), MarkChoice.ReadSymbol(Of("user"), Symbols, "conn_icon"));
        Assert.Equal(((string?)null, true), MarkChoice.ReadSymbol(Of(""), Symbols, "conn_icon"));
        Assert.Equal(((string?)null, true), MarkChoice.ReadSymbol(FormData.Empty, Symbols, "conn_icon"));
        Assert.False(MarkChoice.ReadSymbol(Of("trash"), Symbols, "conn_icon").Valid);
        Assert.False(MarkChoice.ReadSymbol(Of("KEY"), Symbols, "conn_icon").Valid);
    }

    [Fact]
    public void None_shows_its_symbol_but_still_posts_empty()
    {
        var html = Render(new MarkChoice(FormState.Empty, Symbols).SymbolsOnly().NoneShows("bookmark"));
        var none = html[html.IndexOf("value=\"\"", StringComparison.Ordinal)..html.IndexOf("value=\"bookmark\"", StringComparison.Ordinal)];
        Assert.Contains("aria-label=\"None\" checked", none);
        Assert.Contains("<svg", none);
        Assert.Contains("bookmark", none);
        Assert.Contains("name=\"icon\"", html);
    }

    [Fact]
    public void Without_the_option_the_form_is_the_old_one()
    {
        var html = Render(new MarkChoice(FormState.Empty, Symbols, "3", "key"));
        Assert.Contains("name=\"color\"", html);
        Assert.Contains("name=\"icon\" value=\"\" aria-label=\"None\"><span class=\"swatch-dot swatch-symbol\"></span>", html);
        Assert.Contains(">Colour</span>", html);
    }
}
