using System.Text;
using System.Text.RegularExpressions;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>
/// Two short generated files an AI chat reads instead of the whole catalogue and the whole stylesheet: <c>docs/PARTS-INDEX.md</c> (one line per catalogue entry) and <c>docs/TOKENS.md</c> (every
/// token of <c>Kit/tokens.css</c> by group, light and dark value). Each test compares the built text with the file; with <c>PARTS_INDEX_WRITE=1</c> it writes the file again instead.
/// </summary>
public partial class PartsIndexTests
{
    private const int NoteMax = 160;
    private const int ValueMax = 100;

    // ---- the parts index ----

    internal static string Name(Type t) => t.IsGenericTypeDefinition ? t.Name[..t.Name.IndexOf('`')] + "<>" : t.Name;

    /// <summary>The first sentence of a note (up to the first full stop followed by a space or the end), spaces collapsed, cut with … when it is longer than <paramref name="max"/>.</summary>
    internal static string FirstSentence(string note, int max = NoteMax)
    {
        var text = Spaces().Replace(note, " ").Trim();
        var end = FullStop().Match(text);
        if (end.Success) text = text[..(end.Index + 1)];
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }

    internal static string BuildPartsIndex(IEnumerable<Catalogue.Entry> entries, IEnumerable<string> groups)
    {
        var sb = new StringBuilder();
        sb.Append("# Parts index\n\n");
        sb.Append("Generated from the catalogue (`src/Base.Web/Catalogue`): do not edit. Write it again with `PARTS_INDEX_WRITE=1 dotnet test tests/Base.Tests --filter PartsIndex` (the test fails when this file is stale).\n");
        sb.Append("One line per part: `<id>` Title: the public types it covers — what it is. `/base/catalog?only=<id>` shows one part with its code. Tokens of the look are in [TOKENS.md](TOKENS.md).\n");
        var list = entries.ToList();
        foreach (var group in groups)
        {
            sb.Append("\n## ").Append(group).Append("\n\n");
            foreach (var e in list.Where(e => e.Group == group))
            {
                sb.Append("- `").Append(e.Id).Append("` ").Append(e.Title).Append(": ");
                sb.Append(string.Join(", ", e.Covers.Select(Catalogue.Open).Select(Name).Distinct()));
                sb.Append(" — ").Append(FirstSentence(e.Note)).Append('\n');
            }
        }
        return sb.ToString();
    }

    [Fact]
    public void Parts_index_is_what_the_catalogue_gives()
    {
        var built = BuildPartsIndex(Catalogue.Entries, Catalogue.Groups);
        Matches(Repo.Path_("docs", "PARTS-INDEX.md"), built, "docs/PARTS-INDEX.md differs from the catalogue");
    }

    [Fact]
    public void The_first_sentence_stops_at_the_full_stop_and_is_cut_when_long()
    {
        Assert.Equal("A card.", FirstSentence("A card. Not this."));
        Assert.Equal("Shows a thing (v1.2 only).", FirstSentence("Shows a thing\n  (v1.2 only). Second one."));
        Assert.Equal("No stop at all", FirstSentence("No stop at all"));
        var cut = FirstSentence(new string('a', 300), 20);
        Assert.Equal(20, cut.Length);
        Assert.EndsWith("…", cut);
    }

    // ---- the tokens ----

