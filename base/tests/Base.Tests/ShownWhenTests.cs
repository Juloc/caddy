using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>ShownWhen and FormState.When: slots, the marks the choice controls write, data-if against data-unless, nesting, and the 32 kit rules.</summary>
public class ShownWhenTests
{
    private static readonly TextSet Words = HtmlWriterTests.Texts(("l", "L"), ("a", "A"), ("b", "B"), ("c", "C"));
    private static readonly Choice[] Choices = [new("home", "a"), new("domain", "b"), new("other", "c")];

    private static string R(params IComponent[] parts)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok");
        new Form("/x", parts).Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void The_same_set_gets_the_same_slot_in_any_order_and_other_sets_get_new_ones()
    {
        var s = new FormState(null, null);
        Assert.Equal("a", s.When("how", "home", "domain"));
        Assert.Equal("a", s.When("how", "domain", "home", "home"));
        Assert.Equal("b", s.When("how", "home"));
        Assert.Equal("c", s.When("kind", "home"));
    }

    [Fact]
    public void The_seventeenth_set_fails_loudly()
    {
        var s = new FormState(null, null);
        for (var i = 0; i < 16; i++) s.When("n", "v" + i);
        Assert.Equal("p", s.When("n", "v15"));
        Assert.Throws<InvalidOperationException>(() => s.When("n", "v16"));
    }

    [Fact]
    public void A_fresh_state_takes_conditions_and_the_shared_empty_one_refuses_them()
    {
        // a page's Form on a first visit is FormState.New(): its own, so a form shown for the first time can hold ShownWhen
        var a = FormState.New();
        var b = FormState.New();
        Assert.NotSame(a, b);
        Assert.NotSame(FormState.Empty, a);
        Assert.Equal("a", a.When("how", "home"));
        Assert.Equal("a", b.When("kind", "break"));
        Assert.Throws<InvalidOperationException>(() => FormState.Empty.When("how", "home"));
    }

    [Fact]
    public void A_condition_needs_a_value()
    {
        Assert.Throws<ArgumentException>(() => new FormState(null, null).When("n"));
    }

    [Fact]
    public void Select_options_segmented_inputs_and_tiles_carry_the_mark_of_their_value()
    {
        var s = new FormState(null, null);
        var a = s.When("how", "home");
        var b = s.When("how", "home", "domain");
        var html = R(new ShownWhen(s, "how", ["home"]), new ShownWhen(s, "how", ["home", "domain"]),
            new FormSelect("how", "l", s, Choices), new FormSegmented("how", "l", s, Choices),
            new ChoiceTiles("how", "l", s, [new Tile("home", "a"), new Tile("domain", "b")]));
        Assert.Equal((a, b), ("a", "b"));
        Assert.Equal(1, Count(html, "<option value=\"home\" data-on=\"a b\""));
        Assert.Contains("<option value=\"domain\" data-on=\"b\"", html);
        Assert.Contains("<option value=\"other\">", html);
        Assert.True(Count(html, "value=\"home\" data-on=\"a b\"") >= 3);
    }

    private static int Count(string s, string needle) => (s.Length - s.Replace(needle, "").Length) / needle.Length;

    [Fact]
    public void A_check_box_marks_its_value_and_a_control_of_another_name_none()
    {
        var s = new FormState(null, null);
        var html = R(new ShownWhen(s, "on", ["1"]), new FormCheck("on", "l", s), new FormCheck("off", "l", s));
        Assert.Contains("name=\"on\" value=\"1\" data-on=\"a\"", html);
        Assert.Contains("name=\"off\" value=\"1\"", html);
        Assert.DoesNotContain("name=\"off\" value=\"1\" data-on", html);
    }

    [Fact]
    public void A_switch_marks_itself_like_a_check_box()
    {
        var s = new FormState(null, null);
        var html = R(new ShownWhen(s, "tls", ["1"]), new FormSwitch("tls", "l", s), new FormSwitch("other", "l", s));
        Assert.Contains("role=\"switch\" name=\"tls\" value=\"1\" data-on=\"a\"", html);
        Assert.DoesNotContain("name=\"other\" value=\"1\" data-on", html);
    }

    [Fact]
    public void Shown_when_writes_data_if_and_not_writes_data_unless_and_nesting_writes_both()
    {
        var s = new FormState(null, null);
        var html = R(new ShownWhen(s, "kind", ["chore"], new ShownWhen(s, "who", ["rota"], new FormCheck("x", "l", s))), new ShownWhen(s, "kind", ["chore"], new FormCheck("y", "l", s)) { Not = true });
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(html, "<div[^>]*data-if=\"b\"[^>]*><div[^>]*data-if=\"a\"[^>]*>"), html);
        Assert.Contains("stack", html);
        Assert.Contains("data-unless=\"b\"", html);
        Assert.DoesNotContain(" style=", html);
    }

    [Fact]
    public void The_kit_css_has_the_32_static_rules()
    {
        var css = File.ReadAllText(Repo.Path_(["src", "Base.Ui", "Components", "ShownWhen", "ShownWhen.css"]));
        foreach (var c in "abcdefghijklmnop")
        {
            Assert.Contains($"form:not(:has(:checked[data-on~=\"{c}\"])) [data-if~=\"{c}\"] {{ display: none; }}", css);
            Assert.Contains($"form:has(:checked[data-on~=\"{c}\"]) [data-unless~=\"{c}\"] {{ display: none; }}", css);
        }
    }
}
