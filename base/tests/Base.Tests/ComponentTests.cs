using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Base.Tests;

/// <summary>
/// The components of 1.0 step 4a against the markup the 0.x functions of ui/ made (the same classes and the same element structure, so base.css styles them as before), the text they write is encoded,
/// and the icons: every name a component uses is in the sprite, and the sprite is made from the icons.js that is in the repository.
/// </summary>
public partial class ComponentTests
{
    private static TextSet T(params (string, string)[] more) => HtmlWriterTests.Texts([
        ("t.a", "Alpha <&>"), ("t.b", "Beta"), ("t.hint", "A hint"), ("t.empty", "Nothing"), ("t.label", "Label"), ("t.q", "Delete {name}?"),
        ("table.actions", "Actions"), ("bar.actions", "Actions"), ("common.back", "Back"), ("common.close", "Close"), ("common.cancel", "Cancel"), ("common.next", "Next"),
        ("color.app", "App colour"), ("color.custom", "Own colour"), ("toast.region", "Messages"), ("form.error.required", "Please fill this in."), ("form.error.invalid", "Not valid."), ("datepicker.prev", "Previous month"), ("datepicker.next", "Next month"), ("datepicker.clear", "Clear"), ("datepicker.empty", "Choose a date"), .. more]);

    private static string Render(HtmlWriterTests.Write write, params (string, string)[] more) => HtmlWriterTests.Render(write, T(more));

    private static string Render(IComponent c, params (string, string)[] more) => Render((ref Html h) => c.Write(ref h), more);

    // ---- app lead of a row ----

    [Fact]
    public void An_app_lead_is_the_themed_icon_with_its_own_class_the_symbol_or_the_first_letter()
    {
        var known = Render(new AppLead("Mail", Ic.Inbox));
        Assert.Contains("<span class=\"app-lead\" aria-hidden=\"true\"><span class=\"ico themed\"", known);
        Assert.Contains("icons.svg#inbox\"", known);
        foreach (var symbol in new string?[] { "no-such-symbol", null })
        {
            var letter = Render(new AppLead("zeta", symbol));
            Assert.Contains(">Z</span>", letter);
            Assert.DoesNotContain("<use", letter);
        }
        // in a tile it is the lead of the row, not the loose .ico the Tiles rule puts in the corner
        var row = Render(new ListRow(new AppLead("Mail", Ic.Inbox), new Text("Mail"), null));
        Assert.StartsWith("<li><div class=\"row wrap\"><span class=\"app-lead\"", row);
    }

