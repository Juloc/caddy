using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>The UI rules (docs/RULES.md, section UI) that the files can show. What a running page shows is the walkthrough's part (TEST-04).</summary>
public partial class UiRuleTests
{
    // UI-04 (the owner's rulebook A4): spacing comes from the steps 4, 8, 12, 16, 24, 32 px (or a token).
    // kit.css still has free values from before the rule; this is a ratchet: the count may only fall.
    // Lower the number when values are cleaned up, never raise it.
    private const int FreeSpacingCeiling = 375; // measured on kit.css of 8 Dec 2026 (base 51831de)

    private static readonly HashSet<double> Steps = [0, 4, 8, 12, 16, 24, 32];

    [GeneratedRegex(@"(?<![\w-])(?:padding|margin|gap|row-gap|column-gap)(?:-(?:top|right|bottom|left|inline|block)(?:-(?:start|end))?)?\s*:\s*([^;}]+)")]
    private static partial Regex SpacingDeclaration();

    [GeneratedRegex(@"(-?\d*\.?\d+)px")]
    private static partial Regex Pixels();

    internal static IReadOnlyList<string> FreeSpacing(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        var found = new List<string>();
        foreach (Match d in SpacingDeclaration().Matches(css))
            foreach (Match px in Pixels().Matches(d.Groups[1].Value))
                if (!Steps.Contains(Math.Abs(double.Parse(px.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))))
                    found.Add(d.Value.Trim());
        return found;
    }

    [Fact]
    public void Free_spacing_values_in_kit_css_do_not_grow()
    {
        var free = FreeSpacing(Repo.KitCss());
        Assert.True(free.Count <= FreeSpacingCeiling,
            $"kit.css has {free.Count} free spacing values, the ceiling is {FreeSpacingCeiling} (UI-04: use 4, 8, 12, 16, 24, 32 px or a token); the newest:\n" + string.Join("\n", free.TakeLast(10)));
    }

    [Fact]
    public void The_spacing_check_sees_a_free_value_and_lets_the_steps_pass()
    {
        Assert.Empty(FreeSpacing(".a { padding: 8px 16px; margin: -4px 0; gap: var(--x); --pad: 13px; }"));
        Assert.Equal(2, FreeSpacing(".a { padding: 14px 8px; margin-left: 10px; }").Count);
    }
}
