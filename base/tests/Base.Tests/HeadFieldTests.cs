using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>HeadField: the value in the head of an item that is a text field; its hint and error stand in a place of their own below the head.</summary>
public class HeadFieldTests
{
    private static readonly (string, string)[] Words =
    [("t.label", "Label"), ("t.hint", "A hint"), ("form.error.required", "Please fill this in."), ("form.error.invalid", "Not valid.")];

    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(Words));

    private static FormState Failed(string name, string entered, string code) =>
        FormState.Failed(new Dictionary<string, string> { [name] = entered }, new Dictionary<string, string> { [name] = code });

    [Fact]
    public void The_value_is_echoed_after_a_failed_post_and_the_error_stands_in_the_note_that_the_input_points_at()
    {
        var f = new HeadField("total", "t.label", Failed("total", "12,5x", "invalid"), "9,00") { FormId = "head-form", HintKey = "t.hint" };
        var input = Render(f.Input);
        var note = Render(f.Note);
        Assert.Contains("value=\"12,5x\"", input);
        Assert.DoesNotContain("9,00", input);
        Assert.Contains("aria-invalid=\"true\"", input);
        Assert.Contains("aria-describedby=\"f-total-hint f-total-error\"", input);
        Assert.Contains("autofocus", input);
        Assert.Contains("class=\"head-field invalid\"", input);
        Assert.Contains("<p class=\"field-hint\" id=\"f-total-hint\">A hint</p>", note);
        Assert.Matches("<p class=\"field-error\" id=\"f-total-error\">.*<span>Not valid.</span></p>", note);
    }

    [Fact]
    public void A_first_visit_shows_the_start_value_and_a_note_without_hint_and_error_writes_nothing()
    {
        var f = new HeadField("total", "t.label", FormState.Empty, "9,00");
        var input = Render(f.Input);
        Assert.Contains("value=\"9,00\"", input);
        Assert.DoesNotContain("aria-invalid", input);
        Assert.DoesNotContain("aria-describedby", input);
        Assert.DoesNotContain("autofocus", input);
        Assert.Equal("", Render(f.Note));
        // a hint alone is described and written
        var hinted = new HeadField("total", "t.label", FormState.Empty) { HintKey = "t.hint" };
        Assert.Contains("aria-describedby=\"f-total-hint\"", Render(hinted.Input));
        Assert.Contains("id=\"f-total-hint\"", Render(hinted.Note));
        Assert.DoesNotContain("field-error", Render(hinted.Note));
    }

    [Fact]
    public void The_input_names_its_form_has_a_screen_reader_label_and_the_suffix_follows_it_and_the_options_are_written()
    {
        var f = new HeadField("total", "t.label", FormState.Empty) { FormId = "head-form", Id = "f-x", Suffix = "€ <", Inputmode = "decimal", Autocomplete = "off", Required = true, MaxLength = 12 };
        var html = Render(f.Input);
        Assert.StartsWith("<span class=\"head-field\"><label class=\"sr-only\" for=\"f-x\">Label</label><input class=\"head-field-input\" id=\"f-x\" name=\"total\"", html);
        Assert.Contains("form=\"head-form\"", html);
        Assert.Contains("inputmode=\"decimal\"", html);
        Assert.Contains("autocomplete=\"off\"", html);
        Assert.Contains("required", html);
        Assert.Contains("maxlength=\"12\"", html);
        Assert.Matches("<input [^>]*>" + Regex.Escape("<span class=\"head-field-suffix\">€ &lt;</span></span>") + "$", html);
        Assert.DoesNotContain("style=", html);
    }

    [Fact]
    public void Only_the_first_wrong_control_asks_for_the_focus_and_the_field_of_another_form_keeps_its_start_value()
    {
        var state = FormState.Failed(new Dictionary<string, string> { ["_form"] = "b", ["a"] = "1", ["b"] = "2" }, new Dictionary<string, string> { ["a"] = "required", ["b"] = "required" });
        var html = Render(new HeadField("a", "t.label", state, "s") { FormId = "a-form" }.Input) + Render(new HeadField("b", "t.label", state, "s") { FormId = "b" }.Input);
        Assert.Single(Regex.Matches(html, "autofocus"));
        Assert.Contains("name=\"a\" type=\"text\" form=\"a-form\" value=\"s\"", html);   // the form that was not sent keeps its value
        Assert.Contains("name=\"b\" type=\"text\" form=\"b\" value=\"2\"", html);
    }
}
