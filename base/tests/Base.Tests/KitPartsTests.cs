using Base.Ui;

namespace Base.Tests;

/// <summary>The logic of the parts of kit slice 1 (1.4): what a part decides, not how it looks (the catalogue and the demo page show that).</summary>
public class KitPartsTests
{
    private static string Render(IComponent c, params (string, string)[] texts) =>
        HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(texts));

    [Fact]
    public void A_count_takes_the_one_text_for_one_and_the_other_text_for_the_rest()
    {
        (string, string)[] texts = [("t.n.one", "{n} thing"), ("t.n.other", "{n} things")];
        Assert.Equal("1 thing", Render(new Counted("t.n", 1), texts));
        Assert.Equal("0 things", Render(new Counted("t.n", 0), texts));
        Assert.Equal("3 things", Render(new Counted("t.n", 3), texts));
    }

    [Theory]
    [InlineData(80, 100, 80)]
    [InlineData(0, 100, 0)]
    [InlineData(-5, 100, 0)]
    [InlineData(100, 100, 100)]
    [InlineData(250, 100, 100)]
    [InlineData(9, 10, 90)]
    [InlineData(5, 0, 0)]
    [InlineData(double.NaN, 100, 0)]
    public void The_mark_of_a_meter_stands_at_a_whole_percent_from_0_to_100(double mark, double max, int expected)
    {
        Assert.Equal(expected, Meter.MarkPercent(mark, max));
    }

    [Fact]
    public void A_meter_with_a_mark_writes_it_as_a_class_and_a_meter_without_writes_none()
    {
        var with = Render(new Meter(62, 100) { Mark = 80 });
        Assert.Contains("<i class=\"mark meter-m-80\"></i>", with);
        Assert.DoesNotContain("style=", with);
        Assert.Contains("meter-m-100", Render(new Meter(3.2, 10) { Mark = 99 }));
        Assert.DoesNotContain("class=\"mark", Render(new Meter(62, 100)));
    }

    [Theory]
    [InlineData(1950, 2000, "meter-w-98")]
    [InlineData(1990, 2000, "meter-w-100")]
    [InlineData(2000, 2000, "meter-w-100")]
    [InlineData(2500, 2000, "meter-w-100")]
    [InlineData(94, 100, "meter-w-94")]
    public void The_fill_of_a_meter_is_a_class_that_never_passes_the_whole_bar(int value, int max, string fill)
    {
        Assert.Contains("mfill " + fill + "\"", Render(new Meter(value, max)));
        Assert.Contains("mfill " + fill + "\"", Render(new Meter((double)value, max)));
    }

    // The fill grows with the spring curve, which overshoots by about 4.5 %: a bar at 98 % passed the end of its track
    // while it grew (reported by the pages app, a meter at 1950 of 2000; 94 % stayed inside).
    [Fact]
    public void The_fill_of_a_meter_is_held_inside_its_track_and_does_not_grow_on_load()
    {
        var css = Repo.Read("src", "Base.Ui", "Components", "Meter", "Meter.css");       // the bar is a part of its own (decision 868)
        var rule = System.Text.RegularExpressions.Regex.Matches(css, @"^\.mfill \{[^}]*\}", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.NotEmpty(rule);
        Assert.Contains(rule, m => m.Value.Contains("max-width: 100%", StringComparison.Ordinal));
        Assert.DoesNotContain(rule, m => m.Value.Contains("animation:", StringComparison.Ordinal));
    }

    // Leaving the dash of a half-chosen header box for empty shrank the clip of the TICK shape over 0.22 s: a check flashed ("select one, deselect it", the owner, 20 Dec).
    // The mark of a box that is not checked has no transition.
    [Fact]
    public void The_mark_of_an_unchecked_box_has_no_transition_so_no_tick_flashes_when_the_dash_goes()
    {
        var css = Repo.KitCss();
        Assert.Contains(".t-check:not(:checked)::after, .check input:not(:checked)::after { transition: none; }", css);
    }

    // The later block of kit.css gave the fill the accent itself, so a meter's tone (ok, warn, danger) and its category colour were never seen: an overdrawn budget showed a black bar.
    // Every rule that colours .mfill on its own takes the tone of its row (--m-c), and a chip has a danger tone for a hint that is a warning.
    [Fact]
    public void The_fill_of_a_meter_shows_its_tone_and_a_chip_can_be_danger()
    {
        var css = Repo.Read("src", "Base.Ui", "Components", "Meter", "Meter.css");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(css, @"^\.mfill \{[^}]*\}", System.Text.RegularExpressions.RegexOptions.Multiline))
            if (m.Value.Contains("background:", StringComparison.Ordinal)) Assert.Matches(@"(background|--own): var\(--m-c", m.Value);
        Assert.Contains(".meter-row.danger { --m-c: var(--danger); }", css);
        css = Repo.KitCss();
        Assert.Matches(@"\n\.chip\.danger \{[^}]*background: var\(--danger-soft\)", css);
    }

    // The airy block of kit.css sets the pill of a phone (fixed, centred, translated) after the wide rule `.pill { display: contents }` and so won over it:
    // on 1440 px the box stayed a fixed, translated box in the middle of the screen and the actions of the page (.pill-act) were positioned inside it,
    // so the round "+" floated in the middle of the content and covered lists (seen on base 2.0.0-dev.3, still on dev.10).
    [Fact]
    public void On_a_wide_screen_the_pill_is_no_box_and_the_actions_are_placed_by_the_window_the_last_rule_decides()
    {
        var css = Repo.Read("src", "Base.Ui", "Components", "Dock", "Dock.css");       // the bar's rules are in its own file (decision 862)
        var phone = css.IndexOf("\n.pill { ", StringComparison.Ordinal);
        Assert.True(phone > 0, "the airy rule of the pill");
        var after = System.Text.RegularExpressions.Regex.Match(css[phone..], @"@media \(min-width: 900px\) \{\s*\.pill:not\(\.inline\) \{ display: contents; \}");
        Assert.True(after.Success, "a wide rule that gives the pill display: contents stands after the airy rule of the phone pill");
    }

    // The owner's decision of 2026-12-14 ("Ja, base für alle"): the page's actions stand in the top bar and nothing floats over the content on a phone. The floating "+" and "⋮" (.pill-act) are gone from the sheet.
    [Fact]
    public void The_page_actions_stand_in_the_top_bar_and_no_rule_of_the_floating_plus_is_left()
    {
        var css = Repo.AllCss();
        foreach (var gone in new[] { "pill-act", "pill-add", "pill-more" }) Assert.DoesNotContain(gone, css);
        var phone = System.Text.RegularExpressions.Regex.Match(css, @"\.btn\.top-act:not\(\.no-icon\) \{(?<body>[^}]*)\}");
        Assert.True(phone.Success, "the main action is an icon button in the top bar");
        Assert.Contains("border-radius: 50%", phone.Groups["body"].Value);
        Assert.Matches(@"\.page-acts \{[^}]*display: none;[^}]*\}", css);                       // the page's own head carries them on a computer only
        Assert.Matches(@"\.action-bar\.sel-only \{ display: none; \}", css);            // the floating selection bar is not drawn on a phone
    }

    // The sticky search bar above a list had the float shadow: heavy, and doubled above a card on a computer. At the top of the page it has none; a hairline comes with the scroll.
    [Fact]
    public void The_list_bar_has_no_float_shadow()
    {
        var css = Repo.KitCss();
        var rule = System.Text.RegularExpressions.Regex.Match(css, @"\n\.list-bar \{(?<body>[^}]*)\}");
        Assert.True(rule.Success);
        Assert.DoesNotContain("shadow-float", rule.Groups["body"].Value);
        Assert.Contains("box-shadow: none", rule.Groups["body"].Value);
    }

    [Fact]
    public void A_countdown_is_calm_far_away_amber_within_the_hour_and_red_when_it_has_passed()
    {
        Assert.Equal("", CountdownTag.ToneOf(TimeSpan.FromHours(2)));
        Assert.Equal("warn", CountdownTag.ToneOf(TimeSpan.FromHours(1)));
        Assert.Equal("warn", CountdownTag.ToneOf(TimeSpan.FromMinutes(1)));
        Assert.Equal("danger", CountdownTag.ToneOf(TimeSpan.Zero));
        Assert.Equal("danger", CountdownTag.ToneOf(TimeSpan.FromMinutes(-5)));
    }

    [Fact]
    public void The_height_of_a_small_bar_is_a_step_of_ten_on_the_scale_of_the_highest_value()
    {
        Assert.Equal("h-100", Bars.HeightClass(40, 40));
        Assert.Equal("h-50", Bars.HeightClass(20, 40));
        Assert.Equal("h-10", Bars.HeightClass(0, 40));
        Assert.Equal("h-100", Bars.HeightClass(500, 40));
        Assert.Equal("h-50", Bars.HeightClass(5, 3));        // a quiet series is scaled to 10, not to its own highest value
    }
}
