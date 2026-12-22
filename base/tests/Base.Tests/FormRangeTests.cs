using System.Text.RegularExpressions;
using Base.Ui;
using Microsoft.AspNetCore.Http;

namespace Base.Tests;

/// <summary>FormRange: two labelled number fields that work alone (the groove above them is only painted by script), the echo after a failed post, and the posted ends read inside the range and swapped when crossed.</summary>
public class FormRangeTests
{
    private static readonly (string, string)[] Words =
    [("r.label", "Year"), ("r.hint", "Both ends count."), ("filterbar.range_from", "From"), ("filterbar.range_to", "To"), ("form.error.invalid", "Not valid.")];

    private static string Render(IComponent c, out IReadOnlyList<string> uses)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var collected = new PageUses();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "form-token", null, collected);
        c.Write(ref h);
        uses = collected.Files;
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static FormData Posted(params (string, string)[] values) => new(new FormCollection(values.ToDictionary(v => v.Item1, v => new Microsoft.Extensions.Primitives.StringValues(v.Item2))));

    [Fact]
    public void It_writes_two_labelled_number_fields_with_min_max_step_values_and_names_and_the_script()
    {
        var html = Render(new FormRange("y_from", "y_to", "r.label", FormState.Empty, 1950, 2026, 1990, 2010, 2), out var uses);
        Assert.Contains("<b-range class=\"rr\" role=\"group\" aria-labelledby=\"f-y_from-label\" data-min=\"1950\" data-max=\"2026\" data-step=\"2\">", html);
        Assert.Contains("id=\"f-y_from-label\">Year</span>", html);
        Assert.Matches("<label class=\"rr-n\" for=\"f-y_from\"><span id=\"f-y_from-word\">From</span><input class=\"input\" id=\"f-y_from\" name=\"y_from\" type=\"number\" value=\"1990\" min=\"1950\" max=\"2026\" step=\"2\"", html);
        Assert.Matches("<label class=\"rr-n\" for=\"f-y_to\"><span id=\"f-y_to-word\">To</span><input class=\"input\" id=\"f-y_to\" name=\"y_to\" type=\"number\" value=\"2010\" min=\"1950\" max=\"2026\" step=\"2\"", html);
        Assert.Contains("class=\"rr-track\" aria-hidden=\"true\"", html);      // the groove is there before the script, so nothing moves when it starts
        Assert.DoesNotContain("role=\"slider\"", html);                       // the knobs are the script's
        Assert.DoesNotContain("style=", html);
        Assert.Contains("c/FormRange.js", uses);
    }

    [Fact]
    public void After_a_failed_post_the_entered_values_come_back_and_the_error_is_tied_to_both_fields()
    {
        var failed = FormState.Failed(new Dictionary<string, string> { ["y_from"] = "2020", ["y_to"] = "x" }, new Dictionary<string, string> { ["y_to"] = "invalid" });
        var html = Render(new FormRange("y_from", "y_to", "r.label", failed, 1950, 2026, 1990, 2010) { HintKey = "r.hint" }, out _);
        Assert.Contains("value=\"2020\"", html);
        Assert.Contains("value=\"x\"", html);
        Assert.DoesNotContain("value=\"1990\"", html);
        Assert.Equal(2, Regex.Matches(html, "aria-invalid=\"true\" aria-describedby=\"f-y_from-error\"").Count);
        Assert.Contains("<div class=\"field invalid\">", html);
        Assert.Matches("<p class=\"field-error\" id=\"f-y_from-error\">.*Not valid.", html);
    }

    [Fact]
    public void A_hint_is_written_and_the_fields_point_at_it()
    {
        var html = Render(new FormRange("a", "b", "r.label", FormState.Empty, 0, 10, 0, 10) { HintKey = "r.hint" }, out _);
        Assert.Contains("<p class=\"field-hint\" id=\"f-a-hint\">Both ends count.</p>", html);
        Assert.Equal(2, Regex.Matches(html, "aria-describedby=\"f-a-hint\"").Count);
    }

    [Fact]
    public void Posted_values_bind_as_whole_numbers()
    {
        Assert.Equal((1990, 2010), FormRange.Read(Posted(("y_from", "1990"), ("y_to", " 2010 ")), "y_from", "y_to", 1950, 2026, 1950, 2026));
    }

    [Fact]
    public void A_from_above_to_is_swapped_as_the_date_range_does()
    {
        Assert.Equal((1980, 2000), FormRange.Read(Posted(("y_from", "2000"), ("y_to", "1980")), "y_from", "y_to", 1950, 2026, 1950, 2026));
    }

    [Fact]
    public void A_missing_or_broken_value_is_the_start_and_a_value_outside_the_range_is_kept_inside_it()
    {
        Assert.Equal((1990, 2026), FormRange.Read(Posted(("y_from", "abc")), "y_from", "y_to", 1950, 2026, 1990, 2026));
        Assert.Equal((1950, 2026), FormRange.Read(Posted(("y_from", "1800"), ("y_to", "3000")), "y_from", "y_to", 1950, 2026, 1990, 2010));
    }
}
