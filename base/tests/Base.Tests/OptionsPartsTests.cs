using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The small options that apps built themselves first (decisions 590 to 596): what is written, what is escaped, what needs no script.</summary>
public class OptionsPartsTests
{
    private static readonly (string, string)[] Words =
    [
        ("t.title", "Title <&>"), ("t.a", "Alpha <&>"), ("t.b", "Beta"), ("t.name", "Name {name}"), ("common.cancel", "Cancel"), ("common.delete", "Delete"), ("common.close", "Close"), ("speak.label", "Speak"), ("toggle.on", "is on"), ("toggle.off", "is off"), ("speak.no_voice", "No voice"),
    ];

    private static string R(IComponent c, string? token = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), token);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_card_can_carry_an_id_for_a_link_inside_the_page_and_the_value_is_escaped()
    {
        var html = R(new Card("t.title", new T("t.b")) { Id = "new-link" });
        Assert.StartsWith("<section id=\"new-link\" class=\"card pad stack\">", html);
        Assert.DoesNotContain(" id=", R(new Card("t.title")));
        var bad = R(new Card("t.title") { Id = "a\"><script>x" });
        Assert.DoesNotContain("<script>", bad);
        Assert.Contains("id=\"a&quot;&gt;&lt;script&gt;x\"", bad);
    }

    [Fact]
    public void A_link_button_can_be_mini_like_a_post_button_and_is_full_size_otherwise()
    {
        Assert.Contains("<a class=\"btn ghost icon-only sm\" href=\"/x\"", R(new LinkButton("/x", "t.b", ButtonKind.Quiet) { IconOnly = true, Mini = true }));
        Assert.DoesNotContain(" sm", R(new LinkButton("/x", "t.b", ButtonKind.Quiet)));
        Assert.Contains("class=\"btn ghost sm\"", R(new PostButton("/x", "t.b"), "tok"));
    }

    [Fact]
    public void Toggle_chips_flip_only_their_own_name_and_keep_every_other_value_and_say_their_state_without_aria_pressed()
    {
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery("?q=a%26b&tag=x&tag=y&family=1");
        var family = ToggleChip.Flip("/day", q, "family");
        Assert.True(family.On);
        Assert.Equal("/day?q=a%26b&tag=x&tag=y", family.Href);                    // off again: its name goes, the search and both tags stay
        var done = ToggleChip.Flip("/day", q, "done");
        Assert.False(done.On);
        Assert.Equal("/day?q=a%26b&tag=x&tag=y&family=1&done=1", done.Href);      // on: its name is added, family stays
        Assert.Equal(("/day?done=1", false), ToggleChip.Flip("/day", Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(""), "done"));
        Assert.Equal(("/day", true), ToggleChip.Flip("/day", Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery("?done=1"), "done"));
        Assert.StartsWith("/evil.example", ToggleChip.Flip("//evil.example", q, "family").Href);
        Assert.DoesNotContain("//evil", ToggleChip.Flip("//evil.example", q, "family").Href);
        var on = R(new ToggleChip("/day?q=1", "t.b", on: true) { IconName = Ic.User });
        Assert.StartsWith("<a class=\"chip on\" href=\"/day?q=1\">", on);
        Assert.DoesNotContain("aria-pressed", on);
        Assert.Contains("<span class=\"sr-only\">is on</span>", on);
        Assert.Contains("<span class=\"sr-only\">is off</span>", R(new ToggleChip("/day", "t.b", on: false)));
        Assert.DoesNotMatch(@"\son[a-z]+=|\sstyle=|<script|<form", on);
    }

    [Fact]
    public void A_confirm_dialog_can_name_the_thing_in_its_title_and_the_name_is_escaped()
    {
        var html = R(new ConfirmDialog("t.name", [new Muted("t.b")], "t.b", "/stop", "/back") { TitleValues = [("name", "<b>x</b> & \"y\"")] });
        Assert.Contains("Name &lt;b&gt;x&lt;/b&gt; &amp; &quot;y&quot;</h1>", html);
        Assert.DoesNotContain("<b>x", html);
    }

    [Fact]
    public void A_speak_button_is_written_hidden_with_its_text_and_language_escaped_and_carries_no_script()
    {
        var html = R(new SpeakButton("sa\"ya <b>", "id-ID"));
        Assert.Contains("<b-speak>", html);
        Assert.Contains("<button class=\"btn ghost icon-only sm speak\" type=\"button\" hidden data-speak=", html);
        Assert.Contains("data-speak=\"sa&quot;ya &lt;b&gt;\"", html);
        Assert.Contains("data-lang=\"id-ID\"", html);
        Assert.Contains("data-rate=\"1\"", html);
        Assert.Contains("data-rate=\"0.9\"", R(new SpeakButton("x", "id") { Rate = 0.9 }));
        Assert.Contains("data-rate=\"1.5\"", R(new SpeakButton("x", "id") { Rate = 9 }));
        Assert.Contains("data-rate=\"0.5\"", R(new SpeakButton("x", "id") { Rate = -1 }));
        Assert.Contains("aria-label=\"Speak\"", html);
        // the hint is there but hidden until the script finds no voice
        Assert.Contains("<span class=\"speak-hint muted\" hidden role=\"status\">No voice</span>", html);
        Assert.DoesNotMatch(@"\son[a-z]+=|\sstyle=|<script", html);
        Assert.Throws<ArgumentException>(() => R(new SpeakButton("x", "id\" onclick=\"x")));
        Assert.Throws<ArgumentException>(() => R(new SpeakButton("x", "id\n")));         // \z, not $: a newline at the end is no language
        Assert.Throws<ArgumentException>(() => R(new SpeakButton("x", "i")));
        Assert.Contains("data-lang=\"en-u-ca-gregory\"", R(new SpeakButton("x", "en-u-ca-gregory")));
        Assert.Contains("data-lang=\"zh-Hant-TW\"", R(new SpeakButton("x", "zh-Hant-TW")));
    }
}
