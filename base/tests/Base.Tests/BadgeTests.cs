// the old string calls are the reference here on purpose (UI layer step 5)
using Base.Ui;

namespace Base.Tests;

/// <summary>The badge (KIT-05, decision 422): a state kind has the icon of its kind by itself, a neutral badge has none, the caller may name or remove the icon, and Fixed gives a column one width.</summary>
public class BadgeTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([("t.a", "Active")]));

    private static string Icon(string name) => "<svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#" + name + "\"></use></svg>";

    [Theory]
    [InlineData("ok", "ok", "check-circle")]
    [InlineData("warn", "gone", "alert")]
    [InlineData("danger", "danger", "x-circle")]
    [InlineData("fail", "fail", "x-circle")]
    [InlineData("accent", "wait", "clock")]
    [InlineData("no", "no", "pause")]
    public void A_state_kind_has_the_icon_of_its_kind(string kind, string css, string icon) =>
        Assert.Equal(" <span class=\"badge " + css + "\">" + Icon(icon) + "Active</span> ", Render(new Badge("t.a", kind)));

    [Fact]
    public void A_neutral_badge_is_a_label_and_has_no_icon_unless_the_caller_names_one()
    {
        Assert.Equal(" <span class=\"badge no\">Active</span> ", Render(Badge.Neutral("t.a")));
        Assert.Equal(" <span class=\"badge no\">Active</span> ", Render(Badge.Neutral("t.a")));
        Assert.Equal(" <span class=\"badge no\">" + Icon("key") + "Active</span> ", Render(new Badge("t.a", BadgeKind.Neutral) { IconName = Ic.Key }));
        Assert.Equal(" <span class=\"badge ok\">Active</span> ", Render(new Badge("t.a", BadgeKind.Ok) { IconName = "" }));      // the empty name takes the icon away
    }

    [Fact]
    public void Fixed_adds_one_class_so_the_badges_of_a_column_are_even() =>
        Assert.Equal(" <span class=\"badge ok fixed\">" + Icon("check-circle") + "Active</span> ", Render(new Badge("t.a", BadgeKind.Ok) { Fixed = true }));

    [Fact]
    public void Every_icon_a_badge_uses_is_in_the_sprite() =>
        Assert.All(new[] { "ok", "warn", "danger", "fail", "accent", "no", "info" }, k => Assert.True(IconSprite.Has(Badge.IconOf(k)!), k));

    private static string Written(RefWriter w) => HtmlWriterTests.Render((ref Html h) => w(ref h), HtmlWriterTests.Texts());

    private delegate void RefWriter(ref Html h);

    [Fact]
    public void A_badge_with_a_text_encodes_it_and_keeps_the_tone_and_icon_of_its_kind() =>
        Assert.Equal(" <span class=\"badge ok\">" + Icon("check-circle") + "VPN &lt; NL</span> ", Written((ref Html h) => Badge.Text(ref h, "VPN < NL", "ok")));

    [Fact]
    public void A_category_badge_with_a_text_is_soft_and_a_guess_is_marked()
    {
        Assert.Equal(" <span class=\"badge cat-3 cat-soft\">Food</span> ", Written((ref Html h) => Badge.CategoryText(ref h, "Food", 3)));
        Assert.Equal(" <span class=\"badge cat-2 cat-soft guess\">Food</span> ", Written((ref Html h) => Badge.CategoryText(ref h, "Food", 12, guess: true)));
    }

    [Fact]
    public void A_quiet_mark_is_a_plain_span_with_its_text_encoded() =>
        Assert.Equal("<span class=\"quiet-mark\" title=\"A &amp; B\">A &amp; B</span>", Written((ref Html h) => new QuietMark("A & B").Write(ref h)));
}
