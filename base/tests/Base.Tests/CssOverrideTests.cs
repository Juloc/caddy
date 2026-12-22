using System.Text;
using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// KIT-07: the kit gains no redefined selector. A selector defined in more than one rule of the same context (the same at-rule chain, such as
/// <c>@media (max-width: 599px)</c>, or the top level) is an override: the look of one thing is then spread over two places. The numbers in
/// <c>css-overrides.txt</c> are a ratchet that may only fall: a change goes into the one rule at its place, never into a new rule.
/// Write lower numbers with <c>CSS_COUNT_WRITE=1</c> after a cleanup.
/// </summary>
public partial class CssOverrideTests
{
    private const int Worst = 30;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Norm(string s) => Spaces().Replace(s.Trim(), " ");

    /// <summary>Every rule of the css keyed by its at-rule chain and each selector of its list; keyframes and font-face blocks are not rules of a selector.</summary>
    internal static Dictionary<string, int> Definitions(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var i = 0;
        Block(css, ref i, "", counts);
        return counts;
    }

    private static void Block(string css, ref int i, string context, Dictionary<string, int> counts)
    {
        var prelude = new StringBuilder();
        while (i < css.Length)
        {
            var c = css[i++];
            if (c == '}') return;
            if (c == ';') { prelude.Clear(); continue; }
            if (c != '{') { prelude.Append(c); continue; }
            var head = Norm(prelude.ToString());
            prelude.Clear();
            if (head.StartsWith('@'))
            {
                if (Regex.IsMatch(head, @"^@(-\w+-)?(keyframes|font-face|property|page)\b")) Skip(css, ref i);
                else Block(css, ref i, context + head + " { ", counts);
            }
            else
            {
                foreach (var sel in SplitSelectors(head).Select(Norm).Where(s => s.Length > 0))
                    counts[context + sel] = counts.GetValueOrDefault(context + sel) + 1;
                Skip(css, ref i);
            }
        }
    }

    private static void Skip(string css, ref int i)
    {
        for (var depth = 1; i < css.Length && depth > 0; i++)
            if (css[i] == '{') depth++; else if (css[i] == '}') depth--;
    }

    private static IEnumerable<string> SplitSelectors(string list)
    {
        var depth = 0; var start = 0;
        for (var k = 0; k < list.Length; k++)
        {
            if (list[k] is '(' or '[') depth++;
            else if (list[k] is ')' or ']') depth--;
            else if (list[k] == ',' && depth == 0) { yield return list[start..k]; start = k + 1; }
        }
        yield return list[start..];
    }

    internal static (int Selectors, int Extra) Totals(Dictionary<string, int> defs) =>
        (defs.Count(d => d.Value > 1), defs.Where(d => d.Value > 1).Sum(d => d.Value - 1));

    private static string File_() => Repo.Path_("tests", "Base.Tests", "css-overrides.txt");

    private static string KitSource()
    {
        var sb = new StringBuilder();
        // a part with a file of its own is the layer parts (Button.css, Dock.css ...), the rest the layer legacy: a selector that the part's file and the legacy text both write (the button's look in its file, its width and display in
        // Styles/legacy-button.css) is not an override of one by the other, the layers are the context
        var listed = Base.Ui.KitCss.ReadParts(Repo.Read("src", "Base.Ui", "Styles", "kit.parts"));
        foreach (var part in Repo.StyleSources())
        {
            var text = Repo.Read(["src", "Base.Ui", .. part.Split('/')]);
            sb.Append(listed.Contains(part) ? text : "@layer parts {\n" + text + "\n}").Append('\n');
        }
        return sb.ToString();
    }

    private static int Read(string text, string key)
    {
        var m = Regex.Match(text, "^" + key + @"=(\d+)\s*$", RegexOptions.Multiline);
        Assert.True(m.Success, $"css-overrides.txt has no line {key}=<number>");
        return int.Parse(m.Groups[1].Value);
    }

    [Fact]
    public void The_kit_gains_no_redefined_selector_and_the_count_only_falls()
    {
        var defs = Definitions(KitSource());
        var (a, b) = Totals(defs);
        if (Environment.GetEnvironmentVariable("CSS_COUNT_WRITE") == "1")
        {
            var sb = new StringBuilder();
            sb.Append("# KIT-07: selectors of the kit that more than one rule defines in the same context (an override). The numbers may only fall.\n");
            sb.Append("# Change the one rule at its place instead of adding a new one; after a cleanup write the lower numbers with CSS_COUNT_WRITE=1 (CssOverrideTests).\n");
            sb.Append($"selectors_defined_more_than_once={a}\nextra_definitions={b}\n");
            sb.Append($"# the {Worst} worst, as the reader's guide to where to merge first (not read by the test):\n");
            foreach (var d in defs.Where(d => d.Value > 1).OrderByDescending(d => d.Value).ThenBy(d => d.Key, StringComparer.Ordinal).Take(Worst))
                sb.Append($"# {d.Value}x {d.Key}\n");
            File.WriteAllText(File_(), sb.ToString());
            return;
        }
        var text = File.ReadAllText(File_());
        var (fa, fb) = (Read(text, "selectors_defined_more_than_once"), Read(text, "extra_definitions"));
        var worst = string.Join("\n", defs.Where(d => d.Value > 1).OrderByDescending(d => d.Value).ThenBy(d => d.Key, StringComparer.Ordinal).Take(5).Select(d => $"  {d.Value}x {d.Key}"));
        Assert.True(a <= fa && b <= fb,
            $"the kit redefines selectors: {a} selectors ({b} extra definitions), the file allows {fa} ({fb}). Change the one rule at its place instead of adding a new one (KIT-07). The most redefined:\n{worst}");
        Assert.True(a == fa && b == fb,
            $"the kit redefines fewer selectors now: {a} ({b} extra) against {fa} ({fb}) in css-overrides.txt. Write the lower numbers with CSS_COUNT_WRITE=1 so they only go down (KIT-07).");
    }

    [Fact]
    public void The_count_sees_a_selector_twice_in_one_context_and_keeps_contexts_apart()
    {
        // the same selector in two rules; in a media block and at the top level (separate); a selector list; keyframes and comments are no rules
        var css = """
            .a { color: red; }
            /* .a { color: blue; } */
            .b, .a { color: red; }
            @media (max-width: 599px) { .a { color: red; } .c:where(.x, .y) { top: 0; } }
            @keyframes k { from { top: 0; } to { top: 1px; } }
            @keyframes k2 { from { top: 0; } to { top: 1px; } }
            @media (max-width: 599px) { .c:where(.x, .y) { top: 1px; } }
            """;
        var defs = Definitions(css);
        Assert.Equal(2, defs[".a"]);
        Assert.Equal(1, defs[".b"]);
        Assert.Equal(1, defs["@media (max-width: 599px) { .a"]);
        Assert.Equal(2, defs["@media (max-width: 599px) { .c:where(.x, .y)"]);
        Assert.False(defs.ContainsKey("from"));
        Assert.Equal((2, 2), Totals(defs));
    }
}
