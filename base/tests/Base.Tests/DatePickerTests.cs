using Base.Ui;

namespace Base.Tests;

/// <summary>The date picker (<c>b-date</c> over a real <c>input type=date</c>): the ISO value and the name stay in the input, the words come from the page's texts, the script is used; a date field of the page without the picker does not exist.</summary>
public class DatePickerTests
{
    private static TextSet Texts => HtmlWriterTests.Texts(("d", "Due"), ("datepicker.prev", "Previous month"), ("datepicker.next", "Next month"), ("datepicker.clear", "Clear"), ("datepicker.empty", "Choose a date"), ("datepicker.any", "any"), ("filterbar.range_from", "From"), ("filterbar.range_to", "To"), ("ph", "From"));

    private static string Render(IComponent c, out IReadOnlyList<string> uses)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var collected = new PageUses();
        var h = new Html(buffer, Texts, "form-token", null, collected);
        c.Write(ref h);
        uses = collected.Files;
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_date_field_is_the_picker_around_the_real_input_that_keeps_the_ISO_value_and_the_name()
    {
        var html = Render(new FormControl("due", "d", FormState.Empty, ControlKind.Date, 0, "2026-12-19"), out var uses);
        Assert.Contains("<b-date class=\"bd\"", html);
        Assert.Contains("<input class=\"input\" id=\"f-due\" name=\"due\" type=\"date\" value=\"2026-12-19\"", html);
        Assert.Contains("data-empty=\"Choose a date\"", html);
        Assert.Contains("data-prev=\"Previous month\"", html);
        Assert.Contains("data-next=\"Next month\"", html);
        Assert.Contains("data-clear=\"Clear\"", html);
        Assert.Contains("c/DatePicker.js", uses);
        Assert.True(html.IndexOf("<b-date", StringComparison.Ordinal) < html.IndexOf("<input", StringComparison.Ordinal) && html.IndexOf("</b-date>", StringComparison.Ordinal) > html.IndexOf("<input", StringComparison.Ordinal));
    }

    [Fact]
    public void A_hidden_label_names_the_empty_field_and_other_kinds_get_no_picker()
    {
        Assert.Contains("data-empty=\"From\"", Render(new FormControl("due", "d", FormState.Empty, ControlKind.Date).LabelHidden("ph"), out _));
        var text = Render(new FormControl("n", "d", FormState.Empty, ControlKind.Number), out var uses);
        Assert.DoesNotContain("b-date", text);
        Assert.DoesNotContain("c/DatePicker.js", uses);
    }

    [Fact]
    public void A_range_is_one_picker_around_two_real_date_inputs_with_their_ISO_names_and_the_word_any()
    {
        var html = Render(new DateRange("due_from", "due_to", "d", "2026-12-01", "2026-12-30"), out var uses);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<b-date "));
        Assert.Contains("data-range", html);
        Assert.Contains("data-empty=\"any\"", html);
        Assert.Contains("name=\"due_from\" type=\"date\" value=\"2026-12-01\"", html);
        Assert.Contains("name=\"due_to\" type=\"date\" value=\"2026-12-30\"", html);
        Assert.Contains("for=\"f-due_from\"", html);
        Assert.Contains("c/DatePicker.js", uses);
    }
}
