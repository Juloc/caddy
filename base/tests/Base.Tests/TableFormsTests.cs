using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>The forms of the table added in step 7d: groups, tree rows, row detail, the switch column and the greyed off row. All of it is markup that works without script; the rows are still streamed.</summary>
public class TableFormsTests
{
    private sealed record R(Guid Id, string Name, bool On, IReadOnlyList<R>? Kids = null);

    private static Guid G(int n) => new($"00000000-0000-7000-8000-{n:000000000000}");

    private static readonly Column<R>[] Columns =
    [
        new("c.name", static (ref Html h, R r) => h.Text(r.Name)),
        new("c.more", static (ref Html h, R r) => h.Text(r.Name.Length.ToString())) { From = ColumnFrom.M },
    ];

    private static TextSet Texts => HtmlWriterTests.Texts(("c.name", "Name"), ("c.more", "More"), ("t.empty", "Nothing"), ("table.actions", "Actions"), ("table.active", "Active"), ("table.details", "Show the details"),
        ("table.select_row", "Select this row"), ("table.resize", "Resize"), ("table.row_menu", "More"), ("table.select", "Select"), ("table.done", "Done"), ("table.selected", "{n} selected"), ("table.clear", "Clear"), ("table.select_all", "All"), ("a.del", "Delete"), ("table.columns", "Columns"), ("table.changed", "The list has changed."), ("table.changed_show", "Show"));

