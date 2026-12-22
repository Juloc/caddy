using Base.Ui;

namespace Base.Tests;

/// <summary>MarkedField: a text field the app's script can mark words in, with an optional empty chip row; the markup works without script.</summary>
public class MarkedFieldTests
{
    private static readonly (string, string)[] Words = [("t.label", "Task"), ("t.hint", "Type a task"), ("form.error.required", "Please fill this in."), ("form.error.invalid", "Not valid.")];

    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(Words));

    [Fact]
    public void One_row_is_an_input_with_a_label_for_screen_readers_and_no_chip_row()
    {
        var html = Render(new MarkedField("text", "t.label"));
        Assert.StartsWith("<b-marked class=\"marked-field field\"><label class=\"sr-only\" for=\"f-text\">Task</label><div class=\"mf-box\"><input class=\"mf-input\" id=\"f-text\" name=\"text\" type=\"text\"", html);
        Assert.Contains("autocomplete=\"off\"", html);
        Assert.DoesNotContain("<textarea", html);
        Assert.DoesNotContain("mf-chips", html);
        Assert.DoesNotContain("required", html);
        Assert.DoesNotContain("maxlength", html);
        Assert.DoesNotContain("placeholder", html);
    }

    [Fact]
    public void More_rows_is_a_textarea_with_that_many_rows_and_the_options_are_written()
    {
        var html = Render(new MarkedField("text", "t.label") { Rows = 2, Id = "qa-text", PlaceholderKey = "t.hint", MaxLength = 400, Required = true, Chips = true });
        Assert.Contains("<textarea class=\"mf-input\" id=\"qa-text\" name=\"text\" rows=\"2\"", html);
        Assert.Contains("for=\"qa-text\"", html);
        Assert.Contains("placeholder=\"Type a task\"", html);
        Assert.Contains("maxlength=\"400\"", html);
        Assert.Contains("required", html);
        Assert.DoesNotContain("<input", html);
        Assert.Contains("</textarea></div><div class=\"chips mf-chips\"></div></b-marked>", html);     // the row is empty: the app's script fills it
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
    }

    [Fact]
    public void A_failed_state_refills_the_value_and_shows_the_error_of_the_field()
    {
        var failed = FormState.Failed(new Dictionary<string, string> { ["text"] = "a <b> #x", ["notes"] = "two\nlines" }, new Dictionary<string, string> { ["text"] = "required", ["notes"] = "invalid" });
        var one = Render(new MarkedField("text", "t.label", failed));
        Assert.Contains("class=\"marked-field field invalid\"", one);
        Assert.Contains("value=\"a &lt;b&gt; #x\"", one);
        Assert.Contains("aria-invalid=\"true\"", one);
        Assert.Contains("aria-describedby=\"f-text-error\"", one);
        Assert.Contains("autofocus", one);
        Assert.Matches("<p class=\"field-error\" id=\"f-text-error\">.*<span>Please fill this in.</span></p>", one);
        var area = Render(new MarkedField("notes", "t.label", failed) { Rows = 2 });
        Assert.Contains(">\ntwo\nlines</textarea>", area);
        Assert.Contains("<span>Not valid.</span>", area);
    }

    [Fact]
    public void The_script_and_the_css_ship_with_the_kit()
    {
        var assets = new Assets([typeof(Page).Assembly], new Dictionary<string, byte[]>());
        Assert.True(assets.Has("c/MarkedField.js"));
        var css = Repo.KitCss();
        Assert.Contains(".mf-mark {", css);
        Assert.Contains(".mf-chips:empty", css);
        // the script puts text into the mirror as text, never as markup (SEC-05)
        var js = File.ReadAllText(Repo.Path_("src", "Base.Ui", "Components", "MarkedField", "MarkedField.js"));
        Assert.DoesNotContain("innerHTML", js);
    }
}
