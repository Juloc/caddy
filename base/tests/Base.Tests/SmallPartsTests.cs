using System.Text.RegularExpressions;
using Base.Core;
using Base.Ui;
using Base.Web.Settings;

namespace Base.Tests;

/// <summary>The small parts of step 7d: the copy text, the dialog in two columns, the badge on a menu place and the group of settings drawn and read from their fields.</summary>
public class SmallPartsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> All = Texts.Load(typeof(Page).Assembly, typeof(Base.Web.BaseApp).Assembly);

    private static string Render(IComponent c, string language = "en")
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, All[language], "form-token");
        c.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_copy_text_is_the_text_itself_encoded_with_a_hidden_button_that_only_script_shows()
    {
        var html = Render(new CopyText("a <key> & more"));
        Assert.StartsWith("<b-copy class=\"copy\" data-icons=\"", html);
        Assert.Contains("<code class=\"secret copy-text\">a &lt;key&gt; &amp; more</code>", html);                 // the text is in the page, selectable, encoded
        Assert.Contains("class=\"btn sm quiet icon-only copy-btn\" type=\"button\" aria-label=\"Copy\" title=\"Copy\" hidden>", html);
        Assert.Contains("data-done=\"Copied\"", html);
        Assert.Contains("data-failed=\"Copying is not possible here. The text is selected.\"", html);
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
        Assert.Contains("Kopiert", Render(new CopyText("x"), "de"));
        // the files of the part exist and the script holds no text of its own (I18N-01)
        var assets = new Assets([typeof(Page).Assembly], new Dictionary<string, byte[]>());
        Assert.True(assets.Has("c/Copy.js"));
        Assert.True(assets.Has("kit.css"));
    }

    [Fact]
    public void A_dialog_of_size_l_holds_two_columns_in_the_order_they_are_given()
    {
        var html = Render(new DialogCard("common.save", "/back", [new DialogCols([new Text("one")], [new Text("two"), new Text("three")])], [], [], 'l'));
        Assert.Contains("<dialog class=\"sheet as-page size-l\"", html);
        Assert.Contains("<div class=\"sheet-cols\"><div class=\"sheet-col\">one</div><div class=\"sheet-col\">twothree</div></div>", html);
        Assert.DoesNotContain("size-s", html);
        Assert.Contains("class=\"sheet as-page size-s\"", Render(new DialogCard("common.save", "/back", [], [], [], 's')));
    }

    [Fact]
    public void A_menu_badge_is_a_dot_a_count_or_a_mark_with_words_for_a_screen_reader_and_none_is_nothing()
    {
        string W(MenuBadge b) { var buffer = new System.Buffers.ArrayBufferWriter<byte>(); var h = new Html(buffer, All["en"]); b.Write(ref h); return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan); }
        Assert.Equal("<span class=\"nav-badge dot\"><span class=\"sr-only\">Something new here</span></span>", W(MenuBadge.Dot));
        Assert.Equal("<span class=\"nav-badge count\"><span aria-hidden=\"true\">12</span><span class=\"sr-only\">12 Needs attention</span></span>", W(MenuBadge.Of(12)));
        Assert.Contains("<span aria-hidden=\"true\">99+</span>", W(MenuBadge.Of(250)));
        Assert.Equal("<span class=\"nav-badge count\"><span aria-hidden=\"true\">!</span><span class=\"sr-only\">Needs attention</span></span>", W(MenuBadge.Mark));
        Assert.Equal("", W(MenuBadge.None));
        Assert.True(MenuBadge.Of(0).IsNone);
        Assert.True(MenuBadge.Of(-4).IsNone);
        Assert.Equal(7, MenuBadge.Of(7).Count);
    }

    private static readonly SettingField[] Fields =
    [
        SettingField.Number("p.days", "set.days", 1, 90, 14, "set.days_hint"),
        SettingField.Switch("p.stats", "set.stats", true),
        SettingField.Text("p.email", "set.email", 20),
        SettingField.OneOf("p.level", "set.level", [new("low", "set.low"), new("high", "set.high")], "low"),
    ];

    private static TextSet SetTexts => HtmlWriterTests.Texts(("set.title", "Group"), ("set.days", "Days"), ("set.days_hint", "1 to 90"), ("set.stats", "Stats"), ("set.email", "Email"), ("set.level", "Level"), ("set.low", "Low"), ("set.high", "High"),
        ("common.save", "Save"), ("form.error.out_of_range", "Out of range."), ("form.error.invalid", "Not valid."), ("form.error.too_long", "Too long."));

    private static string Group(IReadOnlyDictionary<string, string> stored, FormState? state = null)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, SetTexts, "form-token");
        new SettingsGroup("set.title", Fields, stored, state ?? FormState.Empty, "/settings/proxy").Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static FormData Posted(params (string, string)[] fields) =>
        new(new Microsoft.AspNetCore.Http.FormCollection(fields.ToDictionary(f => f.Item1, f => new Microsoft.Extensions.Primitives.StringValues(f.Item2))));

    [Fact]
    public void A_settings_group_shows_the_stored_values_or_the_defaults_in_the_control_each_field_declares()
    {
        var defaults = Group(new Dictionary<string, string>());
        Assert.Contains("<form class=\"stack\" method=\"post\" action=\"/settings/proxy\">", defaults);
        Assert.Contains("name=\"p.days\"", defaults);
        Assert.Contains("type=\"number\"", defaults);
        Assert.Contains("value=\"14\"", defaults);                                  // the default
        Assert.Contains("min=\"1\" max=\"90\"", defaults);
        Assert.Contains("name=\"p.stats\" value=\"1\" checked", defaults);       // the switch default is on
        Assert.Contains("<option value=\"low\" selected>Low</option>", defaults);

        var stored = Group(new Dictionary<string, string> { ["p.days"] = "30", ["p.stats"] = "false", ["p.email"] = "\"ops@example.com\"", ["p.level"] = "\"high\"" });
        Assert.Contains("value=\"30\"", stored);
        Assert.DoesNotContain("name=\"p.stats\" value=\"1\" checked", stored);
        Assert.Contains("value=\"ops@example.com\"", stored);
        Assert.Contains("<option value=\"high\" selected>High</option>", stored);
        // a stored value that is not what the field takes falls back to the default
        Assert.Contains("value=\"14\"", Group(new Dictionary<string, string> { ["p.days"] = "{broken" }));

        // an answer to a failed post keeps what was entered and says what was wrong at the field
        var again = Group(new Dictionary<string, string>(), FormState.Failed(new Dictionary<string, string> { ["p.days"] = "99" }, new Dictionary<string, string> { ["p.days"] = "out_of_range" }));
        Assert.Contains("value=\"99\"", again);
        Assert.Contains("Out of range.", again);
    }

    [Fact]
    public void A_settings_group_can_leave_out_its_card_and_its_save_and_several_sections_share_one_form_that_the_pill_saves()
    {
        string Show(IComponent c) { var b = new System.Buffers.ArrayBufferWriter<byte>(); var h = new Html(b, SetTexts, "form-token"); c.Write(ref h); return System.Text.Encoding.UTF8.GetString(b.WrittenSpan); }
        var none = new Dictionary<string, string>();
        var plain = Show(new SettingsGroup("set.title", Fields, none, FormState.Empty, "/s") { Save = false, Card = false, Id = "g1" });
        Assert.DoesNotContain("Save", plain);
        Assert.DoesNotContain("class=\"card", plain);
        Assert.DoesNotContain("Group", plain);                                      // no card, no title
        Assert.Contains("id=\"g1\"", plain);
        Assert.Contains("name=\"p.days\"", plain);

        var one = Show(new SettingsForm([new("set.title", [Fields[0], Fields[1]]), new("set.title", [Fields[2], Fields[3]]) { NoteKey = "set.days_hint" }], none, FormState.Empty, "/s") { Id = "all" });
        Assert.Equal(1, one.Split("<form ").Length - 1);                            // ONE form for both cards
        Assert.Equal(2, one.Split(">Group<").Length - 1);
        Assert.Contains("id=\"all\"", one);
        Assert.Contains("name=\"p.level\"", one);
        Assert.DoesNotContain("Save", one);                                          // the pill's button saves
        Assert.Contains("Save", Show(new SettingsForm([new("set.title", [Fields[0]])], none, FormState.Empty, "/s") { Save = true }));

        // a note with a link to a page of this app: the link is encoded, a path that leaves the server writes no link
        var linked = Show(new SettingsForm([new("set.title", [Fields[0]]) { NoteKey = "set.days_hint", NoteLinkKey = "set.title", NoteHref = "/x?a=1&b=<2>" }], none, FormState.Empty, "/s"));
        Assert.Contains("1 to 90 <a href=\"/x?a=1&amp;b=&lt;2&gt;\">Group</a></p>", linked);
        foreach (var away in new[] { "https://example.com/", "//example.com/" })
            Assert.DoesNotContain("<a href", Show(new SettingsForm([new("set.title", [Fields[0]]) { NoteKey = "set.days_hint", NoteLinkKey = "set.title", NoteHref = away }], none, FormState.Empty, "/s")));
    }

    [Fact]
    public void A_setting_may_show_a_placeholder_from_a_key_or_from_data_and_data_is_encoded()
    {
        SettingField[] fields = [SettingField.Text("p.listen", "set.email", 20) with { PlaceholderValue = "caddy:443 <x>" }, SettingField.Text("p.email", "set.email", 20) with { PlaceholderKey = "set.low" }, SettingField.Text("p.none", "set.email", 20)];
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("set.title", "Group"), ("set.email", "Email"), ("set.low", "Low"), ("common.save", "Save"), ("form.placeholder_value", "{value}")), "form-token");
        new SettingsGroup("set.title", fields, new Dictionary<string, string>(), FormState.Empty, "/settings/proxy").Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("placeholder=\"caddy:443 &lt;x&gt;\"", html);
        Assert.Contains("placeholder=\"Low\"", html);
        Assert.Equal(2, html.Split("placeholder=").Length - 1);
    }

    [Fact]
    public void A_posted_group_becomes_the_changes_of_the_service_and_a_wrong_field_stands_at_its_key()
    {
        var (input, error) = SettingsGroup.Read(Posted(("p.days", " 30 "), ("p.stats", "1"), ("p.email", "ops@example.com"), ("p.level", "high")), Fields);
        Assert.Null(error);
        Assert.Equal(["p.days=30", "p.stats=true", "p.email=\"ops@example.com\"", "p.level=\"high\""], input!.Changes.Select(c => c.Key + "=" + c.Json).ToArray());

        // a switch that was not posted is off; an empty number or text takes the setting back to its default
        (input, error) = SettingsGroup.Read(Posted(("p.days", ""), ("p.email", ""), ("p.level", "low")), Fields);
        Assert.Null(error);
        Assert.Equal(["p.days=<default>", "p.stats=false", "p.email=<default>", "p.level=\"low\""], input!.Changes.Select(c => c.Key + "=" + (c.Json ?? "<default>")).ToArray());

        // wrong: a number out of range or no number, a text too long, a choice that is none of the options: every one at its own key, nothing to save
        (input, error) = SettingsGroup.Read(Posted(("p.days", "500"), ("p.email", new string('x', 21)), ("p.level", "extreme")), Fields);
        Assert.Null(input);
        Assert.Equal(ErrorKind.Invalid, error!.Kind);
        Assert.Equal(new Dictionary<string, string> { ["p.days"] = "out_of_range", ["p.email"] = "too_long", ["p.level"] = "invalid" }, error.Fields);
        (input, error) = SettingsGroup.Read(Posted(("p.days", "ten"), ("p.level", "low")), Fields);
        Assert.Equal("invalid", error!.Fields!["p.days"]);

        // a value the form could make is still checked by the rule of the setting: the group is the way a form looks, the rule decides (OPS-03)
        var rules = new SettingRules([SettingRule.Int("p.days", SettingScope.Instance, 1, 20)]);
        Assert.Null(rules.Find(SettingScope.Instance, "p.days")!.Normalize(System.Text.Json.JsonDocument.Parse("30").RootElement));
    }

    [Fact]
    public void A_long_setting_takes_a_whole_number_past_an_int_inside_its_range_and_nothing_else()
    {
        var rule = SettingRule.Long("p.bytes", SettingScope.Instance, 0, 10_000_000_000);
        string? Run(string json) => rule.Normalize(System.Text.Json.JsonDocument.Parse(json).RootElement);
        Assert.Equal("5000000000", Run("5000000000"));
        Assert.Equal("0", Run("0"));
        Assert.Null(Run("-1"));
        Assert.Null(Run("10000000001"));
        Assert.Null(Run("1.5"));
        Assert.Null(Run("\"5\""));
        Assert.Equal(504, new Base.Core.Error(Base.Core.ErrorKind.GatewayTimeout, "timeout", "x").Status);
    }

    [Fact]
    public void A_list_is_one_setting_with_a_line_to_a_value_and_the_rules_name_every_wrong_field_at_once()
    {
        SettingField[] fields = [SettingField.List("p.hosts", "set.hosts", 3, 20), SettingField.Number("p.days", "set.days", 1, 90, 14), SettingField.Text("p.email", "set.email", 20)];
        var rules = new SettingRules([SettingRule.TextList("p.hosts", SettingScope.Instance, 3, 20, s => s.EndsWith(".example.com")), SettingRule.Int("p.days", SettingScope.Instance, 1, 20), SettingRule.Text("p.email", SettingScope.Instance, 20)]);

        var (input, error) = SettingsGroup.Read(Posted(("p.hosts", " a.example.com \r\n\r\nb.example.com\n"), ("p.days", "5"), ("p.email", "")), fields, rules, SettingScope.Instance);
        Assert.Null(error);
        Assert.Equal(["p.hosts=[\"a.example.com\",\"b.example.com\"]", "p.days=5", "p.email=<default>"], input!.Changes.Select(c => c.Key + "=" + (c.Json ?? "<default>")).ToArray());
        (input, _) = SettingsGroup.Read(Posted(("p.hosts", "  \n"), ("p.days", "5")), fields, rules, SettingScope.Instance);
        Assert.Null(input!.Changes[0].Json);                                        // an empty list is the default

        // every wrong field at once: a line the rule refuses, a number the rule refuses (the form's own range is wider), a list with too many lines or a line too long; nothing is saved
        (input, error) = SettingsGroup.Read(Posted(("p.hosts", "a.example.com\nevil.test"), ("p.days", "50"), ("p.email", "ok")), fields, rules, SettingScope.Instance);
        Assert.Null(input);
        Assert.Equal(new Dictionary<string, string> { ["p.hosts"] = "invalid", ["p.days"] = "invalid" }, error!.Fields);
        (_, error) = SettingsGroup.Read(Posted(("p.hosts", "a\nb\nc\nd"), ("p.days", "x")), fields);
        Assert.Equal(new Dictionary<string, string> { ["p.hosts"] = "too_long", ["p.days"] = "invalid" }, error!.Fields);
        (_, error) = SettingsGroup.Read(Posted(("p.hosts", new string((char)120, 21))), fields);
        Assert.Equal("too_long", error!.Fields!["p.hosts"]);

        // shown: the stored array as lines in a text area
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("set.title", "G"), ("set.hosts", "Hosts"), ("set.days", "D"), ("set.email", "E"), ("common.save", "Save")), "t");
        new SettingsGroup("set.title", fields, new Dictionary<string, string> { ["p.hosts"] = "[\"a.example.com\",\"b.example.com\"]" }, FormState.Empty, "/x").Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("<textarea", html);
        Assert.Contains("a.example.com\nb.example.com", html);
    }
}

public class SpanChooserTests
{
    [Fact]
    public void A_span_is_read_from_the_address_counted_back_from_now_and_offered_as_links()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(BackSpan.Quarter, BackSpans.FromQuery("90d"));
        Assert.Equal(BackSpan.Week, BackSpans.FromQuery("x\" onclick"));
        Assert.Equal(BackSpan.Month, BackSpans.FromQuery(null, BackSpan.Month));
        Assert.Equal(now.AddHours(-24), BackSpans.Start(BackSpan.Day, now));
        Assert.Equal(new DateTimeOffset(2025, 11, 30, 12, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Year, now));
        Assert.Null(BackSpans.Start(BackSpan.All, now));
        foreach (var s in BackSpans.Offered) Assert.Equal(s, BackSpans.Parse(BackSpans.Name(s)));

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, Base.Ui.Texts.Load(typeof(Page).Assembly)["en"]);
        new SpanChooser("/stats", BackSpan.Week, keep: "host=a.example.com").Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("href=\"/stats?span=7d&amp;host=a.example.com\"", html);
        Assert.Contains("chip on\" href=\"/stats?span=7d", html);
        Assert.Equal(6, html.Split("<a ").Length - 1);
    }
}