    /// <summary>
    /// A line-based reader of tokens.css, enough for this one file and no more. It walks the text once: comments are dropped except those that start with <c>----</c> (they name a group; its title is the text
    /// up to the first <c>: . ( ,</c>); blocks are followed by their braces, a declaration ends at <c>;</c> or <c>}</c>. A block is "dark" when its selector holds <c>[data-scheme="dark"]</c> or it lies inside
    /// <c>@media (prefers-color-scheme: dark)</c>; it is a "look step" when its selector holds another <c>[data-x="y"]</c> (read outside <c>:not(...)</c>) or it lies in any other <c>@media</c>. An <c>@supports</c> block
    /// replaces the light value. It does not understand: a <c>;</c> or brace inside a string or a url, nested selectors, <c>@import</c> or <c>@layer</c>, a token declared twice in one place (the last wins), and a
    /// custom property set outside <c>:root</c>.
    /// </summary>
    internal static string BuildTokens(string css)
    {
        var groups = new List<string>();
        var light = new Dictionary<(string Group, string Step, string Name), string>();
        var dark = new Dictionary<(string Group, string Step, string Name), string>();
        var order = new List<(string Group, string Step, string Name)>();
        var group = "Accent source";
        groups.Add(group);

        var text = Comment().Replace(css, m =>
        {
            var inner = m.Groups[1].Value.Trim();
            return inner.StartsWith("----", StringComparison.Ordinal) ? "\u0001" + inner[4..].Trim() + "\u0002" : " ";
        });

        var stack = new List<string>();
        var buf = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\u0001')
            {
                var end = text.IndexOf('\u0002', i);
                group = GroupTitle(text[(i + 1)..end]);
                if (!groups.Contains(group)) groups.Add(group);
                i = end;
            }
            else if (c == '{') { stack.Add(Spaces().Replace(buf.ToString(), " ").Trim()); buf.Clear(); }
            else if (c == '}' || c == ';')
            {
                Declare(buf.ToString());
                buf.Clear();
                if (c == '}' && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }
            else buf.Append(c);
        }

        void Declare(string decl)
        {
            decl = decl.Trim();
            var colon = decl.IndexOf(':');
            if (!decl.StartsWith("--", StringComparison.Ordinal) || colon < 0 || stack.Count == 0) return;
            var name = decl[..colon].Trim();
            var value = Value(decl[(colon + 1)..]);
            var selector = stack[^1];
            var outer = stack.Take(stack.Count - 1).ToList();
            var plain = NotPart().Replace(selector, "");
            var isDark = plain.Contains("[data-scheme=\"dark\"]") || outer.Contains("@media (prefers-color-scheme: dark)");
            var attrs = DataAttr().Matches(plain).Where(a => a.Groups[1].Value != "scheme").Select(a => $"[data-{a.Groups[1].Value}=\"{a.Groups[2].Value}\"]").ToList();
            var media = outer.Where(o => o.StartsWith("@media", StringComparison.Ordinal) && o != "@media (prefers-color-scheme: dark)").ToList();
            var step = string.Join(" ", attrs.Concat(media));
            var key = (step.Length == 0 ? group : "Look steps", step, name);
            if (!order.Contains(key) && !light.ContainsKey(key) && !dark.ContainsKey(key)) order.Add(key);
            (isDark ? dark : light)[key] = value;
        }

        var sb = new StringBuilder();
        sb.Append("# Tokens of the look\n\n");
        sb.Append("Generated from `src/Base.Ui/Kit/tokens.css`: do not edit. Write it again with `PARTS_INDEX_WRITE=1 dotnet test tests/Base.Tests --filter PartsIndex` (the test fails when this file is stale).\n");
        sb.Append("One line per custom property with its light value, and `dark:` when dark sets it differently; values are cut at 100 characters. Colours derive from `--accent-base`. The parts are in [PARTS-INDEX.md](PARTS-INDEX.md).\n");
        string Line((string Group, string Step, string Name) k)
        {
            var l = light.GetValueOrDefault(k, "(unset)");
            var d = dark.TryGetValue(k, out var dv) && dv != l ? " · dark: " + dv : "";
            return $"`{k.Name}`: {l}{d}";
        }
        foreach (var g in groups)
        {
            var own = order.Where(k => k.Group == g && k.Step.Length == 0).ToList();
            if (own.Count == 0) continue;
            sb.Append("\n## ").Append(g).Append("\n\n");
            foreach (var k in own) sb.Append("- ").Append(Line(k)).Append('\n');
        }
        var steps = order.Where(k => k.Step.Length > 0).ToList();
        if (steps.Count > 0)
        {
            sb.Append("\n## Look steps\n\nSet only when the page has the `data-*` attribute (or the media condition) named in front.\n\n");
            foreach (var k in steps) sb.Append("- `").Append(k.Step).Append("` ").Append(Line(k)).Append('\n');
        }
        return sb.ToString();
    }

    private static string GroupTitle(string comment)
    {
        var end = comment.IndexOfAny([':', '.', '(', ',']);
        var title = (end < 0 ? comment : comment[..end]).Replace("----", "").Trim();
        if (title.StartsWith("the ", StringComparison.Ordinal)) title = title[4..];
        return title.Length == 0 ? "Other" : char.ToUpperInvariant(title[0]) + title[1..];
    }

    private static string Value(string raw)
    {
        var v = Spaces().Replace(raw, " ").Trim();
        return v.Length <= ValueMax ? v : v[..(ValueMax - 1)].TrimEnd() + "…";
    }

    [Fact]
    public void Tokens_file_is_what_tokens_css_gives()
    {
        var built = BuildTokens(Repo.Read("src", "Base.Ui", "Kit", "tokens.css"));
        Matches(Repo.Path_("docs", "TOKENS.md"), built, "docs/TOKENS.md differs from Kit/tokens.css");
    }

    [Fact]
    public void A_dark_value_is_paired_with_the_light_one_and_only_when_it_differs()
    {
        const string css = """
            :root {
              /* ---- the colours: two of them ---- */
              --a: light-dark(red, blue);
              --b:   1px   2px;   /* note */
              --c: 3px;
            }
            @media (prefers-color-scheme: dark) { :root:not([data-scheme="light"]) { --b: 9px; --c: 3px; } }
            :root[data-scheme="dark"] { --b: 9px; --c: 3px; }
            :root[data-radius="soft"] { --r: 10px; }
            @media (min-width: 900px) { :root { --w: 36px; } }
            """;
        var built = BuildTokens(css);
        Assert.Contains("\n## Colours\n\n- `--a`: light-dark(red, blue)\n- `--b`: 1px 2px · dark: 9px\n- `--c`: 3px\n", built);
        Assert.Contains("- `[data-radius=\"soft\"]` `--r`: 10px\n", built);
        Assert.Contains("- `@media (min-width: 900px)` `--w`: 36px\n", built);
    }

    // ---- shared ----

    private static void Matches(string path, string built, string message)
    {
        if (Environment.GetEnvironmentVariable("PARTS_INDEX_WRITE") == "1") File.WriteAllText(path, built);
        Assert.True(File.ReadAllText(path) == built, message + ": run the test with PARTS_INDEX_WRITE=1 to write it again");
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\.(?=\s|$)")] private static partial Regex FullStop();
    [GeneratedRegex(@"/\*(.*?)\*/", RegexOptions.Singleline)] private static partial Regex Comment();
    [GeneratedRegex(@":not\([^)]*\)")] private static partial Regex NotPart();
    [GeneratedRegex(@"\[data-([a-z]+)=""([^""]*)""\]")] private static partial Regex DataAttr();
}
