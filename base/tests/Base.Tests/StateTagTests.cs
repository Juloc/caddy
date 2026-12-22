using Base.Ui;

namespace Base.Tests;

/// <summary>The state tag (KIT-01, KIT-02, decision 397): a soft tag with an icon for the state of a list entry. Five states, each with a class of the badge and a default icon; the icon and the words can be replaced.</summary>
public class StateTagTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([
        ("state.ok", "Active"), ("state.warn", "Attention"), ("state.blocked", "Blocked"), ("state.hidden", "Hidden"), ("state.waiting", "Waiting"), ("t.own", "Own <&>")]));

    private static string Icon(string name) => "<svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#" + name + "\"></use></svg>";

    [Theory]
    [InlineData("ok", "ok", "check-circle", "Active")]
    [InlineData("warn", "gone", "alert", "Attention")]
    [InlineData("blocked", "danger", "lock", "Blocked")]
    [InlineData("hidden", "no", "eye-off", "Hidden")]
    [InlineData("waiting", "wait", "clock", "Waiting")]
    public void Each_state_is_a_badge_of_its_kind_with_its_icon_and_its_words(string state, string kind, string icon, string words) =>
        Assert.Equal(" <span class=\"badge " + kind + "\">" + Icon(icon) + words + "</span> ", Render(new StateTag(state)));

    [Fact]
    public void The_icon_and_the_words_can_be_replaced_and_a_text_is_encoded()
    {
        Assert.Equal(" <span class=\"badge ok\">" + Icon("key") + "Own &lt;&amp;&gt;</span> ", Render(new StateTag("ok") { Icon = Ic.Key, TextKey = "t.own" }));
        Assert.Equal(" <span class=\"badge danger\">" + Icon("lock") + "a &amp; b</span> ", Render(new StateTag("blocked") { Text = "a & b" }));
    }

    [Fact]
    public void An_unknown_state_is_refused() =>
        Assert.Throws<ArgumentException>(() => Render(new StateTag("fine")));

    [Fact]
    public void The_colours_of_every_kind_come_from_tokens()
    {
        var css = Repo.KitCss();
        foreach (var kind in new[] { "ok", "gone", "danger", "no" })
            Assert.Matches(@"\.badge\." + kind + @"\b[^{]*\{[^}]*(var\(--[a-z0-9-]+\))", css);
        Assert.DoesNotMatch(@"\.badge[^{]*\{[^}]*#[0-9a-fA-F]{3,6}\b", css);
    }

    [Fact]
    public void The_icons_of_the_states_are_in_the_sprite_in_both_packs()
    {
        var sprite = Repo.Read("src", "Base.Ui", "Kit", "icons.svg");
        foreach (var id in new[] { "check-circle", "alert", "lock", "eye-off", "clock" })
        {
            Assert.Contains("id=\"" + id + "\"", sprite);
            Assert.Contains("id=\"" + id + "-filled\"", sprite);
        }
    }
}