    [Fact]
    public void A_linked_row_is_named_by_its_title_alone_and_the_ids_are_unique_per_row()
    {
        var list = Render(new RowList(
            new ListRow(new AppLead("Mail", Ic.Inbox), new Text("Mail"), new Text("sub"), new Text("tag")) { Href = "/a" },
            new ListRow(null, new Text("Same"), null) { Href = "/a" },
            new ListRow(null, new Text("Plain"), null)));
        var rows = System.Text.RegularExpressions.Regex.Matches(list, "<a class=\"row wrap\" href=\"/a\" aria-labelledby=\"([^\"]+)\">").Select(x => x.Groups[1].Value).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(2, rows.Distinct().Count());
        foreach (var id in rows) Assert.Contains($"<span class=\"rn\" id=\"{id}\">", list);        // the id belongs to the title element
        Assert.Contains("<span class=\"rn\" id=\"" + rows[0] + "\">Mail</span>", list);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(list, "<span class=\"rn\">Plain</span>"));        // a row that is not a link has no name to give
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(list, "aria-labelledby=\"" + rows[1] + "\""));
    }

    // ---- icons ----

    [Fact]
    public void An_icon_is_the_svg_of_0x_with_a_use_of_the_sprite_and_the_filled_pack_adds_its_class()
    {
        Assert.Equal("<svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check\"></use></svg>", Render(new Icon(Ic.Check)));
        Assert.Equal("<svg class=\"icon l duo\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check\"></use></svg>", Render(new Icon(Ic.Check, "l duo")));
        var filled = new IconSet("/a/x1/icons.svg", filled: true);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, T(), icons: filled);
        new Icon(Ic.Trash).Write(ref h);
        Assert.Equal("<svg class=\"icon filled\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/x1/icons.svg#trash-filled\"></use></svg>", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void Every_icon_name_the_components_use_is_in_the_sprite_in_both_packs()
    {
        var names = typeof(Ic).GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();
        Assert.True(names.Length > 20);
        Assert.All(names, n => Assert.True(IconSprite.Has(n), $"the sprite has no icon '{n}' (or no filled form of it)"));
        // a place of the menu with an icon the base does not have stops the start
        Assert.Throws<ArgumentException>(() => IconSprite.Require("no-such-icon"));
        Assert.Throws<ArgumentException>(() => new ShellInfo("App", new Glyph("<path d=\"M0 0\"/>"), [new Place("/", "t.a", "no-such-icon", "x")], false));
        // the sprite holds every icon of the 0.x icon file (93 when it was removed), each in both packs, and the brands
        var icons = IconSprite.Names.Where(n => !n.EndsWith("-filled", StringComparison.Ordinal) && !n.StartsWith("brand-", StringComparison.Ordinal)).ToArray();
        Assert.True(icons.Length >= 93, "the sprite lost icons: " + icons.Length);
        Assert.All(icons, g => Assert.True(IconSprite.Has(g), $"the sprite lacks the filled form of '{g}'"));
        Assert.All(new[] { "brand-whatsapp", "brand-instagram", "brand-github" }, b => Assert.Contains(b, IconSprite.Names));
    }

    [Fact]
    public void The_sprite_is_the_one_icon_file_and_says_where_it_came_from()
    {
        // the file was made once by drawing every icon of the 0.x icon file (ui/icons.js, in the history of the repository) in both packs; it is the source of the icons now, and nothing makes it again
        var sprite = Repo.Read("src", "Base.Ui", "Kit", "icons.svg");
        Assert.Contains("ui/icons.js", sprite);
        Assert.False(File.Exists(Repo.Path_("src", "Base.Ui", "Icons", "make-icons.sh")));
        // every symbol is a symbol of the 24 px grid, and no id is there twice
        var ids = Regex.Matches(sprite, "<symbol id=\"([a-z0-9-]+)\" viewBox=\"0 0 24 24\">").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(ids.Length, Regex.Matches(sprite, "<symbol ").Count);
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    // ---- small parts ----

    [Fact]
    public void A_notice_has_the_markup_of_notice_of_0x_and_its_text_is_encoded()
    {
        Assert.Equal("<div class=\"notice\" role=\"note\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#info\"></use></svg><div class=\"notice-text\">Alpha &lt;&amp;&gt;</div></div>",
            Render(Notice.Info("t.a")));
        Assert.Equal(Render(Notice.Info("t.a")), Render(Notice.Info("t.a")));
        Assert.Contains("class=\"notice ok\" role=\"note\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check-circle\">", Render(Notice.Ok("t.b")));
        Assert.Contains("class=\"notice warn\" role=\"note\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#alert\">", Render(Notice.Warn("t.b")));
        Assert.Contains("class=\"notice danger\" role=\"alert\">", Render(Notice.Danger(new Text("<b>x</b>"))));
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", Render(Notice.Danger(new Text("<b>x</b>"))));
    }

    [Fact]
    public void A_badge_is_a_span_with_the_kind_as_a_class()
    {
        Assert.Equal(" <span class=\"badge ok\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check-circle\"></use></svg>Beta</span> ", Render(Badge.Ok("t.b")));
        Assert.Equal(" <span class=\"badge no\">Beta</span> ", Render(Badge.Neutral("t.b")));
    }

    [Fact]
    public void An_empty_state_has_a_mark_a_title_a_text_and_the_first_step_as_a_link()
    {
        var html = Render(new EmptyState(Ic.Inbox, "t.b", "t.a", "/new?x=1&y=2", "t.label"));
        Assert.Equal("<div class=\"empty\"><div class=\"empty-mark\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#inbox\"></use></svg></div>"
            + "<h2 class=\"empty-title\">Beta</h2><p class=\"empty-text\">Alpha &lt;&amp;&gt;</p><a class=\"btn go\" href=\"/new?x=1&amp;y=2\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#plus\"></use></svg>Label</a></div>", html);
        Assert.DoesNotContain("<a ", Render(new EmptyState(Ic.Inbox, "t.b")));                 // no first step: no button
        Assert.Throws<ArgumentException>(() => Render(new EmptyState(Ic.Inbox, "t.b", null, "javascript:alert(1)", "t.label")));
    }

    [Fact]
    public void A_card_is_a_section_with_a_title()
    {
        Assert.Equal("<section class=\"card pad stack\"><h2 class=\"ct\">Beta</h2><p>x</p></section>", Render(new Card("t.b", new El(Tag.P, new Text("x")))));
        Assert.Equal("<section class=\"card flush\"><p>x</p></section>", Render(new Card(null, new El(Tag.P, new Text("x"))) { Flush = true }));
    }

    [Fact]
    public void A_capsule_and_tabs_are_plain_links_and_the_current_one_is_marked()
    {
        var items = new[] { new NavLink("/a?x=1&y=2", "t.a", Current: true), new NavLink("/b", "t.b", IconName: Ic.List) };
        Assert.Equal("<nav class=\"capsule swipe\" aria-label=\"Label\"><a class=\"capsule-item\" href=\"/a?x=1&amp;y=2\" aria-current=\"page\">Alpha &lt;&amp;&gt;</a>"
            + "<a class=\"capsule-item\" href=\"/b\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#list\"></use></svg>Beta</a><b-swipe></b-swipe></nav>", Render(new Capsule("t.label", items)));
        Assert.Equal("<nav class=\"tabbar swipe\" aria-label=\"Label\"><a class=\"tabbar-item\" href=\"/a?x=1&amp;y=2\" aria-current=\"page\"><span>Alpha &lt;&amp;&gt;</span></a>"
            + "<a class=\"tabbar-item\" href=\"/b\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#list\"></use></svg><span>Beta</span></a><b-swipe></b-swipe></nav>", Render(new Tabs("t.label", items)));
        Assert.StartsWith("<nav class=\"tabbar swipe s\"", Render(new Tabs("t.label", items) { Small = true }));
    }

    [Fact]
    public void An_action_bar_is_a_region_with_an_optional_text_and_icon_and_its_actions()
    {
        Assert.Equal("<div class=\"action-bar float-bar\" role=\"region\" aria-label=\"Actions\"><a class=\"btn go lg\" href=\"/new\">Beta</a></div>",
            Render(new ActionBar(null, null, new LinkButton("/new", "t.b", ButtonKind.Primary))));
        var html = Render(new ActionBar("t.a", Ic.Info, new LinkButton("/x", "t.b", ButtonKind.Quiet)));
        Assert.StartsWith("<div class=\"action-bar float-bar\" role=\"region\" aria-label=\"Alpha &lt;&amp;&gt;\"><svg class=\"icon\"", html);
        Assert.Contains("<span class=\"action-bar-text\">Alpha &lt;&amp;&gt;</span><a class=\"btn lg\" href=\"/x\">Beta</a></div>", html);
    }

    [Fact]
    public void A_foot_bar_has_a_spacer_the_first_action_first_the_text_between_and_is_no_action_bar_for_the_frame()
    {
        var back = new LinkButton("/back", "t.a", ButtonKind.Quiet); var next = new LinkButton("/next", "t.b", ButtonKind.Primary);
        Assert.Equal("<div class=\"foot-bar-space\" aria-hidden=\"true\"></div><div class=\"action-bar float-bar foot-bar\" role=\"region\" aria-label=\"Actions\"><a class=\"btn ghost\" href=\"/back\">Alpha &lt;&amp;&gt;</a><a class=\"btn go\" href=\"/next\">Beta</a></div>",
            Render(new FootBar(null, back, next)));
        Assert.Contains("href=\"/back\">Alpha &lt;&amp;&gt;</a><span class=\"action-bar-text\">Mitte</span><a class=\"btn go\" href=\"/next\">Beta</a></div>", Render(new FootBar(new Text("Mitte"), back, next)));
        // the frame (PageHost) collects only ActionBar into the top bar, so a FootBar stays where the page wrote it
        Assert.False((object)new FootBar(null, back) is ActionBar);
    }

    // ---- buttons ----

    [Fact]
    public void Buttons_and_link_buttons_have_the_kinds_of_0x_with_an_icon_and_an_icon_only_form_with_a_label_for_a_screen_reader()
    {
        string B(ButtonKind k) => Render(new Button("t.b", k));
        Assert.Equal("<button class=\"btn\" type=\"submit\">Beta</button>", B(ButtonKind.Tonal));
        Assert.Equal("<button class=\"btn go\" type=\"submit\">Beta</button>", B(ButtonKind.Primary));
        Assert.Equal("<button class=\"btn ghost\" type=\"submit\">Beta</button>", B(ButtonKind.Quiet));
        Assert.Equal("<button class=\"btn dgo\" type=\"submit\">Beta</button>", B(ButtonKind.Danger));
        Assert.Equal("<button class=\"btn ghost dgo\" type=\"submit\">Beta</button>", B(ButtonKind.QuietDanger));
        Assert.Equal("<button class=\"btn outline\" type=\"submit\">Beta</button>", B(ButtonKind.Outline));
        Assert.Equal("<button class=\"btn go\" type=\"submit\">Beta</button>", Render(Button.Primary("t.b")));          // the door's button
        Assert.Equal("<button class=\"btn\" type=\"submit\">Beta</button>", Render(Button.Tonal("t.b")));
        Assert.Equal("<button class=\"btn go wide lg\" type=\"submit\">Beta</button>", Render(new Button("t.b", ButtonKind.Primary) { Wide = true }));
        var withIcon = Render(new Button("t.b", ButtonKind.Danger) { IconName = Ic.Trash, FormId = "f1", Name = "go", Value = "1" });
        Assert.Equal("<button class=\"btn dgo\" type=\"submit\" form=\"f1\" name=\"go\" value=\"1\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#trash\"></use></svg>Beta</button>", withIcon);
        // a secondary button names an address of its own (formaction); the token is the form's; only a path of this server will do
        Assert.Equal("<button class=\"btn\" type=\"submit\" form=\"f1\" formaction=\"/items/new?more=1&amp;a=b\">Beta</button>", Render(new Button("t.b", ButtonKind.Tonal) { FormId = "f1", FormAction = "/items/new?more=1&a=b" }));
        Assert.Throws<ArgumentException>(() => Render(new Button("t.b", ButtonKind.Primary) { FormAction = "https://example.com/x" }));
        Assert.Throws<ArgumentException>(() => Render(new Button("t.b", ButtonKind.Primary) { FormAction = "//example.com/x" }));
        Assert.Throws<ArgumentException>(() => Render(new Button("t.b", ButtonKind.Primary) { FormAction = "javascript:alert(1)" }));
        // a link may open in a new tab; then it never hands the other page the window or the address, and an unsafe address is refused as ever
        Assert.Equal("<a class=\"btn ghost\" href=\"https://example.com/a?b=1&amp;c=2\" target=\"_blank\" rel=\"noopener noreferrer\">Beta</a>", Render(new LinkButton("https://example.com/a?b=1&c=2", "t.b") { NewTab = true }));
        Assert.DoesNotContain("target=", Render(new LinkButton("/x", "t.b")));
        Assert.Throws<ArgumentException>(() => Render(new LinkButton("javascript:alert(1)", "t.b") { NewTab = true }));
        var iconOnly = Render(new LinkButton("/x", "t.b", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true });
        Assert.Equal("<a class=\"btn ghost icon-only\" href=\"/x\" aria-label=\"Beta\" title=\"Beta\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#edit\"></use></svg></a>", iconOnly);
        Assert.Equal("<a class=\"btn go\" href=\"/x\">&lt;go&gt;</a>", Render(new LinkButton("/x", "t.go", primary: true), ("t.go", "<go>")));
        Assert.Equal("<a class=\"btn ghost\" href=\"/x\">Beta</a>", Render(new LinkButton("/x", "t.b")));
    }

    // ---- page head, dialog ----

    [Fact]
    public void The_foot_of_a_dialog_wraps_so_that_three_buttons_never_widen_a_phone()
    {
        var css = Repo.KitCss();
        Assert.Matches(@"(?m)^\.sheet-foot \{[^}]*grid-template-columns: repeat\(auto-fit", css);
    }

    [Fact]
    public void The_page_head_wraps_so_that_two_actions_leave_a_long_title_its_line()
    {
        var css = Repo.KitCss();
        var head = Regex.Match(css, @"^\.page-head \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("flex-wrap: wrap", head);
        Assert.Matches(@"(?m)^\.page-head-text \{[^}]*flex: 1 1 auto; min-width: 0;", css);                // the title may shrink to its own line, never to nothing beside the actions
        var actions = Regex.Match(css, @"^\.page-actions \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("flex-wrap: wrap", actions);
        Assert.DoesNotContain("flex: none", actions);                                                     // the actions no longer refuse to shrink or wrap: that crushed the title
        // the markup the rule styles: the title and the actions are two children of the head, in this order
        var html = Render(new PageHead(null, "A very long title that needs the line", null, null, null, [new LinkButton("/a", "t.a"), new LinkButton("/b", "t.b", true)]));
        Assert.Matches(@"^<div class=""page-head""><div class=""page-head-text"">.*</div><div class=""page-actions"">.*</div></div>$", html);
    }

    [Fact]
    public void The_page_head_has_a_way_back_one_title_a_second_line_and_the_main_action()
    {
        var head = Render(new PageHead(null, "A <title>", null, "second & line", "/back", [new LinkButton("/e", "t.b", ButtonKind.Primary)]));
        Assert.Equal("<div class=\"page-head\"><span class=\"page-back\"><a class=\"btn ghost icon-only\" href=\"/back\" aria-label=\"Back\" title=\"Back\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#left\"></use></svg></a></span>"
            + "<div class=\"page-head-text\"><h1 class=\"page-title\">A &lt;title&gt;</h1><p class=\"page-sub\">second &amp; line</p></div><div class=\"page-actions\"><a class=\"btn go\" href=\"/e\">Beta</a></div></div>", head);
        Assert.Equal("<div class=\"page-head\"><div class=\"page-head-text\"><h1 class=\"page-title\">Beta</h1></div></div>", Render(new PageHead("t.b", null, null, null, null, [])));
    }

    [Fact]
    public void A_dialog_page_has_the_head_body_and_foot_of_openDialog_with_the_actions_in_the_places_of_0x()
    {
        var html = Render(new DialogCard("t.a", "/back", [new El(Tag.P, new Text("body"))], [new LinkButton("/del", "t.b", ButtonKind.QuietDanger)], [new LinkButton("/back", "common.cancel", ButtonKind.Quiet), new Button("t.b", ButtonKind.Primary) { FormId = "f" }]));
        Assert.StartsWith("<dialog class=\"sheet as-page\" aria-labelledby=\"sheet-title\" open><div class=\"sheet-head\"><h1 class=\"sheet-title\" id=\"sheet-title\">Alpha &lt;&amp;&gt;</h1>"
            + "<a class=\"btn ghost icon-only\" href=\"/back\" aria-label=\"Close\" title=\"Close\">", html);
        Assert.Contains("<div class=\"sheet-body\"><p>body</p></div><div class=\"sheet-foot\"><div class=\"sheet-foot-start\"><a class=\"btn ghost dgo\" href=\"/del\">Beta</a></div>"
            + "<div class=\"sheet-foot-end\"><a class=\"btn\" href=\"/back\">Cancel</a><button class=\"btn go\" type=\"submit\" form=\"f\">Beta</button></div></div><i class=\"sheet-end\" hidden></i></dialog>", html);       // the mark that the whole card was read comes last (decision 722)
        Assert.DoesNotContain("sheet-foot-start", Render(new DialogCard("t.a", "/back", [], [], [])));
        Assert.Contains("sheet as-page size-s", Render(new DialogCard("t.a", "/back", [], [], [], 's')));
    }

    [Fact]
    public void A_confirmation_names_the_action_encodes_the_word_of_the_page_and_cancel_is_a_link_back()
    {
        var html = Render(new Confirm("t.a", "t.q", "name", "<Tom> & Jerry", "t.b", "/items/1/delete", "/items/1"));
        Assert.Contains("<p class=\"muted\">Delete &lt;Tom&gt; &amp; Jerry?</p>", html);
        Assert.Contains("<form method=\"post\" action=\"/items/1/delete\" id=\"confirm-form\">", html.Replace("<form id=\"confirm-form\" method=\"post\" action=\"/items/1/delete\">", "<form method=\"post\" action=\"/items/1/delete\" id=\"confirm-form\">"));
        Assert.Matches("<a class=\"btn\" href=\"/items/1\"><svg class=\"icon\"[^>]*><use [^>]*#x\"></use></svg>Cancel</a><button class=\"btn dgo solid\" type=\"submit\" form=\"confirm-form\">", html);      // the cross at the start of Cancel (KIT-03)
        Assert.Contains("sheet as-page size-s", html);
    }

    [Fact]
    public void The_hint_after_an_action_is_a_status_region_and_an_unknown_key_writes_nothing()
    {
        Assert.Equal("<div class=\"toasts\" role=\"region\" aria-live=\"polite\" aria-label=\"Messages\"><div class=\"toast ok hint\" role=\"status\"><span class=\"toast-text\">Beta</span></div></div>", Render(new Hint("t.b")));
        Assert.Equal("", Render(new Hint("no.such.key")));
        Assert.Equal("", Render(new Hint(null)));
    }

    // ---- form controls ----

    private static FormState Errors(params (string, string)[] errors) =>
        new(new FormData(new FormCollection(new Dictionary<string, StringValues>())), errors.ToDictionary(e => e.Item1, e => e.Item2));

    [Fact]
    public void A_control_has_its_label_above_a_hint_line_and_the_error_in_words_and_only_the_first_wrong_control_takes_the_focus()
    {
        var state = Errors(("a", "required"), ("b", "something_new"));
        var html = Render((ref Html h) =>
        {
            new FormControl("a", "t.label", state).Hint("t.hint").Write(ref h);
            new FormControl("b", "t.label", state, ControlKind.Number).Write(ref h);
            new FormControl("c", "t.label", state, ControlKind.Date).Range("2026-01-01", "2026-12-31").Write(ref h);
        });
        Assert.Contains("<div class=\"field invalid\"><label for=\"f-a\">Label</label><input class=\"input\" id=\"f-a\" name=\"a\" type=\"text\" value=\"\" autofocus aria-invalid=\"true\" aria-describedby=\"f-a-hint f-a-error\">"
            + "<p class=\"field-hint\" id=\"f-a-hint\">A hint</p><p class=\"field-error\" id=\"f-a-error\">", html);
        Assert.Contains("<span>Please fill this in.</span></p></div>", html);
        Assert.Contains("<input class=\"input\" id=\"f-b\" name=\"b\" type=\"number\" value=\"\" aria-invalid=\"true\" aria-describedby=\"f-b-error\">", html);   // no second autofocus
        Assert.Contains("<span>Not valid.</span>", html);                                                                                                 // a code without a text says "not valid"
        Assert.Contains("<input class=\"input\" id=\"f-c\" name=\"c\" type=\"date\" value=\"\" min=\"2026-01-01\" max=\"2026-12-31\">", html);
        Assert.Single(Regex.Matches(html, "autofocus"));
        Assert.Contains("<div class=\"field\"><label for=\"f-c\">", html);
        // password and search kinds, a placeholder that is no label
        Assert.Contains("type=\"password\"", Render(new FormControl("p", "t.label", FormState.Empty, ControlKind.Password)));
        var search = Render(new FormControl("q", "t.label", FormState.Empty, ControlKind.Search, start: "a\"b").LabelHidden("t.hint"));
        Assert.Contains("<label class=\"sr-only\" for=\"f-q\">Label</label><div class=\"search\"><svg class=\"icon\"", search);
        Assert.Contains("type=\"search\" value=\"a&quot;b\" placeholder=\"A hint\"></div>", search);
    }

    [Fact]
    public void A_code_control_is_a_fixed_width_textarea_with_the_helpers_of_the_browser_off_and_multiline_is_unchanged()
    {
        // decision 840
        var code = Render(new FormControl("c", "t.label", FormState.Empty, ControlKind.Code, start: "a < b"));
        Assert.Contains("<textarea class=\"textarea mono\" id=\"f-c\" name=\"c\" rows=\"8\"", code);
        foreach (var a in new[] { "autocapitalize=\"off\"", "spellcheck=\"false\"", "autocorrect=\"off\"", "autocomplete=\"off\"", "wrap=\"off\"" }) Assert.Contains(a, code);
        Assert.Contains("a &lt; b</textarea>", code);
        Assert.Equal(8, (int)ControlKind.Code);
        var multi = Render(new FormControl("m", "t.label", FormState.Empty, ControlKind.Multiline));
        Assert.Contains("<textarea class=\"textarea\" id=\"f-m\" name=\"m\" rows=\"4\"", multi);
        foreach (var a in new[] { "mono", "spellcheck", "autocorrect", "wrap=", "autocomplete", "autocapitalize" }) Assert.DoesNotContain(a, multi);
        // an own autocomplete and Raw are not written twice
        var own = Render(new FormControl("c", "t.label", FormState.Empty, ControlKind.Code).Hints("on").Raw());
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(own, "spellcheck="));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(own, "autocomplete="));
    }

    [Fact]
    public void A_hint_may_take_words_and_numbers_that_the_writer_encodes_and_a_hint_without_them_stays_as_it_was()
    {
        var html = Render((ref Html h) =>
        {
            new FormControl("a", "t.label", FormState.Empty).Hint("t.limit", ("n", 80)).Write(ref h);
            new FormControl("d", "t.label", FormState.Empty).Hint("t.limit", ("n", "8<0>")).Write(ref h);
            new FormSelect("b", "t.label", FormState.Empty, [new("x", "t.a")]).Hint("t.limit", ("n", "\"5\"")).Write(ref h);
            new FormControl("c", "t.label", FormState.Empty).Hint("t.hint").Write(ref h);
        }, ("t.limit", "At most {n} characters"));
        Assert.Contains("<p class=\"field-hint\" id=\"f-a-hint\">At most 80 characters</p>", html);
        Assert.Contains("id=\"f-d-hint\">At most 8&lt;0&gt; characters</p>", html);
        Assert.Contains("<p class=\"field-hint\" id=\"f-b-hint\">At most &quot;5&quot; characters</p>", html);
        Assert.Contains("<p class=\"field-hint\" id=\"f-c-hint\">A hint</p>", html);
    }

    [Fact]
    public void A_select_writes_sub_badge_and_group_as_data_and_optgroup_encoded()
    {
        var html = Render(new FormSelect("p", "t.label", FormState.Empty,
        [
            new("a", "t.a", Sub: "x <b> \"q\"", Badge: "n&w", Group: "G <1>"),
            new("b", "t.b", Group: "G <1>"),
            new("c", "t.b", Group: "H"),
            new("d", "t.b"),
        ]));
        Assert.Contains("<optgroup label=\"G &lt;1&gt;\"><option value=\"a\" data-sub=\"x &lt;b&gt; &quot;q&quot;\" data-badge=\"n&amp;w\">Alpha &lt;&amp;&gt;</option><option value=\"b\">Beta</option></optgroup><optgroup label=\"H\"><option value=\"c\">Beta</option></optgroup><option value=\"d\">Beta</option></select>", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Fact]
    public void A_select_a_check_box_a_switch_and_a_segmented_choice_are_real_controls_in_the_markup_of_0x()
    {
        var select = Render(new FormSelect("lang", "t.label", FormState.Empty, [new("de", "t.a"), new("en", "t.b")], "en"));
        Assert.Equal("<div class=\"field\"><label for=\"f-lang\">Label</label><select class=\"select\" id=\"f-lang\" name=\"lang\"><option value=\"de\">Alpha &lt;&amp;&gt;</option><option value=\"en\" selected>Beta</option></select></div>", select);
        Assert.Contains("<div class=\"field invalid\">", Render(new FormSelect("lang", "t.label", Errors(("lang", "invalid")), [new("de", "t.a")])));

        Assert.Equal("<div class=\"field\"><label class=\"check\"><input type=\"checkbox\" name=\"done\" value=\"1\" checked><span>Label</span></label></div>", Render(new FormCheck("done", "t.label", FormState.Empty, true)));
        Assert.DoesNotContain("checked", Render(new FormCheck("done", "t.label", FormState.Empty)));
        // after a failed post the box shows what was entered, not its start
        var entered = new FormState(new FormData(new FormCollection(new Dictionary<string, StringValues> { ["done"] = "" })), new Dictionary<string, string>());
        Assert.DoesNotContain("checked", Render(new FormCheck("done", "t.label", entered, true)));

        Assert.Equal("<label class=\"switch reverse\"><input type=\"checkbox\" role=\"switch\" name=\"s\" value=\"1\" checked><span class=\"sw\"></span><span class=\"switch-text\"><span>Label</span><span class=\"field-hint\">A hint</span></span></label>",
            Render(new FormSwitch("s", "t.label", FormState.Empty, true, "t.hint")));

        var seg = Render(new FormSegmented("scheme", "t.label", FormState.Empty, [new("auto", "t.a", Ic.Monitor), new("dark", "t.b")], "dark"));
        Assert.StartsWith("<div class=\"field\"><span class=\"field-label\">Label</span><div class=\"mini\" role=\"radiogroup\" aria-label=\"Label\"><span class=\"thumb\" aria-hidden=\"true\"></span><label><input type=\"radio\" name=\"scheme\" value=\"auto\"><span><svg class=\"icon\"", seg);
        Assert.Contains("<label><input type=\"radio\" name=\"scheme\" value=\"dark\" checked><span>Beta</span></label></div></div>", seg);
    }

    [Fact]
    public void The_colour_choice_has_the_app_colour_the_presets_and_a_free_colour_and_reads_the_answer_without_script()
    {
        var plain = Render(new ColorChoice("t.label", "t.hint", FormState.Empty, ""));
        Assert.Contains("<label class=\"swatch-pick\" title=\"App colour\"><input type=\"radio\" name=\"accent\" value=\"\" aria-label=\"App colour\" checked><span class=\"swatch-dot app\"></span></label>", plain);
        Assert.Contains("<label class=\"swatch-pick\" title=\"#1e6fd9\"><input type=\"radio\" name=\"accent\" value=\"#1e6fd9\" aria-label=\"#1e6fd9\"><span class=\"swatch-dot sw-1e6fd9\"></span></label>", plain);
        Assert.Contains("<input type=\"color\" name=\"accent_custom\" value=\"#888888\" aria-label=\"Own colour\">", plain);
        Assert.Contains("<input type=\"hidden\" name=\"accent_custom_was\" value=\"#888888\">", plain);
        var preset = Render(new ColorChoice("t.label", "t.hint", FormState.Empty, "#2e7d32"));
        Assert.Contains("value=\"#2e7d32\" aria-label=\"#2e7d32\" checked>", preset);
        var own = Render(new ColorChoice("t.label", "t.hint", FormState.Empty, "#aa11bb"));
        Assert.Contains("<label class=\"swatch-pick on\" title=\"Own colour\"><input type=\"color\" name=\"accent_custom\" value=\"#aa11bb\"", own);
        Assert.Contains("class=\"swatch-dot free chosen\"", own);
        Assert.DoesNotContain(" checked", own.Replace("#aa11bb", ""));                           // no radio is marked: the free swatch is

        FormData Form(string chosen, string custom, string was) => new(new FormCollection(new Dictionary<string, StringValues> { ["accent"] = chosen, ["accent_custom"] = custom, ["accent_custom_was"] = was }));
        Assert.Equal("", ColorChoice.Read(Form("", "#888888", "#888888")));
        Assert.Equal("#1e6fd9", ColorChoice.Read(Form("#1E6FD9", "#888888", "#888888")));
        Assert.Equal("#aa11bb", ColorChoice.Read(Form("#1e6fd9", "#AA11BB", "#888888")));      // the free colour was changed: it wins
        Assert.Equal("#1e6fd9", ColorChoice.Read(Form("#1e6fd9", "#aa11bb", "#aa11bb")));      // not changed: the radio decides
        Assert.Null(ColorChoice.Read(Form("javascript:alert(1)", "#888888", "#888888")));
        Assert.Null(ColorChoice.Read(Form("", "#12345", "#888888")));
    }

    [Fact]
    public void A_form_posts_with_the_token_and_a_form_that_asks_has_none_and_the_value_of_a_hidden_field_is_encoded()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, T(), "tok<en>");
        new Form("/x", new HiddenField("next", "/a?b=1&c=\"2\"")) { Id = "f1", Layout = "" }.Write(ref h);
        Assert.Equal("<form id=\"f1\" method=\"post\" action=\"/x\"><input type=\"hidden\" name=\"_token\" value=\"tok&lt;en&gt;\"><input type=\"hidden\" name=\"_form\" value=\"f1\"><input type=\"hidden\" name=\"next\" value=\"/a?b=1&amp;c=&quot;2&quot;\"></form>", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
        var asks = new System.Buffers.ArrayBufferWriter<byte>();
        var h2 = new Html(asks, T(), "tok");
        new Form("/", new FormControl("q", "t.label", FormState.Empty)) { Get = true, Layout = "" }.Write(ref h2);
        Assert.StartsWith("<form method=\"get\" action=\"/\"><div class=\"field\">", System.Text.Encoding.UTF8.GetString(asks.WrittenSpan));
        Assert.DoesNotContain("_token", System.Text.Encoding.UTF8.GetString(asks.WrittenSpan));
    }

    // ---- table ----

    private sealed record Row(Guid Id, string Name, int N, bool Done);

    private static readonly Column<Row>[] Columns =
    [
        new("t.a", static (ref Html h, Row r) => h.Text(r.Name)) { Link = static (ref Html h, Row r) => h.SetUrl(Attr.Href, "/items/", r.Id) },
        new("t.b", static (ref Html h, Row r) => Badge.Write(ref h, "t.b", r.Done ? "ok" : "")),
        new("t.label", static (ref Html h, Row r) => h.Number(r.N)) { From = ColumnFrom.L, End = true },
        new("t.hint", static (ref Html h, Row r) => h.Text("x")) { PhoneHide = true, From = ColumnFrom.Xl },
    ];

    [Fact]
    public void A_table_has_the_markup_of_table_of_0x_a_linked_title_a_second_line_columns_from_a_width_and_an_action_cell()
    {
        var id = Guid.Parse("01930000-0000-7000-8000-000000000001");
        var table = new Table<Row>([new Row(id, "<Row> & one", 7, true)], Columns, "t.empty")
        {
            LabelKey = "t.label",
            Actions = static (ref Html h, Row r) =>
            {
                RowAction.Post(ref h, "/items/", r.Id, "/done", "t.b", Ic.Check, RowKind.Main, "done", "1", "/?q=\"x\"");
                RowAction.Link(ref h, "/items/", r.Id, "/edit", "t.a", Ic.Edit);
            },
        };
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, T(), "TOK");
        table.Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.StartsWith("<b-table class=\"panel table-panel rowlink\"><div class=\"table-wrap\"><table class=\"table rich\" aria-label=\"Label\"><thead><tr>"
            + "<th class=\"c-title\" scope=\"col\">Alpha &lt;&amp;&gt;</th><th scope=\"col\">Beta</th><th class=\"r t-from-l\" scope=\"col\">Label</th><th class=\"m-hide t-from-xl\" scope=\"col\">A hint</th><th class=\"c-act\" scope=\"col\"><span class=\"sr-only\">Actions</span></th></tr></thead><tbody>", html);
        // the title: a link to the row's page; the other columns hidden on a two-line row and written again in its second line (not the one that hides on a phone)
        Assert.Contains($"<tr class=\"t-row\"><td class=\"c-title\"><div class=\"t-name\"><span class=\"t-text\"><a href=\"/items/{id}\">&lt;Row&gt; &amp; one</a></span></div>"
            + "<div class=\"t-sub-m\"><span> <span class=\"badge ok\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check-circle\"></use></svg>Beta</span> </span><span>7</span></div></td>", html);
        Assert.Contains("<td class=\"c-col m-hide\"> <span class=\"badge ok\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#check-circle\"></use></svg>Beta</span> </td><td class=\"c-col r m-hide t-from-l\">7</td><td class=\"c-col m-hide t-from-xl\">x</td>", html);
        // the row buttons: a small form that posts (token, where to return) and a quiet icon button that links
        Assert.Contains($"<td class=\"c-act\"><div class=\"t-acts\"><form method=\"post\" action=\"/items/{id}/done\"><input type=\"hidden\" name=\"_token\" value=\"TOK\"><input type=\"hidden\" name=\"next\" value=\"/?q=&quot;x&quot;\">"
            + "<button class=\"row-tick\" type=\"submit\" name=\"done\" value=\"1\" aria-label=\"", html);
        Assert.DoesNotContain("btn-text", html);                                                    // the tick is the round tick of the row (a part of its own): its name is the label for a screen reader, no text beside it
        Assert.Contains($"<a class=\"btn tbl quiet icon-only\" href=\"/items/{id}/edit\" aria-label=\"Alpha &lt;&amp;&gt;\" title=\"Alpha &lt;&amp;&gt;\">", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain(" style=", html);
    }

    [Fact]
    public void A_row_gap_keeps_the_place_of_a_missing_action_and_a_menu_without_button_writes_no_more_span()
    {
        var id = Guid.Parse("01930000-0000-7000-8000-000000000001");
        string Write(bool button)
        {
            var table = new Table<Row>([new Row(id, "one", 7, true)], Columns, "t.empty")
            {
                LabelKey = "t.label",
                Actions = static (ref Html h, Row r) => { RowAction.Gap(ref h); RowAction.Link(ref h, "/items/", r.Id, "/edit", "t.a", Ic.Edit); },
                RowMenu = new TableMenu<Row>(static r => r.Id, MenuItem.Link("common.edit", "/items/" + TableMenu<Row>.IdMark, Ic.Edit)) { Button = button },
            };
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();
            var h = new Html(buffer, T(("table.row_menu", "Row menu"), ("common.edit", "Edit")), "TOK");
            table.Write(ref h);
            return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        var with = Write(true);
        Assert.Contains("<div class=\"t-acts\"><span class=\"t-gap\" aria-hidden=\"true\"></span><a class=\"btn tbl quiet icon-only\"", with);
        Assert.Contains("<span class=\"t-more\"></span>", with);
        var without = Write(false);
        Assert.DoesNotContain("t-more", without);
        Assert.Contains("<template class=\"t-menu\">", without);                  // the menu is still there for the right click
    }

    [Fact]
    public void A_column_with_OwnLine_stands_in_a_block_of_its_own_in_the_second_line_and_the_others_keep_theirs()
    {
        Column<Row>[] columns =
        [
            new("t.a", static (ref Html h, Row r) => h.Text(r.Name)),
            new("t.b", static (ref Html h, Row r) => h.Text("before")),
            new("t.label", static (ref Html h, Row r) => { h.Open(Tag.Span); h.Text("one"); h.Close(Tag.Span); h.Open(Tag.Span); h.Text("two"); h.Close(Tag.Span); }) { OwnLine = true },
            new("t.hint", static (ref Html h, Row r) => h.Text("after")),
        ];
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, T(), "TOK");
        new Table<Row>([new Row(Guid.NewGuid(), "Alpha", 1, false)], columns, "t.empty") { LabelKey = "t.label" }.Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        // the title, then: the block of the columns before it, the block of its own, the block of the columns after it
        Assert.Contains("<div class=\"t-sub-m\"><span>before</span></div><div class=\"t-sub-m t-own\"><span><span>one</span><span>two</span></span></div><div class=\"t-sub-m\"><span>after</span></div>", html);
        // without the property nothing changes: one block for all
        var plain = new System.Buffers.ArrayBufferWriter<byte>();
        var h2 = new Html(plain, T(), "TOK");
        new Table<Row>([new Row(Guid.NewGuid(), "Alpha", 1, false)], [columns[0], columns[1], columns[3]], "t.empty") { LabelKey = "t.label" }.Write(ref h2);
        Assert.Contains("<div class=\"t-sub-m\"><span>before</span><span>after</span></div>", System.Text.Encoding.UTF8.GetString(plain.WrittenSpan));
    }

    [Fact]
    public void A_table_without_rows_is_its_empty_state_and_the_pager_is_a_link_only_when_there_is_more()
    {
        var plain = Render(new Table<Row>([], Columns, "t.empty"));      // no words of its own: the one EmptyState with the table's sentence as its title (decision 810)
        Assert.StartsWith("<div class=\"empty\"><div class=\"empty-mark\">", plain);
        Assert.Contains("<h2 class=\"empty-title\">Nothing</h2>", plain);
        var state = Render(new Table<Row>([], Columns, "t.empty") { Empty = new EmptyState(Ic.Search, "t.b") });
        Assert.StartsWith("<div class=\"empty\"><div class=\"empty-mark\">", state);
        Assert.DoesNotContain("<table", state);
        Assert.Equal("<div class=\"pager\"><a class=\"btn ghost wide\" href=\"?after=abc_-&amp;q=x\" rel=\"next\">Next</a></div>", Render(new Pager("?after=abc_-&q=x")));
        Assert.Equal("", Render(new Pager(null)));
    }

    // ---- the keys of the texts ----

    [Fact]
    public void German_and_english_have_the_same_keys_in_every_module_of_1_0_and_every_key_a_component_or_page_names_exists()
    {
        var all = Texts.Load(typeof(Page).Assembly, typeof(Base.Web.BaseApp).Assembly, typeof(StartApp.StartAppHost).Assembly);     // fails by itself when a module differs between languages or a key is twice
        Assert.Equal(all["de"].Keys.Order().ToArray(), all["en"].Keys.Order().ToArray());
        var keys = all["en"].Keys.ToHashSet();
        // every text key written in the code of the components, the shell, the pages of the base and the start app exists
        var named = new HashSet<string>();
        foreach (var dir in new[] { "src/Base.Ui", "src/Base.Web/Door", "samples/StartApp" })
            foreach (var file in Directory.EnumerateFiles(Repo.Path_(dir.Split('/')), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
                foreach (Match m in KeyLiteral().Matches(File.ReadAllText(file))) named.Add(m.Groups[1].Value);
        named.ExceptWith(["items.read", "items.write"]);                                         // the permissions of the start app look like keys
        var missing = named.Where(k => !keys.Contains(k) && !keys.Contains(k + ".title")).Order().ToArray();
        Assert.True(missing.Length == 0, "text keys named in the code without a text: " + string.Join(", ", missing));
    }

    [GeneratedRegex("\"((?:items|common|shell|settings|lang|toast|bar|table|color|hint|nav|about|error)\\.[a-z0-9_.]+)\"")]
    private static partial Regex KeyLiteral();
}
