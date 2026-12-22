using Base.Ui;
using System.Text;
using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// One part, one look: the look of a shared part (shadow, background, border, radius, colour, height, padding, font, custom properties) is written once, in the part's own folder.
/// A stylesheet outside that folder may only place the part (margin, flex or grid placement, order, width, display, position, z-index). The subject of a selector is its last compound;
/// the alternatives of <c>:is()</c>/<c>:where()</c> and the members of a selector list are each looked at, <c>:not()</c>/<c>:has()</c> are not the subject.
/// <c>part-looks.txt</c> holds, per part, how many rules outside its folder still set a look; the numbers may only fall (the button is done: it has no line and allows none).
/// Write lower numbers with <c>PART_LOOKS_WRITE=1</c>.
/// </summary>
public partial class OnePartOneLookTests
{
    internal sealed record Part(string Name, string Class, params string[] Homes)
    {
        /// <summary>A part that is done: no rule outside its folder sets a look, and no list of allowed ones exists for it (the button, since the one-button step).</summary>
        public bool Done { get; init; }
    }

    internal static readonly Part[] Parts =
    [
        new("button", @"\.(btn|go|dgo)(?![\w-])", "Components/Button/") { Done = true },
        new("switch", @"\.switch(?![\w-])", "Components/Switch/"),
        new("badge", @"\.(badge|tag)(?![\w-])", "Components/Badge/"),
        new("field", @"\.(select|input|field|dd|combo|combobox)(?![\w-])", "Components/Field/"),
        new("segmented", @"\.(mini|seg|tabbar|tabs)(?![\w-])", "Components/Tabs/"),
        new("pill", @"\.(pill|action-pill)(?![\w-])", "Components/Pill/", "Components/ActionPill/", "Components/Dock/"),
        new("chip", @"\.chip(?![\w-])", "Components/Chips/"),
    ];

    private static readonly Regex Forbidden = ForbiddenRx();

    [GeneratedRegex(@"^(box-shadow|background(-[a-z]+)*|border(-[a-z]+)*|color|height|min-height|padding(-[a-z]+)*|font(-[a-z]+)*|--[\w-]+)$")]
    private static partial Regex ForbiddenRx();

    /// <summary>One style rule: its selector list and the names of the properties it sets.</summary>
    internal sealed record Rule(string Selector, List<string> Properties);

    internal static List<Rule> Rules(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        var rules = new List<Rule>();
        var i = 0;
        Block(css, ref i, rules);
        return rules;
    }

    private static void Block(string css, ref int i, List<Rule> rules)
    {
        var prelude = new StringBuilder();
        while (i < css.Length)
        {
            var c = css[i++];
            if (c == '}') return;
            if (c == ';') { prelude.Clear(); continue; }
            if (c != '{') { prelude.Append(c); continue; }
            var head = prelude.ToString().Trim();
            prelude.Clear();
            if (head.StartsWith('@'))
            {
                if (Regex.IsMatch(head, @"^@(-\w+-)?(keyframes|font-face|property|page)\b")) Skip(css, ref i);
                else Block(css, ref i, rules);
            }
            else
            {
                var start = i; Skip(css, ref i);
                rules.Add(new Rule(head, Declared(css[start..(i - 1)])));
            }
        }
    }

    private static void Skip(string css, ref int i)
    {
        for (var depth = 1; i < css.Length && depth > 0; i++)
            if (css[i] == '{') depth++; else if (css[i] == '}') depth--;
    }

    private static List<string> Declared(string body)
    {
        var names = new List<string>(); var depth = 0; char quote = '\0'; var start = 0;
        for (var k = 0; k <= body.Length; k++)
        {
            var ch = k < body.Length ? body[k] : ';';
            if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
            if (ch is '"' or '\'') quote = ch;
            else if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (ch == ';' && depth == 0)
            {
                var d = body[start..k]; start = k + 1;
                var colon = d.IndexOf(':');
                if (colon > 0) names.Add(d[..colon].Trim().ToLowerInvariant());
            }
        }
        return names;
    }

    internal static List<string> TopLevelSplit(string list, char sep = ',')
    {
        var parts = new List<string>(); var depth = 0; var start = 0;
        for (var k = 0; k < list.Length; k++)
        {
            if (list[k] is '(' or '[') depth++;
            else if (list[k] is ')' or ']') depth--;
            else if (list[k] == sep && depth == 0) { parts.Add(list[start..k]); start = k + 1; }
        }
        parts.Add(list[start..]);
        return parts;
    }

