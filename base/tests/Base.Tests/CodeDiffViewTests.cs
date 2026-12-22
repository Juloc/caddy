using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>CodeView and DiffView (decision 839): encoding, numbers outside the copied text, the line difference with its caps, and the fold of unchanged runs.</summary>
public class CodeDiffViewTests
{
    private static readonly (string, string)[] Words =
    [
        ("code.label", "Text"), ("code.empty", "Empty"), ("code.more.one", "... {n} more line"), ("code.more.other", "... {n} more lines"),
        ("diff.label", "Changes"), ("diff.added", "Added line"), ("diff.removed", "Removed line"), ("diff.same", "The same."),
        ("diff.gap.one", "{n} unchanged line"), ("diff.gap.other", "{n} unchanged lines"), ("diff.toolarge", "Too large to compare: {old} against {new} lines."),
    ];

    private static string R(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words));
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string[] N(int count, string prefix = "line ") => Enumerable.Range(1, count).Select(i => prefix + i).ToArray();

    [Fact]
    public void CodeView_encodes_every_line_and_the_title()
    {
        var html = R(new CodeView("a < b && \"c\" 'd'\n<script>x</script>") { Title = "x<y&\"z\"", Language = "yaml" });
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("a &lt; b &amp;&amp; &quot;c&quot;", html);
        Assert.Contains("x&lt;y&amp;&quot;z&quot;", html);
        Assert.Contains("lang-yaml", html);
        Assert.Equal(2, Count(html, "<li>"));
    }

    [Fact]
    public void CodeView_language_is_only_a_safe_class()
    {
        var html = R(new CodeView("x") { Language = "a\"><script>" });
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("lang-", html);
    }

    [Fact]
    public void CodeView_numbers_are_not_in_the_markup_text()
    {
        var html = R(new CodeView("alpha\nbeta\ngamma"));
        Assert.DoesNotMatch(@">\s*[0-9]+\s*<", html);
        Assert.Contains("<li>alpha</li><li>beta</li><li>gamma</li>", html.Replace("\n", ""));
        var css = File.ReadAllText(Path.Combine(Repo(), "src/Base.Ui/Components/CodeView/CodeView.css"));
        Assert.Contains("counter(ln)", css);
        Assert.Contains("user-select: none", css);
    }

    [Fact]
    public void CodeView_empty_cap_and_crlf()
    {
        Assert.Contains("code-empty", R(new CodeView("")));
        Assert.Contains("code-empty", R(new CodeView(null)));
        var capped = R(new CodeView(string.Join("\n", N(10))) { MaxLines = 4 });
        Assert.Equal(4, Count(capped, "<li>"));
        Assert.Contains("... 6 more lines", capped);
        Assert.Contains("... 1 more line<", R(new CodeView("a\nb\nc") { MaxLines = 2 }));
        Assert.DoesNotContain("more line", R(new CodeView("a\r\nb\r\n")));
        Assert.Equal(2, Count(R(new CodeView("a\r\nb\r\n")), "<li>"));
    }

    [Fact]
    public void Diff_equal_texts_have_no_change()
    {
        var d = TextDiff.Compute("a\nb\nc\n", "a\r\nb\r\nc");
        Assert.True(d.Same);
        Assert.Equal(3, d.Rows.Count);
        Assert.All(d.Rows, r => Assert.Equal(DiffKind.Same, r.Kind));
        Assert.True(TextDiff.Compute("", "").Same);
    }

    [Fact]
    public void Diff_an_added_a_removed_and_a_changed_line()
    {
        var add = TextDiff.Compute("a\nc", "a\nb\nc");
        Assert.Equal((1, 0), (add.Added, add.Removed));
        Assert.Equal([DiffKind.Same, DiffKind.Added, DiffKind.Same], add.Rows.Select(r => r.Kind));
        Assert.Equal((0, 2), (add.Rows[1].OldNo, add.Rows[1].NewNo));
        var rem = TextDiff.Compute("a\nb\nc", "a\nc");
        Assert.Equal([DiffKind.Same, DiffKind.Removed, DiffKind.Same], rem.Rows.Select(r => r.Kind));
        Assert.Equal((2, 0), (rem.Rows[1].OldNo, rem.Rows[1].NewNo));
        Assert.Equal((3, 2), (rem.Rows[2].OldNo, rem.Rows[2].NewNo));
        var chg = TextDiff.Compute("a\nb\nc", "a\nB\nc");
        Assert.Equal((1, 1), (chg.Added, chg.Removed));
        Assert.Equal("b", chg.Rows.Single(r => r.Kind == DiffKind.Removed).Text);
        Assert.Equal("B", chg.Rows.Single(r => r.Kind == DiffKind.Added).Text);
    }

    [Fact]
    public void Diff_an_empty_side()
    {
        var all = TextDiff.Compute("", "x\ny");
        Assert.Equal((2, 0), (all.Added, all.Removed));
        var none = TextDiff.Compute("x\ny", "");
        Assert.Equal((0, 2), (none.Added, none.Removed));
    }

    [Fact]
    public void Diff_replays_to_both_texts_in_a_mixed_case()
    {
        var a = "1\n2\n3\n4\n5\n6\n7\n8".Split('\n');
        var b = "1\nx\n3\n5\n6\ny\nz\n8".Split('\n');
        var d = TextDiff.Compute(string.Join("\n", a), string.Join("\n", b));
        Assert.Equal(a, d.Rows.Where(r => r.Kind != DiffKind.Added).Select(r => r.Text));
        Assert.Equal(b, d.Rows.Where(r => r.Kind != DiffKind.Removed).Select(r => r.Text));
        Assert.Equal(a.Length - d.Removed, b.Length - d.Added);
    }

    [Fact]
    public void Diff_size_and_edit_caps_give_too_large_with_the_sizes()
    {
        var big = TextDiff.Compute(string.Join("\n", N(30)), "x", maxLines: 20);
        Assert.True(big.TooLarge);
        Assert.Equal((30, 1), (big.OldLines, big.NewLines));
        Assert.Empty(big.Rows);
        var apart = TextDiff.Compute(string.Join("\n", N(60, "a")), string.Join("\n", N(60, "b")), maxEdits: 50);
        Assert.True(apart.TooLarge);
        Assert.False(TextDiff.Compute(string.Join("\n", N(60, "a")), string.Join("\n", N(60, "b"))).TooLarge);
        var html = R(new DiffView(apart));
        Assert.Contains("Too large to compare: 60 against 60 lines.", html);
        Assert.DoesNotContain("diff-row", html);
    }

    [Fact]
    public void Diff_a_large_input_at_the_default_caps_returns_quickly()
    {
        var a = string.Join("\n", Enumerable.Range(0, TextDiff.MaxLines).Select(i => "a" + i));
        var b = string.Join("\n", Enumerable.Range(0, TextDiff.MaxLines).Select(i => "b" + i));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(TextDiff.Compute(a, b).TooLarge);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Fold_turns_a_long_unchanged_run_into_a_gap_row()
    {
        var a = string.Join("\n", N(20));
        var b = a.Replace("line 10", "LINE 10", StringComparison.Ordinal);
        var folded = TextDiff.Fold(TextDiff.Compute(a, b).Rows, 3);
        var gaps = folded.Where(r => r.Kind == DiffKind.Gap).ToList();
        Assert.Equal([6, 7], gaps.Select(g => g.Skipped));   // lines 1-6 before, 14-20 after; 7..9 and 11..13 stay as context
        Assert.Equal(DiffKind.Gap, folded[0].Kind);
        Assert.Equal(DiffKind.Gap, folded[^1].Kind);
        Assert.Equal(10, folded.Count);
    }

    [Fact]
    public void Fold_leaves_a_run_of_one_and_changes_at_the_edges()
    {
        // one same line between two changes is shown, never a gap of one
        var d = TextDiff.Compute("a\nb\nc\nd\ne\nf\ng\nh\ni", "A\nb\nc\nd\ne\nf\ng\nh\nI");
        var folded = TextDiff.Fold(d.Rows, 0);
        Assert.Single(folded, r => r.Kind == DiffKind.Gap);
        Assert.Equal(7, folded.Single(r => r.Kind == DiffKind.Gap).Skipped);
        var one = TextDiff.Fold(TextDiff.Compute("a\nb\nc", "A\nb\nC").Rows, 0);
        Assert.DoesNotContain(one, r => r.Kind == DiffKind.Gap);
    }

    [Fact]
    public void DiffView_renders_signs_labels_gap_and_encodes()
    {
        var a = string.Join("\n", N(30)) + "\n<b>&";
        var b = string.Join("\n", N(30)) + "\n\"q\" & <i>";
        var html = R(new DiffView(a, b) { Title = "t<1>" });
        Assert.Contains("27 unchanged lines", html);
        Assert.Contains("aria-label=\"Added line\"", html);
        Assert.Contains("aria-label=\"Removed line\"", html);
        Assert.Contains(">+</span>", html);
        Assert.Contains(">-</span>", html);
        Assert.Contains("&lt;b&gt;&amp;", html);
        Assert.Contains("&quot;q&quot; &amp; &lt;i&gt;", html);
        Assert.Contains("t&lt;1&gt;", html);
        Assert.DoesNotContain("<b>", html);
        Assert.DoesNotContain("<i>", html);
        Assert.Contains("aria-hidden=\"true\"", html);
        var css = File.ReadAllText(Path.Combine(Repo(), "src/Base.Ui/Components/CodeView/CodeView.css"));
        Assert.Contains(".diff-no { color: var(--text-3); text-align: right; user-select: none;", css);
    }

    [Fact]
    public void DiffView_same_texts_say_so()
    {
        var html = R(new DiffView("a\nb", "a\nb"));
        Assert.Contains("The same.", html);
        Assert.DoesNotContain("diff-row", html);
    }

    private static int Count(string s, string part) { var n = 0; for (var i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++; return n; }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "base.slnx"))) d = d.Parent;
        return d!.FullName;
    }
}
