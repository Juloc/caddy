using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>The variants of cards and lists (COLOR-01, decision 387): the default of the app on every page, a component's own variant as a class, and the rules of the Kit for each value, which hold no line.</summary>
public class VariantTests
{
    private static TextSet T() => HtmlWriterTests.Texts([("t.a", "Alpha"), ("t.b", "Beta"), ("t.g", "Group"), ("t.empty", "Nothing"), ("table.actions", "Actions")]);

    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), T());

    private static string Css() => Repo.KitCss();

    // the rules of this slice stand at the end of Styles/legacy.css, after the marker; the part files that follow it in kit.css (Components/<Name>/<Name>.css, each opens with a "---- part:" line) are not this slice
    private static string Rules()
    {
        var css = Css();
        var at = css.IndexOf("the variants of cards and lists (COLOR-01, decision 387)", StringComparison.Ordinal);
        Assert.True(at > 0, "the section of the variants is in kit.css");
        var end = css.IndexOf("/* ---- part: ", at, StringComparison.Ordinal);
        var from = css.LastIndexOf("/*", at, StringComparison.Ordinal);
        return Regex.Replace(end > 0 ? css[from..end] : css[from..], @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    [Fact]
    public void The_look_names_the_variants_and_the_default_is_what_was_before()
    {
        Assert.Equal(CardVariant.Soft, Look.Default.Cards);
        Assert.Equal(ListVariant.Rows, Look.Default.Lists);
        Assert.Equal("flat", Look.Word(CardVariant.Flat));
        Assert.Equal("tiles", Look.Word(ListVariant.Tiles));
        Assert.Equal(["v-soft", "v-flat", "v-open", "v-fill"], Look.CardClasses);
        Assert.Equal(["v-rows", "v-dense", "v-group", "v-table", "v-tiles"], Look.ListClasses);
    }

    [Fact]
    public void A_card_without_a_variant_is_as_it_was_and_one_with_a_variant_writes_its_class()
    {
        Assert.Equal("<section class=\"card pad stack\"><h2 class=\"ct\">Beta</h2></section>", Render(new Card("t.b")));
        foreach (var v in Enum.GetValues<CardVariant>())
            Assert.Equal($"<section class=\"card pad stack v-{Look.Word(v)}\"><h2 class=\"ct\">Beta</h2></section>", Render(new Card("t.b") { Variant = v }));
        Assert.Equal("<section class=\"card flush v-open\"></section>", Render(new Card(null) { Flush = true, Variant = CardVariant.Open }));
    }

    [Fact]
    public void A_list_and_a_table_write_the_class_of_their_own_variant_and_a_group_writes_its_title_and_rows()
    {
        Assert.Equal("<ul class=\"list\"></ul>", Render(new RowList()));
        foreach (var v in Enum.GetValues<ListVariant>())
            Assert.Equal($"<ul class=\"list v-{Look.Word(v)}\"></ul>", Render(new RowList { Variant = v }));
        var group = Render(new RowList(new RowGroup("t.g", new ListRow(null, new Text("one"), null))) { Variant = ListVariant.Group });
        Assert.Contains("<li class=\"grp\"><h3 class=\"grp-title\">Group</h3><ul class=\"grp-rows\"><li><div class=\"row wrap\">", group);
        Assert.StartsWith("<ul class=\"list v-group\">", group);
        Column<string>[] columns = [new("t.a", static (ref Html h, string s) => h.Text(s))];
        Assert.Contains("<div class=\"panel table-panel v-table\">", Render(new Table<string>(["x"], columns, "t.empty") { Variant = ListVariant.Table }));
        Assert.Contains("<div class=\"panel table-panel\">", Render(new Table<string>(["x"], columns, "t.empty")));
    }

    [Fact]
    public void Every_variant_has_its_rule_block_for_the_page_default_and_for_its_own_class()
    {
        var rules = Rules();
        foreach (var v in new[] { CardVariant.Flat, CardVariant.Open, CardVariant.Fill })
        {
            var w = Look.Word(v);
            Assert.Contains($".card.v-{w}", rules);                              // its own class
            Assert.Contains($":root[data-cards=\"{w}\"] .card:not(", rules);    // the app's default, leaving out a card that names its own
        }
        foreach (var v in new[] { ListVariant.Dense, ListVariant.Group, ListVariant.Table, ListVariant.Tiles })
        {
            var w = Look.Word(v);
            // the list of rows has dense, group and tiles, the table has table and dense; group has a block of its own, which no default selector is needed for (only a RowGroup writes it)
            if (v == ListVariant.Group) { Assert.Contains(".grp-rows", rules); continue; }
            Assert.Contains($":root[data-lists=\"{w}\"] .", rules);
            Assert.Contains($".v-{w}", rules);
        }
        // Soft and Rows are the look before: no rule of their own, so the default of an app that sets none cannot change
        Assert.DoesNotContain("data-cards=\"soft\"", rules);
        Assert.DoesNotContain("data-lists=\"rows\"", rules);
        // an open card has no padding at the sides, also against the heavier rules of the density
        Assert.Matches(@":root \.card\.v-open:is\(\.pad, \.flush, \.stack\)[^{]*\{[^}]*padding-inline: 0", rules);
    }

    [Fact]
    public void The_variants_hold_no_line_and_no_colour_value()
    {
        // the owner's law (decision 387): no border, no divider, no outline; rows are parted by a tint or by space; colours only through tokens
        var rules = Rules();
        Assert.DoesNotMatch(@"box-shadow\s*:(?>\s*)(?!none|var\(--sh\)\s*[;}])", rules);
        foreach (Match m in Regex.Matches(rules, @"(?<![-\w])border(?:-(?!radius)[a-z-]+)?\s*:\s*([^;}]*)"))
            Assert.Matches(@"^(0|none)\s*$", m.Groups[1].Value);
        Assert.DoesNotContain("outline", rules);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(|\boklch\(\s*[\d.]", rules);
    }
}
