using Base.Ui;

namespace Base.Tests;

/// <summary>
/// <c>kit.css</c> is not in the repository (decision 862): the server puts it together at its start from the files listed in <c>Styles/kit.parts</c> (<see cref="KitCss"/>), all of it in the layer <c>legacy</c>.
/// These tests guard the list: every css file of Styles/ is listed, a listed file exists, nothing is listed twice; a css file of a component may stay out of the list, it is a part of its own (c/&lt;name&gt;.css).
/// </summary>
public class KitCssTests
{
    private static string Ui(params string[] parts) => Repo.Path_(["src", "Base.Ui", .. parts]);

    private static List<string> Problems(List<string> parts, Func<string, bool> exists, IEnumerable<string> styles)
    {
        var problems = new List<string>();
        foreach (var dup in parts.GroupBy(p => p).Where(g => g.Count() > 1)) problems.Add("listed twice: " + dup.Key);
        foreach (var p in parts.Distinct().Where(p => !exists(p))) problems.Add("listed but missing: " + p);
        foreach (var f in styles.Where(f => !parts.Contains(f))) problems.Add("css file of Styles/ not listed in Styles/kit.parts: " + f);
        return problems;
    }

    private static IEnumerable<string> StyleFiles() =>
        Directory.EnumerateFiles(Ui("Styles"), "*.css").Select(f => "Styles/" + Path.GetFileName(f));

    [Fact]
    public void The_parts_list_names_every_style_file_once_and_every_file_it_names_exists()
    {
        var parts = KitCss.ReadParts(Repo.Read("src", "Base.Ui", "Styles", "kit.parts"));
        var problems = Problems(parts, p => File.Exists(Ui(p.Split('/'))), StyleFiles());
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.False(File.Exists(Ui("Kit", "kit.css")), "Kit/kit.css is made at the start of the server and is not kept in the repository");
    }

    [Fact]
    public void A_missing_file_a_double_entry_and_an_unlisted_style_file_are_found()
    {
        var parts = new List<string> { "Styles/a.css", "Styles/a.css", "Styles/gone.css" };
        var problems = Problems(parts, p => p != "Styles/gone.css", ["Styles/a.css", "Styles/x.css"]);
        Assert.Contains("listed twice: Styles/a.css", problems);
        Assert.Contains("listed but missing: Styles/gone.css", problems);
        Assert.Contains("css file of Styles/ not listed in Styles/kit.parts: Styles/x.css", problems);
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Each_part_follows_a_comment_line_that_names_it_and_the_whole_is_the_layer_legacy()
    {
        var built = KitCss.Build(["Styles/a.css", "Styles/b.css"], p => p == "Styles/a.css" ? "a{}" : "b{}\n");
        Assert.Equal(KitCss.Header + "@layer legacy {\n/* ---- part: Styles/a.css ---- */\na{}\n/* ---- part: Styles/b.css ---- */\nb{}\n}\n", built);
    }

    [Fact]
    public void The_server_serves_the_same_text_the_tests_read_and_the_layers_are_declared_first_in_tokens_css()
    {
        var assets = new Assets([typeof(Page).Assembly], new Dictionary<string, byte[]>());
        var files = KitCss.Files(KitCss.Sources([typeof(Page).Assembly]));
        Assert.Equal(Repo.KitCss(), System.Text.Encoding.UTF8.GetString(files["kit.css"]));
        Assert.True(assets.Has("kit.css"));
        var tokens = Repo.Read("src", "Base.Ui", "Kit", "tokens.css");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(tokens, @"@layer legacy, parts, app;"));
        Assert.DoesNotContain("@layer", System.Text.RegularExpressions.Regex.Replace(Repo.KitCss(), @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline).Replace("@layer legacy {", ""));       // a part is not layered by itself: the one wrapper is the layer
    }
}