    private static string Render(IComponent c)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, Texts, "form-token");
        c.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static int Count(string html, string pattern) => Regex.Matches(html, pattern).Count;

    private static readonly R A = new(G(1), "alpha", true), B = new(G(2), "beta", false), C = new(G(3), "gamma <&>", true);

    [Fact]
    public void A_group_head_may_be_a_component_and_the_plain_title_stays_the_name_of_the_fold_button_encoded()
    {
        TableGroup<R>[] groups = [new("a <b>", [A]) { Head = new El(Tag.Span, new T("c.name"), new Text("<i>")), Count = 1 }, new("plain & <x>", [B])];
        var html = Render(new Table<R>(new TableGroups<R>(groups), Columns, "t.empty"));
        Assert.Contains("<span class=\"t-gname\"><span>Name&lt;i&gt;</span></span><span class=\"t-gcount\">1</span>", html);
        Assert.Contains("aria-label=\"a &lt;b&gt;\"", html);                                  // the name for a screen reader is the plain title
        Assert.Contains("<span class=\"t-gname\">plain &amp; &lt;x&gt;</span>", html);         // a group without a head is as before
        Assert.DoesNotContain("<i>", html);
    }

    [Fact]
    public void The_filter_strip_is_the_top_of_the_tables_own_surface_before_the_header()
    {
        var html = Render(new Table<R>([A], Columns, "t.empty") { Explorer = true, Head = new Text("STRIP") });
        var panel = html.IndexOf("t-explorer", StringComparison.Ordinal);
        var strip = html.IndexOf("STRIP", StringComparison.Ordinal);
        var head = html.IndexOf("<thead>", StringComparison.Ordinal);
        Assert.True(panel >= 0 && panel < strip && strip < head, "the strip stands inside the table's panel, above its header");
    }

    [Fact]
    public void Filter_chips_have_the_side_menu_look_and_plain_chips_none()
    {
        Assert.Contains("class=\"chips swipe cl-1\"", Render(new FilterChips("c.name", new CountChip("/x", "c.name", 1, true))));
        Assert.Contains("class=\"chips swipe\"", Render(new Chips("c.name", new Chip("/x", null, Text: "A"))));
    }

    [Fact]
    public void An_explorers_select_column_header_is_a_key_that_holds_the_select_all_box()
    {
        // owner, 19 Dec: the header's check box stands on the same raised key as the labels (Table.js puts the box into .t-hl); a plain table keeps its bare cell
        TableSelection<R> selection = new("/bulk", "id", static (ref Html h, R r) => h.SetValue(Attr.Value, r.Id), new BulkAction("a.del", "delete", Ic.Check));
        var explorer = Render(new Table<R>([A], Columns, "t.empty") { Explorer = true, Selection = selection });
        Assert.Contains("<th class=\"c-sel\" scope=\"col\"><span class=\"t-hl\"><span class=\"sr-only\">Select this row</span></span></th>", explorer);
        var plain = Render(new Table<R>([A], Columns, "t.empty") { Selection = selection });
        Assert.Contains("<th class=\"c-sel\" scope=\"col\"><span class=\"sr-only\">Select this row</span></th>", plain);
    }

    [Fact]
    public void An_explorer_writes_one_bar_with_the_head_the_select_toggle_and_the_status_and_the_groups_end_columns_exist_when_only_a_group_has_them()
    {
        // decision 424: the table writes the bar; the status stands at its right end with its one action; a group with a switch makes the switch column even when no row has one
        TableGroup<R>[] groups = [new("example.com", [A]) { Count = 1, Active = new TableSwitch("/g/1/active", true, "table.active", "/back") }];
        var html = Render(new Table<R>(new TableGroups<R>(groups), Columns, "t.empty")
        {
            Explorer = true,
            Head = new El(Tag.Div, new T("c.name")).Class("table-bar-head"),
            Status = new TableStatus(new T("c.more"), "/review", "c.name"),
            Selection = new TableSelection<R>("/bulk", "id", static (ref Html h, R r) => h.SetValue(Attr.Value, r.Id), new BulkAction("a.del", "delete", Ic.Check)),
        });
        Assert.Equal(1, Count(html, "<div class=\"table-bar\">"));
        Assert.Contains("<div class=\"table-bar-head\">Name</div><button class=\"btn field-h icon-only quiet t-select\"", html);
        Assert.Contains("<div class=\"table-status\"><span class=\"table-status-text\">More</span><a class=\"btn cmp\" href=\"/review\">Name</a></div>", html);
        // a reserved width of the text: a class, so the bar does not move when a Deferred text arrives (SHELL-02); a width that is no step is refused
        var held = Render(new Table<R>([A], Columns, "t.empty") { Explorer = true, Status = new TableStatus(new T("c.more"), TextCh: 28) });
        Assert.Contains("<span class=\"table-status-text tsw-28\">", held);
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(new Table<R>([A], Columns, "t.empty") { Explorer = true, Status = new TableStatus(new T("c.more"), TextCh: 30) }));
        Assert.Equal(0, Count(html, "class=\"bulk-tools\""));             // the explorer has no second place for "Select"
        Assert.Equal(3, Count(html, "class=\"c-active\""));               // the header's, the group head's and the row's own empty cell that keeps the column
    }

    [Fact]
    public void A_column_the_person_may_hide_is_named_in_its_header_and_one_hidden_at_first_is_hidden_in_every_row_and_shortens_the_group_name()
    {
        // decision 445: Hideable marks the header (data-col) for the script's menu; Hidden writes t-hid on the header and the row cells and keeps the column out of a phone row; a group's name spans one column less
        Column<R>[] columns =
        [
            new("c.name", static (ref Html h, R r) => h.Text(r.Name)),
            new("c.more", static (ref Html h, R r) => h.Text("x" + r.Name)) { Hideable = true },
            new("c.name", static (ref Html h, R r) => h.Text("y" + r.Name)) { Hidden = true },
        ];
        TableGroup<R>[] groups = [new("example.com", [A, B]) { Count = 2 }];
        var html = Render(new Table<R>(new TableGroups<R>(groups), columns, "t.empty") { Explorer = true });

        Assert.Contains("<b-table class=\"panel table-panel t-explorer\" data-resize=\"Resize\" data-cols=\"Columns\"", html);
        Assert.Contains("<th data-col=\"1\" scope=\"col\"><span class=\"t-hl\">More</span></th>", html);
        Assert.Contains("<th class=\"t-hid\" data-col=\"2\" scope=\"col\"><span class=\"t-hl\">Name</span></th>", html);
        Assert.Equal(2, Count(html, "<td class=\"c-col m-hide t-hid\">yalpha|<td class=\"c-col m-hide t-hid\">ybeta"));
        Assert.Contains("<td class=\"c-gname\" colspan=\"2\">", html);       // three columns, one hidden
        Assert.DoesNotContain("<span>yalpha", html);                                  // not in the phone row's second line
        Assert.Throws<ArgumentException>(() => Render(new Table<R>([A], [Columns[0] with { Hideable = true }, Columns[1]], "t.empty")));
    }

    [Fact]
    public void A_live_table_writes_a_hidden_polite_list_changed_notice_with_a_reload_link_and_a_table_without_live_writes_none()
    {
        // decision 838: no rows come from the stream; the notice is hidden markup, the script shows it
        Column<R>[] columns = [new("c.name", static (ref Html h, R r) => h.Text(r.Name))];
        var html = Render(new Table<R>([A], columns, "t.empty") { Live = new TableLive<R>("/api/live/x", static r => r.Name) });
        Assert.Contains("<div class=\"t-changed\" role=\"status\" aria-live=\"polite\" data-rows=\"" + TableRows.Mark(["alpha"]) + "\" hidden>", html);
        Assert.Contains("<a href=\"\">", html);
        Assert.Equal(1, html.Split("t-row\" data-id=").Length - 1);
        var custom = Render(new Table<R>([A], columns, "t.empty") { Live = new TableLive<R>("/api/live/x", static r => r.Name) { Reload = "/list?x=1" } });
        Assert.Contains("<a href=\"/list?x=1\">", custom);
        Assert.DoesNotContain("t-changed", Render(new Table<R>([A], columns, "t.empty")));
    }

    [Fact]
    public void A_paged_live_table_writes_the_mark_of_the_whole_list_and_the_script_compares_marks_only()
    {
        Column<R>[] columns = [new("c.name", static (ref Html h, R r) => h.Text(r.Name))];
        // the page holds one row of three; AllIds is the whole list, so the mark is the one the server publishes for it
        var paged = Render(new Table<R>([A], columns, "t.empty") { Live = new TableLive<R>("/s", static r => r.Name) { AllIds = ["gamma", "alpha", "beta"] } });
        Assert.Contains("data-rows=\"" + TableRows.Mark(["alpha", "beta", "gamma"]) + "\"", paged);
        Assert.DoesNotContain("data-rows=\"" + TableRows.Mark(["alpha"]) + "\"", paged);
        Assert.DoesNotContain("beta", paged);
        var js = File.ReadAllText(Path.Combine(Repo.Root, "src/Base.Ui/Components/Table/Table.js"));
        Assert.Contains("[0-9a-f]{16}", js);
        Assert.Contains("notice.hidden = mark === notice.dataset.rows", js);
    }

    [Fact]
    public void A_live_table_names_its_stream_its_rows_and_the_cells_of_its_live_columns_also_in_the_phone_line()
    {
        // decision 446: data-stream on the table, data-id on each row, data-live on the cells (wide and phone) of a column with a LiveKey
        Column<R>[] columns =
        [
            new("c.name", static (ref Html h, R r) => h.Text(r.Name)),
            new("c.more", static (ref Html h, R r) => h.Text("x" + r.Name)) { LiveKey = "cpu" },
        ];
        var html = Render(new Table<R>([A], columns, "t.empty") { Live = new TableLive<R>("/api/live/x", static r => r.Name) });

        Assert.Contains("data-stream=\"/api/live/x\"", html);
        Assert.Contains("<tr class=\"t-row\" data-id=\"alpha\">", html);
        Assert.Contains("<span data-live=\"cpu\">xalpha</span>", html);
        Assert.Contains("<td class=\"c-col m-hide\" data-live=\"cpu\">xalpha</td>", html);
        Assert.Throws<ArgumentException>(() => Render(new Table<R>([A], [columns[0], columns[1] with { LiveKey = "Bad Key" }], "t.empty") { Live = new TableLive<R>("/x", static r => r.Name) }));
    }

    [Fact]
    public void A_state_tag_is_written_into_the_writer_for_a_cell_with_its_icon_its_word_and_one_width()
    {
        var html = Render(new Table<R>([A, B], [new("c.name", static (ref Html h, R r) => StateTag.Write(ref h, r.On ? "ok" : "waiting", "c.more"))], "t.empty"));
        Assert.Equal(2, Count(html, "class=\"badge (ok|wait) fixed\""));
        Assert.Equal(2, Count(html, ">More</span>"));
    }

    [Fact]
    public void A_group_is_a_tbody_with_a_head_a_fold_button_a_count_and_a_switch_and_its_rows_stay_in_the_page_when_it_is_closed()
    {
        TableGroup<R>[] groups =
        [
            new("example.com", [A, B]) { Count = 2, Active = new TableSwitch("/g/1/active", true, "table.active", "/back?x=1&y=2") },
            new("old.example.net", [C]) { Count = 1, Open = false, Active = new TableSwitch("/g/2/active", false, "table.active", "/back") },
        ];
        var html = Render(new Table<R>(new TableGroups<R>(groups), Columns, "t.empty") { Selection = new TableSelection<R>("/bulk", "id", static (ref Html h, R r) => h.SetValue(Attr.Value, r.Id), new BulkAction("a.del", "delete", Ic.Check)) });

        Assert.Equal(2, Count(html, "<tbody class=\"t-grp\">"));
        Assert.Equal(2, Count(html, "<tr class=\"t-group"));
        Assert.Contains("<tr class=\"t-group t-open\">", html);             // the open group with rows
        Assert.Contains("<tr class=\"t-group off\">", html);                // the closed one that is switched off (and has no t-open)
        // the fold button is a label around a check box: checked is open, unchecked is closed; it names the group
        Assert.Contains("<label class=\"t-fold\"><input class=\"t-fold-in\" type=\"checkbox\" aria-label=\"example.com\" checked>", html);
        Assert.Contains("<label class=\"t-fold\"><input class=\"t-fold-in\" type=\"checkbox\" aria-label=\"old.example.net\">", html);
        Assert.Contains("<span class=\"t-gname\">example.com</span><span class=\"t-gcount\">2</span>", html);
        // the head has the cells of the rows' end columns (decision 424): the name spans the check column and the two columns, and the switch of the group stands in the switch column, under the header's
        // a column that shows only from a width is not counted by the name: it has an empty cell with its class, which the container query hides with the column (decision 432)
        Assert.Contains("<td class=\"c-gname\" colspan=\"2\"><div class=\"t-ghead\">", html);
        Assert.Equal(2, Count(html, "</div></td><td class=\"t-from-m\"></td><td class=\"c-active\">"));
        Assert.Contains("<td class=\"c-active\"><form method=\"post\" action=\"/g/1/active\">", html);
        // the group's switch: a small form with the token, where to come back to (encoded), and a button that posts the opposite
        Assert.Contains("<form method=\"post\" action=\"/g/1/active\"><input type=\"hidden\" name=\"_token\" value=\"form-token\"><input type=\"hidden\" name=\"next\" value=\"/back?x=1&amp;y=2\">", html);
        Assert.Contains("role=\"switch\" aria-checked=\"true\" aria-label=\"Active\"", html);
        Assert.Contains("name=\"active\" value=\"0\" role=\"switch\" aria-checked=\"true\"", html);
        Assert.Contains("name=\"active\" value=\"1\" role=\"switch\" aria-checked=\"false\"", html);
        // the rows of a closed group are in the page (hidden by the stylesheet), those of a group that is off are grey, and the selection keeps working
        Assert.Contains("gamma &lt;&amp;&gt;", html);
        Assert.Equal(3, Count(html, "<tr class=\"t-row"));
        Assert.Equal(1, Count(html, "<tr class=\"t-row off\">"));           // only the row of the group that is off
        Assert.Equal(3, Count(html, "class=\"t-check\""));
        Assert.Equal(1, Count(html, "<b-table "));
    }

    [Fact]
    public void A_row_of_a_group_opens_a_panel_unless_the_table_says_it_has_none()
    {
        TableGroup<R>[] groups = [new("example.com", [A, B]) { Count = 2 }];
        var html = Render(new Table<R>(new TableGroups<R>(groups), Columns, "t.empty") { Panel = new TablePanel<R>("/r/", "/panel", static r => r.Id) { Has = static r => r.Name != B.Name, IsOpen = static r => r.Name == A.Name } });
        Assert.Equal(1, Count(html, "data-panel=\"/r/"));                      // the row that has one, in a group
        Assert.Contains("data-panel=\"/r/" + A.Id + "/panel\"", html);
        Assert.Equal(1, Count(html, "<tr class=\"t-row opened\""));
        Assert.Equal(1, Count(html, "data-id="));                               // the other row has no id and no address: a click follows its link
    }

    [Fact]
    public void Tree_rows_are_marked_where_a_block_begins_and_ends_and_stand_one_step_in_for_each_level()
    {
        R[] tree =
        [
            new(G(10), "root", true,
            [
                new(G(11), "child one", true),
                new(G(12), "child two", true, [new(G(13), "grand one", true), new(G(14), "grand two", true)]),
            ]),
            new(G(15), "next root", true),
        ];
        var html = Render(new Table<R>(tree, Columns, "t.empty") { Children = static r => r.Kids });
        // the order of the rows and their classes: a child opens its block at the first (t-top) and closes it at the last (t-bot); the second level has its own block inside it, and t-end1 where the outer block ends under it
        var found = Regex.Matches(html, "<tr class=\"(t-row[^\"]*)\"(?: data-level=\"(\\d)\")?>").Select(m => m.Groups[1].Value + (m.Groups[2].Success ? " data-level=" + m.Groups[2].Value : "")).ToArray();
        Assert.Equal(6, found.Length);
        Assert.Equal("t-row", found[0]);
        Assert.Equal("t-row t-child t-top data-level=1", found[1]);
        Assert.Equal("t-row t-child data-level=1", found[2]);                                  // child two has children: its block is not over
        Assert.Equal("t-row t-child t-top data-level=2", found[3]);
        Assert.Equal("t-row t-child t-bot t-end1 data-level=2", found[4]);                    // the last grandchild closes the inner block, and the outer one
        Assert.Equal("t-row", found[5]);
        // one step in for each level (the lines of 0.x): none, one, two
        Assert.Equal(0, Count(Regex.Match(html, "<tr class=\"t-row\"><td class=\"c-title\"><div class=\"t-name\">.*?</div>", RegexOptions.Singleline).Value, "class=\"t-ln\""));
        Assert.Equal(1, Count(Regex.Match(html, "<tr class=\"t-row t-child t-top\" data-level=\"1\">.*?</div>", RegexOptions.Singleline).Value, "class=\"t-ln\""));
        Assert.Equal(2, Count(Regex.Match(html, "<tr class=\"t-row t-child t-top\" data-level=\"2\">.*?</div>", RegexOptions.Singleline).Value, "class=\"t-ln\""));
    }

    [Fact]
    public void A_tree_inside_a_group_stands_one_step_deeper_and_a_child_of_a_row_that_is_off_is_off_too()
    {
        R[] tree = [new(G(20), "root", false, [new(G(21), "child", true)])];
        var html = Render(new Table<R>(new TableGroups<R>([new TableGroup<R>("g", tree)]), Columns, "t.empty") { Children = static r => r.Kids, Off = static r => !r.On });
        Assert.Equal(2, Count(html, "<tr class=\"t-row off"));                                 // the root is off, so its child is too
        Assert.Equal(1, Count(Regex.Match(html, "<tr class=\"t-row off\">.*?</div>", RegexOptions.Singleline).Value, "class=\"t-ln\""));            // the root in a group: one step
        Assert.Equal(2, Count(Regex.Match(html, "<tr class=\"t-row off t-child t-top t-bot\" data-level=\"1\">.*?</div>", RegexOptions.Singleline).Value, "class=\"t-ln\""));
    }

    [Fact]
    public void A_row_detail_is_in_the_page_behind_a_fold_button_that_is_a_check_box_and_a_row_with_children_has_none()
    {
        var html = Render(new Table<R>([A, B], Columns, "t.empty")
        {
            Detail = static (ref Html h, R r) => { h.Open(Tag.P); h.Text("detail of "); h.Text(r.Name); h.Close(Tag.P); },
            DetailOpen = static r => r.Name == "beta",
        });
        Assert.Contains("<b-table class=\"panel table-panel rowlink has-folds\">", html);       // a click on a row opens its detail (script)
        Assert.Equal(2, Count(html, "<tr class=\"t-detail\">"));
        Assert.Equal(2, Count(html, "<div class=\"t-detail-body\">"));
        Assert.Contains("<p>detail of alpha</p>", html);
        // the first row is closed, the second open; each fold button names what it does
        Assert.Contains("<label class=\"t-fold\"><input class=\"t-fold-in\" type=\"checkbox\" aria-label=\"Show the details\">", html);
        Assert.Contains("<label class=\"t-fold\"><input class=\"t-fold-in\" type=\"checkbox\" aria-label=\"Show the details\" checked>", html);
        Assert.True(html.IndexOf("<p>detail of alpha</p>", StringComparison.Ordinal) < html.IndexOf("beta", StringComparison.Ordinal), "the detail follows its own row");
        Assert.Contains("<td colspan=\"2\"><div class=\"t-detail-body\">", html);

        // a row with children folds its children, not a detail (and keeps the room of a fold button)
        var tree = Render(new Table<R>([new(G(30), "parent", true, [new(G(31), "kid", true)])], Columns, "t.empty") { Children = static r => r.Kids, Detail = static (ref Html h, R r) => h.Text("d") });
        Assert.Equal(1, Count(tree, "<tr class=\"t-detail\">"));                               // only the child has one
        Assert.Contains("<span class=\"t-fold-gap\" aria-hidden=\"true\"></span>", tree);
    }

    [Fact]
    public void The_switch_column_is_a_small_form_per_row_with_the_token_and_a_row_that_is_off_is_grey()
    {
        var html = Render(new Table<R>([A, B], Columns, "t.empty") { Active = new TableActive<R>("table.active", static r => r.On, static r => r.Id, "/routes/", "/active", "/routes?page=2") });
        Assert.Contains("<th class=\"c-active\" scope=\"col\">Active</th>", html);
        Assert.Equal(2, Count(html, "<td class=\"c-active\">"));
        Assert.Contains("<form method=\"post\" action=\"/routes/00000000-0000-7000-8000-000000000001/active\"><input type=\"hidden\" name=\"_token\" value=\"form-token\">", html);
        Assert.Contains("<form method=\"post\" action=\"/routes/00000000-0000-7000-8000-000000000002/active\">", html);
        Assert.Equal(2, Count(html, Regex.Escape("<input type=\"hidden\" name=\"next\" value=\"/routes?page=2\">")));
        // the first is on (the button turns it off), the second is off (the button turns it on) and its row is grey
        Assert.Contains("<button class=\"switch t-switch t-switch-btn\" type=\"submit\" name=\"active\" value=\"0\" role=\"switch\" aria-checked=\"true\" aria-label=\"Active\"><span class=\"sw\"></span></button>", html);
        Assert.Contains("name=\"active\" value=\"1\" role=\"switch\" aria-checked=\"false\"", html);
        Assert.Equal(1, Count(html, "<tr class=\"t-row off\">"));
        Assert.Equal(1, Count(html, "<tr class=\"t-row\">"));
        // no inline style, no handler (SEC-02)
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
    }

    [Fact]
    public void A_column_link_may_open_in_a_new_tab_and_a_click_on_the_row_follows_it_there()
    {
        Column<R>[] columns = [new("c.name", static (ref Html h, R r) => h.Text(r.Name)) { Link = static (ref Html h, R r) => h.SetUrl(Attr.Href, "https://example.com/r/", r.Id), NewTab = true }];
        var html = Render(new Table<R>([A], columns, "t.empty"));
        Assert.Contains("<a href=\"https://example.com/r/00000000-0000-7000-8000-000000000001\" target=\"_blank\" rel=\"noopener noreferrer\">alpha</a>", html);
        Assert.DoesNotContain("target=", Render(new Table<R>([A], [new("c.name", static (ref Html h, R r) => h.Text(r.Name)) { Link = static (ref Html h, R r) => h.SetUrl(Attr.Href, "/r/", r.Id) }], "t.empty")));
        Assert.Contains("link.target === '_blank'", File.ReadAllText(Repo.Path_("src", "Base.Ui", "Components", "Table", "Table.js")));
    }

    [Fact]
    public void A_column_beside_is_written_after_the_link_inside_a_t_beside_wrapper_and_only_when_set()
    {
        Column<R>[] columns = [new("c.name", static (ref Html h, R r) => h.Text(r.Name)) { Link = static (ref Html h, R r) => h.SetUrl(Attr.Href, "/r/", r.Id), Beside = static (ref Html h, R r) => h.Text("[b]") }];
        var html = Render(new Table<R>([A], columns, "t.empty"));
        Assert.Contains("<div class=\"t-beside\"><a href=\"/r/00000000-0000-7000-8000-000000000001\">alpha</a>[b]</div>", html);
        Assert.DoesNotContain("t-beside", Render(new Table<R>([A], Columns, "t.empty")));
    }

    [Fact]
    public void Escape_clears_a_chosen_row_outside_select_mode_unless_a_menu_a_dropdown_or_a_dialog_is_open()
    {
        // the script itself is looked at in the walkthrough; here the two things that must stay: the listener follows the choice (not only the mode or the bar), and the guard
        var script = File.ReadAllText(Repo.Path_("src", "Base.Ui", "Components", "Table", "Table.js"));
        Assert.Contains("if (n > 0) document.addEventListener('keydown', this.#onKey);", script);          // the pill's choice has no bar, which was the only thing that listened
        Assert.Contains("details[open] > .menu", script);
        Assert.Contains("e.target.closest?.('.dd-list, .menu')", script);
    }

    [Fact]
    public void A_row_may_say_it_has_no_switch_or_no_check_box_and_its_cell_stays_empty_and_keeps_its_room()
    {
        var table = new Table<R>([A, B, C], Columns, "t.empty")
        {
            Active = new TableActive<R>("table.active", static r => r.On, static r => r.Id, "/routes/", "/active", "/routes") { Has = static r => r.Name != "beta" },
            Selection = new TableSelection<R>("/bulk", "id", static (ref Html h, R r) => h.SetValue(Attr.Value, r.Id), new BulkAction("a.del", "delete", Ic.Check)) { Choosable = static r => r.Name != "gamma <&>" },
        };
        var html = Render(table);
        Assert.Equal(3, Count(html, "<td class=\"c-active\">"));
        Assert.Equal(2, Count(html, "class=\"switch t-switch"));                      // beta has none
        Assert.Contains("<td class=\"c-active\"></td>", html);
        Assert.Equal(3, Count(html, "<td class=\"c-sel\">"));
        Assert.Equal(2, Count(html, "<input class=\"t-check\""));                    // gamma has none
        Assert.Contains("<td class=\"c-sel\"></td>", html);
        // a row without a switch is not greyed by it (it is not asked): beta is "off" in its data but has no switch, so it is not grey
        Assert.DoesNotContain("t-row off", html);
        // everything stays the same when no one says anything
        var plain = Render(new Table<R>([A, B], Columns, "t.empty") { Active = new TableActive<R>("table.active", static r => r.On, static r => r.Id, "/routes/", "/active", "/routes") });
        Assert.Equal(2, Count(plain, "class=\"switch t-switch"));
        Assert.Contains("t-row off", plain);
    }

    [Fact]
    public void A_table_without_groups_or_empty_groups_shows_its_empty_state_and_a_plain_table_is_unchanged()
    {
        Assert.Contains("Nothing", Render(new Table<R>(new TableGroups<R>(new List<TableGroup<R>>()), Columns, "t.empty")));
        var plain = Render(new Table<R>([A], Columns, "t.empty"));
        Assert.Contains("<tr class=\"t-row\"><td class=\"c-title\"><div class=\"t-name\"><span class=\"t-text\">alpha</span></div>", plain);     // the markup of a table that uses none of it
        Assert.DoesNotContain("t-fold", plain);
        Assert.DoesNotContain("t-grp", plain);
        Assert.DoesNotContain("c-active", plain);
    }

    private static long Allocated(Table<R> table, out int bytes)
    {
        using var buffer = new PooledBuffer(2 * 1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var h = new Html(buffer, Texts, "form-token");
        table.Write(ref h);
        var after = GC.GetAllocatedBytesForCurrentThread();
        bytes = buffer.WrittenCount;
        return after - before;
    }

    [Fact]
    public void A_table_with_a_tree_a_detail_and_a_switch_of_200_rows_allocates_no_more_than_one_of_2_rows()
    {
        var all = Enumerable.Range(1, 200).Select(i => new R(Guid.NewGuid(), "row <" + i + ">", i % 4 != 0, i % 3 == 0 ? [new R(Guid.NewGuid(), "kid " + i, true)] : null)).ToList();
        Table<R> Make(IReadOnlyList<R> rows) => new(rows, Columns, "t.empty")
        {
            Children = static r => r.Kids,
            Detail = static (ref Html h, R r) => h.Text(r.Name),
            Active = new TableActive<R>("table.active", static r => r.On, static r => r.Id, "/r/", "/active", "/r"),
        };
        var small = Make(all.Take(2).ToList());
        var large = Make(all);
        for (var i = 0; i < 5; i++) { Allocated(small, out _); Allocated(large, out _); }
        var a2 = Allocated(small, out var b2);
        var a200 = Allocated(large, out var b200);
        TestContext.Current.SendDiagnosticMessage($"allocated: 2 rows {a2} bytes, 200 rows {a200} bytes (HTML {b2} and {b200} bytes)");
        Assert.True(b200 > 50 * b2 / 2, "the 200 rows were really written");
        Assert.True(a200 <= a2 + 128, $"2 rows allocated {a2} bytes, 200 rows {a200} bytes: rows are not streamed");
    }
    // ---- opt-in column options: KeepWide, Priority, PhoneText (nothing changes for a table that does not set them, C-04) ----

    [Fact]
    public void A_table_without_the_new_column_options_writes_none_of_their_markup_and_equals_one_that_sets_their_defaults()
    {
        var plain = Render(new Table<R>([A, B], Columns, "t.empty") { Explorer = true });
        Column<R>[] explicitDefaults =
        [
            Columns[0] with { KeepWide = false, PhoneText = null },
            Columns[1] with { Priority = ColumnPriority.None },
        ];
        Assert.Equal(plain, Render(new Table<R>([A, B], explicitDefaults, "t.empty") { Explorer = true }));
        Assert.DoesNotContain("c-keep", plain);
        Assert.DoesNotContain("t-p-", plain);
        Assert.Contains("<th class=\"c-title\" scope=\"col\"><span class=\"t-hl\">Name</span></th>", plain);        // the explorer wraps the header text
        Assert.Matches("<th class=\"[^\"]*t-from-m[^\"]*\" scope=\"col\"><span class=\"t-hl\">More</span></th>", plain);
    }

    [Fact]
    public void KeepWide_marks_the_title_header_and_Priority_marks_the_header_and_the_cells_and_the_group_head()
    {
        Column<R>[] columns =
        [
            new("c.name", static (ref Html h, R r) => h.Text(r.Name)) { KeepWide = true },
            new("c.more", static (ref Html h, R r) => h.Text("x")) { Priority = ColumnPriority.Low },
            new("c.name", static (ref Html h, R r) => h.Text("y")) { From = ColumnFrom.M, Priority = ColumnPriority.Medium },
        ];
        var html = Render(new Table<R>(new TableGroups<R>([new("g", [A])]), columns, "t.empty") { Explorer = true });
        Assert.Contains("<th class=\"c-title c-keep\"", html);
        Assert.Contains("<th class=\"t-p-l\"", html);
        Assert.Contains("<th class=\"t-from-m t-p-m\"", html);
        Assert.Contains("<td class=\"c-col m-hide t-p-l\">x</td>", html);
        Assert.Equal(2, Count(html, "<td class=\"(t-p-l|t-from-m t-p-m)\"></td>"));     // a group head has an empty cell for each folding column, so its name never spans a hidden one
    }

    [Fact]
    public void The_stylesheet_keeps_the_title_at_14rem_and_folds_the_priority_columns_by_the_width_of_the_panel()
    {
        var css = Repo.KitCss();
        Assert.Contains(".t-explorer .table.rich th.c-keep { width: max(44%, 14rem); min-width: 14rem; }", css);
        Assert.Contains("@container t-table (max-width: 899px) { .table.rich .t-p-m { display: none; } }", css);
        Assert.Contains("@container t-table (max-width: 1099px) { .table.rich .t-p-l { display: none; } }", css);
    }

    [Fact]
    public void PhoneText_replaces_the_cell_in_the_second_line_only_and_null_writes_the_cell()
    {
        Column<R>[] columns =
        [
            new("c.name", static (ref Html h, R r) => h.Text(r.Name)),
            new("c.more", static (ref Html h, R r) => h.Text("wide 45 percent")) { PhoneText = static r => r == A ? "45 % <x>" : null },
        ];
        var html = Render(new Table<R>([A, B], columns, "t.empty"));
        Assert.Contains("<div class=\"t-sub-m\"><span>45 % &lt;x&gt;</span></div>", html);                 // row A: the phone text, encoded
        Assert.Contains("<div class=\"t-sub-m\"><span>wide 45 percent</span></div>", html);                 // row B: null, the cell
        Assert.Equal(2, Count(html, "<td class=\"c-col m-hide\">wide 45 percent</td>"));                  // the wide cell is untouched
    }
}
