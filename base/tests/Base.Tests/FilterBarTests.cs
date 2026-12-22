using Base.Ui;

namespace Base.Tests;

/// <summary>The filter bar: every link keeps the other parts of the address, each kind of filter writes its control and its address, and the start app's list answers each filter.</summary>
public class FilterBarTests
{
    private static TextSet Texts => HtmlWriterTests.Texts(("s", "Search"), ("datepicker.any", "any"), ("f.state", "State"), ("f.open", "Open"), ("f.all", "All"), ("f.due", "Due"), ("f.only", "Only due"), ("f.cr", "Created"), ("f.wk", "This week"),
        ("filterbar.title", "Filter"), ("filterbar.apply", "Apply"), ("filterbar.clear", "Clear {name}"), ("filterbar.from", "From {v}"), ("filterbar.until", "Until {v}"), ("filterbar.range_from", "From"), ("filterbar.range_to", "To"),
        ("toolbar.active", "Active"), ("toolbar.remove", "Remove {name}"), ("common.search", "Search"), ("common.close", "Close"), ("common.back", "Back"), ("dropdown.search", "Search"), ("dropdown.nothing", "Nothing"), ("dropdown.any", "any"), ("dropdown.chosen", "{n} chosen"), ("datepicker.prev", "Previous month"), ("datepicker.next", "Next month"), ("datepicker.clear", "Clear"), ("datepicker.empty", "Choose a date"), ("c.name", "Name"), ("t.empty", "Nothing yet"), ("table.resize", "Resize"), ("table.no_matches", "No matches"), ("table.reset_filters", "Reset filters"));