    /// <summary>Index of the ")" that closes the "(" at <paramref name="open"/>.</summary>
    private static int Close(string s, int open)
    {
        for (int depth = 0, k = open; k < s.Length; k++)
        {
            if (s[k] == '(') depth++;
            else if (s[k] == ')' && --depth == 0) return k;
        }
        return s.Length - 1;
    }

    /// <summary>The selector with every <c>:is()</c>/<c>:where()</c> replaced by each of its alternatives, and <c>:not()</c>/<c>:has()</c> removed.</summary>
    internal static IEnumerable<string> Expand(string sel)
    {
        var m = Regex.Match(sel, @":(is|where|not|has|matches|-webkit-any|-moz-any)\(");
        if (!m.Success) { yield return sel; yield break; }
        var open = m.Index + m.Length - 1; var close = Close(sel, open);
        var before = sel[..m.Index]; var after = sel[(close + 1)..];
        if (m.Groups[1].Value is "not" or "has")
        {
            foreach (var e in Expand(before + after)) yield return e;
            yield break;
        }
        foreach (var alt in TopLevelSplit(sel[(open + 1)..close]))
            foreach (var e in Expand(before + alt.Trim() + after)) yield return e;
    }

    /// <summary>The last compound of every selector of the list (after expanding :is/:where).</summary>
    internal static IEnumerable<string> Subjects(string selectorList)
    {
        foreach (var one in TopLevelSplit(selectorList))
            foreach (var flat in Expand(one.Trim()))
            {
                var compound = Regex.Split(flat.Trim(), @"\s*[>+~]\s*|\s+").LastOrDefault(x => x.Length > 0);
                if (compound is not null) yield return compound;
            }
    }

    /// <summary>The forbidden properties a rule sets on a part whose class is <paramref name="classRx"/>, or an empty list.</summary>
    internal static List<string> Offences(Rule rule, string classRx)
    {
        var bad = rule.Properties.Where(p => Forbidden.IsMatch(p)).Distinct().ToList();
        if (bad.Count == 0) return [];
        return Subjects(rule.Selector).Any(s => Regex.IsMatch(s, classRx)) ? bad : [];
    }

    private static IEnumerable<string> PartFiles()
    {
        var listed = KitCss.ReadParts(Repo.Read("src", "Base.Ui", "Styles", "kit.parts"));
        foreach (var part in listed)
            yield return part;
        // the part files served on their own (Dock.css, TopBar.css, later Button.css and RowTick.css) are not in kit.parts: a rule in them that changes a button's look counts as well
        var ui = Repo.Path_("src", "Base.Ui");
        foreach (var f in Directory.EnumerateFiles(Path.Combine(ui, "Components"), "*.css", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(ui, f).Replace('\\', '/')).Order(StringComparer.Ordinal))
            if (!listed.Contains(f)) yield return f;
    }

    /// <summary>For each part: the rules outside its folder that set a look (file, selector, properties).</summary>
    internal static Dictionary<string, List<string>> Found()
    {
        var found = Parts.ToDictionary(p => p.Name, _ => new List<string>());
        foreach (var file in PartFiles())
        {
            var css = Repo.Read(["src", "Base.Ui", .. file.Split('/')]);
            foreach (var rule in Rules(css))
                foreach (var p in Parts)
                {
                    if (p.Homes.Any(h => file.StartsWith(h, StringComparison.Ordinal))) continue;
                    var bad = Offences(rule, p.Class);
                    if (bad.Count > 0) found[p.Name].Add($"{file} | {Regex.Replace(rule.Selector, @"\s+", " ")} | {string.Join(",", bad)}");
                }
        }
        return found;
    }

    private static string File_() => Repo.Path_("tests", "Base.Tests", "part-looks.txt");

