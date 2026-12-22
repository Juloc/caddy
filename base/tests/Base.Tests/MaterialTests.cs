using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// The look has materials (docs/DESIGN-LANGUAGE.md): a part names one in <c>box-shadow</c> and never writes edge or shadow values. What is no material (a focus ring, a hairline,
/// a glow, a seam) has a named token in <c>Kit/tokens.css</c>. And the materials that read the part's own colour (<c>--own</c>) are defined on every element, never on the root,
/// where <c>var(--own)</c> would be read once and give every part the root's edges.
/// </summary>
public partial class MaterialTests
{
    [GeneratedRegex(@"box-shadow\s*:\s*([^;}]*)")]
    private static partial Regex Shadow();

    private static string NoComments(string css) => Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static IEnumerable<string> TopLevel(string list)
    {
        var depth = 0; var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '(') depth++;
            else if (list[i] == ')') depth--;
            else if (list[i] == ',' && depth == 0) { yield return list[start..i].Trim(); start = i + 1; }
        }
        yield return list[start..].Trim();
    }

    /// <summary>Every box-shadow of the css whose value is not made only of var(--name), none or inherit.</summary>
    internal static List<string> WrittenByHand(string css)
    {
        var bad = new List<string>();
        foreach (Match m in Shadow().Matches(NoComments(css)))
        {
            var value = Regex.Replace(m.Groups[1].Value, @"\s*!important\s*$", "").Trim();
            if (!TopLevel(value).All(item => Regex.IsMatch(item, @"^(var\(--[a-z0-9-]+\)|none|inherit)$"))) bad.Add(value);
        }
        return bad;
    }

    [Fact]
    public void A_part_css_file_writes_box_shadow_only_with_a_token_none_or_inherit()
    {
        var parts = Repo.StyleSources();
        var found = new List<string>();
        foreach (var part in parts)
            foreach (var v in WrittenByHand(Repo.Read(["src", "Base.Ui", .. part.Split('/')])))
                found.Add($"{part}: box-shadow: {v}");
        Assert.True(found.Count == 0, "a part may name a material or a token in box-shadow, never values (add a token to Kit/tokens.css):\n" + string.Join("\n", found));
    }

    [Fact]
    public void The_guard_sees_a_hand_written_shadow_and_lets_tokens_pass()
    {
        Assert.Single(WrittenByHand(".a { box-shadow: 0 0 0 1px red; } .b { box-shadow: var(--raised); } .c { box-shadow: none !important; }"));
        Assert.Single(WrittenByHand(".a { box-shadow: var(--raised), 0 1px black; }"));
        Assert.Empty(WrittenByHand(".a { box-shadow: var(--raised), var(--ring-own); } /* box-shadow: 1px 1px red */"));
    }

    /// <summary>The block of tokens.css that is written for every element (<c>*, *::before, *::after</c>): its custom properties.</summary>
    private static (HashSet<string> Names, string Others) Split(string css)
    {
        css = NoComments(css);
        var start = css.IndexOf("*, *::before, *::after {", StringComparison.Ordinal);
        Assert.True(start >= 0, "tokens.css has no block for every element");
        var end = css.IndexOf("\n}", start, StringComparison.Ordinal);
        var block = css[start..end];
        var names = Regex.Matches(block, @"(--[a-z0-9-]+)\s*:").Select(m => m.Groups[1].Value).ToHashSet();
        return (names, css[..start] + css[(end + 2)..]);
    }

    [Fact]
    public void A_token_that_reads_the_own_colour_is_written_for_every_element_and_nothing_on_the_root_uses_it()
    {
        var (names, rest) = Split(Repo.Read("src", "Base.Ui", "Kit", "tokens.css"));
        Assert.Contains("--own", names);
        Assert.Contains("--raised", names);
        var used = new[] { "--own", "--raised", "--raised-small", "--raised-down", "--m-top", "--m-bot", "--m-drop", "--tag-fill", "--tag-ink", "--ring-tone" };
        var problems = new List<string>();
        foreach (Match decl in Regex.Matches(rest, @"(--[a-z0-9-]+)\s*:\s*([^;}]*)"))
        {
            // the step that turns the elevation off sets the per-element tokens on every element too, and the `.table.rich td` seams are written on the cells
            var name = decl.Groups[1].Value;
            var value = decl.Groups[2].Value;
            if (names.Contains(name)) continue;
            foreach (var u in used)
                if (Regex.IsMatch(value, @"var\(" + Regex.Escape(u) + @"[,)]")) problems.Add($"{name}: {value.Trim()}");
        }
        Assert.True(problems.Count == 0, "these tokens read a per-element token but are not written for every element (they would read the root's):\n" + string.Join("\n", problems));
    }
}