    private static string Render(IComponent c)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, Texts, "form-token");
        c.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static FilterItem[] Filters(string state = "all", string from = "", string to = "", bool only = false, bool week = false) =>
    [
        FilterItem.Select("state", "f.state", [new("all", "f.all"), new("open", "f.open")], state, "all"),
        FilterItem.Range("due_from", "due_to", "f.due", from, to),
        FilterItem.Toggle("due", "f.only", only),
        FilterItem.Multi("created", "f.cr", [new("week", "f.wk", week)]),
    ];

    private static FilterBar Bar(FilterItem[] filters, string q = "") =>
        new("s", "/", filters) { SearchValue = q, Keep = [("sort", "title"), ("dir", "asc")] };

    private sealed record Row(string Name);

    private static readonly Column<Row>[] NameColumn = [new("c.name", static (ref Html h, Row r) => h.Text(r.Name))];

    [Fact]
    public void A_filter_that_finds_nothing_keeps_the_strip_and_the_header_and_offers_the_way_back_in_the_body()
    {
        var html = Render(new Table<Row>([], NameColumn, "t.empty") { Explorer = true, Head = Bar(Filters(state: "open"), q: "zz") });
        Assert.Contains("class=\"fbar\"", html);                         // the strip stays
        Assert.Contains("<th", html);                                    // the header stays
        Assert.Contains("No matches", html);
        Assert.Contains("class=\"btn go\" href=\"/?sort=title&amp;dir=asc\"", html);      // the address without search and filters, the sort kept
        Assert.Contains("Reset filters", html);
        Assert.DoesNotContain("Nothing yet", html);
        Assert.True(html.IndexOf("fbar", StringComparison.Ordinal) < html.IndexOf("<th", StringComparison.Ordinal) && html.IndexOf("<th", StringComparison.Ordinal) < html.IndexOf("No matches", StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "Reset filters"));   // the words and the button only in the body; the strip has no reset
        var strip = html[..html.IndexOf("<table", StringComparison.Ordinal)];
        Assert.DoesNotContain("Reset filters", strip);
    }

    [Fact]
    public void A_list_that_is_empty_with_no_filter_keeps_its_empty_state()
    {
        var html = Render(new Table<Row>([], NameColumn, "t.empty") { Explorer = true, Head = Bar(Filters()) });
        Assert.Contains("Nothing yet", html);
        Assert.DoesNotContain("No matches", html);
        Assert.DoesNotContain("<th", html);
    }

    [Fact]
    public void There_is_one_look_and_the_search_is_written_inside_the_row_before_the_filters()
    {
        var html = Render(Bar(Filters(), q: "abc"));
        Assert.Contains("class=\"fbar\"", html);
        Assert.DoesNotContain("fb-1", html);
        Assert.DoesNotContain("fb-2", html);
        Assert.DoesNotContain("fb-3", html);
        Assert.DoesNotContain("fb-top", html);
        var row = html.IndexOf("class=\"fb-row\"", StringComparison.Ordinal);
        var search = html.IndexOf("type=\"search\"", StringComparison.Ordinal);
        var first = html.IndexOf("id=\"fb-state\"", StringComparison.Ordinal);
        var apply = html.IndexOf("class=\"fb-actions\"", row, StringComparison.Ordinal);
        Assert.True(row >= 0 && row < search && search < first && first < apply, "the row holds the search, then the filters, then the actions");
        Assert.Contains("class=\"fb-search\"", html);
    }

    [Fact]
    public void The_strip_says_what_each_control_is_inside_and_the_sheet_keeps_its_labels_above()
    {
        var html = Render(Bar(Filters()));
        var strip = html[..html.IndexOf("filter-sheet", html.IndexOf("class=\"fb-chips\"", StringComparison.Ordinal), StringComparison.Ordinal)];
        Assert.DoesNotContain("field-label", strip);                      // no label text above the search
        Assert.Contains("class=\"in-label\"", strip);                     // the real label stays for a screen reader
        Assert.Contains("data-prefix=", strip);                           // the field writes the name before its value
        var sheet = html[strip.Length..];
        Assert.DoesNotContain("in-label", sheet);
        Assert.DoesNotContain("data-prefix", sheet);
    }

    [Fact]
    public void The_bar_is_a_get_form_with_an_apply_button_for_no_script_for_no_script()
    {
        var html = Render(Bar(Filters()));
        Assert.Contains("method=\"get\"", html);
        Assert.Contains("type=\"submit\"", html);      // without script the form still has its button
    }

    [Fact]
    public void An_active_control_has_its_own_x_and_the_tick_box_and_a_bar_without_filters_have_none()
    {
        Assert.DoesNotContain("fb-reset", Render(Bar(Filters(state: "open"))));
        Assert.DoesNotContain("Reset filters", Render(Bar(Filters(state: "open"))));
        Assert.DoesNotContain("fb-x", Render(Bar(Filters())));
        Assert.DoesNotContain("fb-x", Render(Bar(Filters(only: true))));     // the tick box has no x
        Assert.Contains("aria-label=\"Clear State\"", Render(Bar(Filters(state: "open"))));
        Assert.Contains("aria-label=\"Clear Due\"", Render(Bar(Filters(from: "2026-12-01"))));
        Assert.Contains("class=\"fb-x\" href=\"/?sort=title&amp;dir=asc&amp;state=all\"", Render(Bar(Filters(), q: "x")));     // the search's x: the address without the search
    }

    [Fact]
    public void An_active_filter_shows_its_value_and_an_x_that_drops_only_it_and_keeps_the_rest()
    {
        var html = Render(Bar(Filters(state: "open", from: "2026-12-01", only: true), q: "a b"));
        Assert.Contains("State: Open", html);
        Assert.Contains("Due: From 2026-12-01", html);
        // the x of the state filter: the address without it (the neutral value is written), the search, the sort and the other filters stay
        Assert.Contains("href=\"/?sort=title&amp;dir=asc&amp;q=a%20b&amp;state=all&amp;due_from=2026-12-01&amp;due=1\"", html);
    }

    [Fact]
    public void Every_kind_of_filter_writes_its_control_and_its_pairs_in_the_address()
    {
        var html = Render(Bar(Filters()));
        Assert.Contains("<select class=\"select\" id=\"fb-state\" name=\"state\"", html);
        Assert.Contains("name=\"due_from\"", html);
        Assert.Contains("name=\"due_to\"", html);
        Assert.Contains("type=\"date\"", html);
        Assert.Contains("name=\"due\" value=\"1\"", html);
        Assert.Contains("<select class=\"select\" id=\"fb-created\" name=\"created\" multiple", html);
        Assert.Contains("<option value=\"week\">This week</option>", html);
        Assert.Contains("method=\"get\"", html);
        var chosen = Render(Bar(Filters(week: true, to: "2026-12-31")));
        Assert.Contains("Due: Until 2026-12-31", chosen);
        Assert.Contains("Created: This week", chosen);
    }

    [Fact]
    public void Created_is_one_multi_select_dropdown_that_posts_the_same_name_once_per_tick()
    {
        var two = FilterItem.Multi("created", "f.cr", [new("week", "f.wk", true), new("month", "f.wk", true), new("older", "f.wk", false)]);
        var html = Render(Bar([two]));
        Assert.Contains("<b-dropdown class=\"dd\"", html);
        Assert.Contains("data-any=\"any\"", html);
        Assert.Contains("data-chosen=\"{n} chosen\"", html);
        Assert.Contains("name=\"created\" multiple", html);
        Assert.Contains("<option value=\"week\" selected>", html);
        Assert.Contains("<option value=\"month\" selected>", html);
        Assert.DoesNotContain("<option value=\"older\" selected>", html);
        Assert.DoesNotContain("type=\"checkbox\" name=\"created\"", html);
        Assert.True(two.Active);
    }

    private static Choice[] Many(int n) => [.. Enumerable.Range(1, n).Select(i => new Choice("v" + i, "f.wk", Text: "Option " + i))];

    [Fact]
    public void A_select_filter_can_be_several_choices_chosen_ones_first_and_works_as_a_plain_multiple_select_without_script()
    {
        var item = FilterItem.Multi("state", "f.state", [new("open", "f.open"), new("done", "f.all"), new("late", "f.wk")], ["done", "late"]);
        Assert.True(item.Active);
        var html = Render(Bar([item]));
        var select = html[html.IndexOf("<select", StringComparison.Ordinal)..html.IndexOf("</select>", StringComparison.Ordinal)];
        Assert.Contains("name=\"state\" multiple", select);                       // the native select multiple is the value of the form: one pair per chosen value in the address
        Assert.True(select.IndexOf("value=\"done\" selected", StringComparison.Ordinal) < select.IndexOf("value=\"late\" selected", StringComparison.Ordinal));
        Assert.True(select.IndexOf("value=\"late\" selected", StringComparison.Ordinal) < select.IndexOf("value=\"open\"", StringComparison.Ordinal), "the chosen options stand first");
        Assert.Contains("State: All, This week", html);                              // the strip says what is chosen
        Assert.Contains("href=\"/?sort=title&amp;dir=asc\"", html);                  // its x is the address without it
        Assert.Contains("href=\"/?state=done&amp;state=late\"", Render(new FilterBar("s", "/", [item, FilterItem.Range("due_from", "due_to", "f.due", "2026-12-01", "")])));   // the other filters' links repeat the parameter
    }

    [Fact]
    public void A_list_of_several_choices_has_a_search_field_from_eight_options_on()
    {
        Assert.DoesNotContain("data-search ", Render(Bar([FilterItem.Multi("s", "f.state", Many(7), [])])));
        Assert.Contains("data-search ", Render(Bar([FilterItem.Multi("s", "f.state", Many(8), [])])));
    }

    [Fact]
    public void The_opened_list_is_a_popover_written_inside_the_dialog_the_field_stands_in()
    {
        var script = File.ReadAllText(Repo.Path_(["src", "Base.Ui", "Components", "Dropdown", "Dropdown.js"]));
        Assert.Contains("this.closest('dialog') || document.body", script);       // a modal dialog makes the rest of the page inert and covers it: the list must stand in it
        Assert.Contains("showPopover", script);                                    // the top layer: nothing cuts it
        Assert.Contains("class: 'dd-input'", script);                              // the search field is no bare input, so the page's field look does not draw a second ring in it
    }

    [Fact]
    public void The_row_has_the_phone_modes_button_with_the_count_and_a_sheet_and_no_pills_or_panel()
    {
        var html = Render(Bar(Filters(only: true, week: true)));
        Assert.Contains("fb-open", html);
        Assert.Contains("href=\"#filter-sheet\"", html);
        Assert.Contains("class=\"list-bar-count\">2<", html);
        Assert.Contains("class=\"fb-row\"", html);
        Assert.Contains("id=\"fbs-state\"", html);                  // the same controls stand in the sheet
        Assert.DoesNotContain("fb-pill", html);
        Assert.DoesNotContain("side-panel", html);
        Assert.DoesNotContain("panel=filter", html);
        Assert.DoesNotContain("fb-open-side", html);
    }

    [Fact]
    public void The_due_range_is_one_label_above_ONE_range_field_with_the_two_ISO_names()
    {
        var html = Render(Bar(Filters(from: "2026-12-01")));
        var at = html.IndexOf("<b-date class=\"bd\" data-icons", StringComparison.Ordinal);
        var range = html[(at - 120)..html.IndexOf("</b-date>", at, StringComparison.Ordinal)];
        Assert.Contains("data-range", range);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(range, "<label"));          // one visible label for the whole field
        Assert.Contains("name=\"due_from\"", range);
        Assert.Contains("name=\"due_to\"", range);
        Assert.Contains("value=\"2026-12-01\"", range);
        Assert.Contains("type=\"date\"", range);                    // without script the two native date fields stay
        Assert.DoesNotContain("fb-range-pair", html);
    }

    [Fact]
    public async Task Each_filter_of_the_start_apps_list_answers_through_the_address()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var kit = await StartAppKit.StartAsync(db);
        await using var _ = kit;
        var me = await kit.AddPersonAsync("Test Person", "member", "en");
        await db.ExecAsync("insert into sk_items (id, user_id, title, note, done, created_at, due) values " +
            "(gen_random_uuid(), $1, 'Alpha', '', false, now(), '2026-12-10'), (gen_random_uuid(), $1, 'Beta', '', true, now() - interval '400 days', null), (gen_random_uuid(), $1, 'Gamma', '', false, now() - interval '400 days', '2026-12-20')", me.Id);
        async Task<string> List(string url) => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, me.Token)));
        static bool Has(string html, params string[] shown) => new[] { "Alpha", "Beta", "Gamma" }.All(t => html.Contains(">" + t + "<") == shown.Contains(t));

        Assert.True(Has(await List("/?state=all"), "Alpha", "Beta", "Gamma"));
        Assert.True(Has(await List("/?state=open"), "Alpha", "Gamma"));
        Assert.True(Has(await List("/?state=done"), "Beta"));
        Assert.True(Has(await List("/?state=open&state=done"), "Alpha", "Beta", "Gamma"));          // several choices of one filter: both values
        Assert.True(Has(await List("/?state=done&state=open&due=1"), "Alpha", "Gamma"));
        Assert.True(Has(await List("/?state=all&due=1"), "Alpha", "Gamma"));
        Assert.True(Has(await List("/?state=all&due_from=2026-12-15"), "Gamma"));
        Assert.True(Has(await List("/?state=all&due_to=2026-12-15"), "Alpha"));
        Assert.True(Has(await List("/?state=all&created=older"), "Beta", "Gamma"));
        Assert.True(Has(await List("/?state=all&created=week&created=older"), "Alpha", "Beta", "Gamma"));
        Assert.True(Has(await List("/?state=all&created=nonsense"), "Alpha", "Beta", "Gamma"));        // a value the list does not offer filters nothing
    }

    [Fact]
    public async Task The_start_app_has_no_filter_switch()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var kit = await StartAppKit.StartAsync(db);
        await using var _ = kit;
        var me = await kit.AddPersonAsync("Test Person", "member", "en");
        await db.ExecAsync("insert into sk_items (id, user_id, title, note, done, created_at, due) values (gen_random_uuid(), $1, 'Alpha', '', false, now(), null)", me.Id);
        var html = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/?filter=3", me.Token)));
        Assert.Contains("class=\"fbar\"", html);
        Assert.DoesNotContain("filter=2", html);
        Assert.DoesNotContain("fb-3", html);
    }
}