    [Fact]
    public void Outside_its_folder_a_part_gains_no_look_rule_and_the_count_only_falls()
    {
        var found = Found();
        if (Environment.GetEnvironmentVariable("PART_LOOKS_WRITE") == "1")
        {
            var sb = new StringBuilder();
            sb.Append("# One part, one look (OnePartOneLookTests): rules outside a part's own folder that set a look (shadow, background, border, radius, colour, height, padding, font, custom properties) on the part.\n");
            sb.Append("#  After a cleanup write the lower numbers with PART_LOOKS_WRITE=1.\n");
            foreach (var p in Parts.Where(p => !p.Done)) sb.Append($"{p.Name}={found[p.Name].Count}\n");
            File.WriteAllText(File_(), sb.ToString());
            return;
        }
        var text = File.ReadAllText(File_());
        var problems = new List<string>();
        foreach (var p in Parts)
        {
            if (p.Done)
            {
                Assert.False(Regex.IsMatch(text, "^" + p.Name + "=", RegexOptions.Multiline), $"part-looks.txt must not hold a line for {p.Name}: it has no list of allowed rules any more.");
                if (found[p.Name].Count > 0) problems.Add($"{p.Name}: {found[p.Name].Count} rules outside {string.Join(" or ", p.Homes)} set a look, none allowed. Choose another kind or size in the markup, or change the one definition in the part's folder:\n    " + string.Join("\n    ", found[p.Name]));
                continue;
            }
            var m = Regex.Match(text, "^" + p.Name + @"=(\d+)\s*$", RegexOptions.Multiline);
            Assert.True(m.Success, $"part-looks.txt has no line {p.Name}=<number>");
            var allowed = int.Parse(m.Groups[1].Value); var now = found[p.Name].Count;
            if (now > allowed) problems.Add($"{p.Name}: {now} rules outside {string.Join(" or ", p.Homes)} set a look, {allowed} allowed. Choose another kind or size in the markup, or change the one definition in the part's folder. New:\n    " + string.Join("\n    ", found[p.Name].TakeLast(Math.Min(5, now - allowed))));
            else if (now < allowed) problems.Add($"{p.Name}: {now} now against {allowed} in part-looks.txt: write the lower number with PART_LOOKS_WRITE=1 so it only falls.");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// A kind or size of the button is a class beside <c>.btn</c>. An older rule on the bare class (a grey line called <c>.quiet</c>, a tile called <c>.dot</c>) matches the button too and moves or paints it unseen,
    /// so outside the button's folder such a rule says <c>:not(.btn)</c> or only places (it may not set a look or an outer margin).
    /// </summary>
    [Fact]
    public void No_bare_class_of_another_part_has_the_name_of_a_button_kind()
    {
        var ui = Repo.Path_("src", "Base.Ui");
        var names = BtnKindRx().Matches(File.ReadAllText(Path.Combine(ui, "Components", "Button", "Button.css"))).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Contains("quiet", names);
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(ui, "*.css", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(ui, file).Replace('\\', '/');
            if (path.StartsWith("bin/") || path.StartsWith("obj/") || path.StartsWith("Components/Button/")) continue;
            foreach (var rule in Rules(File.ReadAllText(file)))
            {
                if (!rule.Properties.Any(p => Forbidden.IsMatch(p) || p == "margin")) continue;
                foreach (var one in TopLevelSplit(rule.Selector))
                    if (!one.Contains(' ') && !one.Contains('>') && !one.Contains(":not(.btn)") && one.StartsWith('.') && names.Contains(BareClassRx().Match(one).Groups[1].Value)) bad.Add(path + ": " + one);
            }
        }
        Assert.True(bad.Count == 0, "These rules also match a button of that kind; write .name:where(:not(.btn)):\n" + string.Join('\n', bad));
    }

    [GeneratedRegex(@"\.btn(?:\.icon-only)?\.([a-z][\w-]*)")]
    private static partial Regex BtnKindRx();

    [GeneratedRegex(@"^\.([a-z][\w-]*)(?![\w.-])")]
    private static partial Regex BareClassRx();

    [Theory]
    [InlineData(".btn { box-shadow: none; }", 1)]
    [InlineData(".top-act.top-main.btn:hover { background: red; }", 1)]
    [InlineData(".bar :is(.btn, .chip) { border-radius: 4px; }", 1)]
    [InlineData(".bar :where(a, .btn:not(.go)) { color: red; }", 1)]
    [InlineData(".a .btn, .b .c { min-height: 3px; }", 1)]
    [InlineData(".btn.busy::after { border-color: red; }", 1)]
    [InlineData(".x .btn { --own: red; }", 1)]
    [InlineData(".x .btn { padding: 0 4px; font-weight: 700; }", 1)]
    [InlineData(".x { background: url(\"data:image/svg+xml;utf8,<svg/>\"); } .y > .btn { height: 4px }", 1)]
    [InlineData(".x .btn { margin: 0; order: 2; flex: 1; width: 3px; max-width: 5px; display: none; position: absolute; z-index: 2; }", 0)]
    [InlineData(".btn-row { background: red; }", 0)]
    [InlineData(".card:has(.btn) { background: red; }", 0)]
    [InlineData(".x:not(.btn) { background: red; }", 0)]
    [InlineData(".btn .ic { color: red; }", 0)]
    [InlineData("@media (max-width: 599px) { .t-acts .btn.sm { height: 30px; } }", 1)]
    public void The_check_sees_a_look_on_a_button_however_the_selector_is_written(string css, int expected)
    {
        var n = Rules(css).Count(r => Offences(r, Parts[0].Class).Count > 0);
        Assert.Equal(expected, n);
    }
}
