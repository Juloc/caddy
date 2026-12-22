using Base.Ui;

namespace Base.Tests;

/// <summary>The page patterns (decision 812): ListPage and ItemPage write the structure from a spec, nothing else. Logic only; how it looks is the catalogue's and the pictures' part.</summary>
public class PagePatternTests
{
    private sealed record Thing(string Name, bool Done);

    private static readonly Thing[] Things = [new("Water the plants", false), new("Renew the card", true)];

    private static string Render(PageBody page) => HtmlWriterTests.Render((ref Html h) => { foreach (var c in page.Children) c.Write(ref h); }, HtmlWriterTests.Texts(
        ("t.title", "Things"), ("t.new", "New thing"), ("t.search", "Search things"), ("t.filters", "Show"), ("t.all", "All"), ("t.open", "Open"), ("t.done", "Done"),
        ("t.empty", "Nothing yet"), ("t.empty_text", "Add the first"), ("t.state", "State"), ("t.of", "Of {name}"), ("t.due", "Due"), ("t.note", "Note"), ("t.mark", "Mark done"), ("common.delete", "Delete"), ("common.edit", "Edit"), ("common.next", "Next"),
        ("bar.actions", "Actions"), ("bar.selected", "selected"), ("bar.clear", "Clear selection"), ("common.search", "Search"), ("toolbar.active", "Active filters"), ("table.no_matches", "No matches"), ("table.reset_filters", "Reset filters")));

    private static ListSpec<Thing> List(Action<ListSpecBuilder>? tune = null)
    {
        var b = new ListSpecBuilder();
        tune?.Invoke(b);
        return new ListSpec<Thing>
        {
            TitleKey = "t.title",
            Action = b.NoAction ? null : new ListAction("/things/new", "t.new"),
            Bar = new ListBar("/things") { SearchPlaceholderKey = "t.search", SearchValue = b.Search },
            Filters = [new CountChip("/things", "t.all", 2, true), new CountChip("/things?open=1", "t.open", 1, false)],
            FiltersLabelKey = "t.filters",
            Items = b.Items ?? Things,
            Rows = b.Body is null ? new ListRowSpec<Thing>
            {
                Name = static t => t.Name, Lead = static _ => new Lead(Ic.Bookmark), Fact = static t => new Text("Today"),
                State = static t => t.Done ? Badge.Ok("t.done") : Badge.Wait("t.open"), Href = static t => "/things/" + t.Name.Length,
            } : null,
            Body = b.Body, Empty = new ListEmpty(Ic.Bookmark, "t.empty", "t.empty_text", "/things/new", "t.new"), Next = b.Next,
            Selection = b.Selection,
        };
    }

    private sealed class ListSpecBuilder { public bool NoAction; public IReadOnlyList<Thing>? Items; public IComponent? Body; public string? Next; public string Search = "pl"; public TableSelection<Thing>? Selection; }

    [Fact]
    public void A_list_writes_its_title_one_main_action_the_search_and_the_chips_with_counts()
    {
        var page = new PageBody();
        List().Apply(page);
        var html = Render(page);
        Assert.Contains("class=\"btn go lg\" href=\"/things/new\"", html);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "href=\"/things/new\""));          // ONE main action (UI-30), and the empty state is not written
        Assert.Contains("name=\"q\"", html); Assert.Contains("value=\"pl\"", html); Assert.Contains("placeholder=\"Search things\"", html);
        Assert.Contains("All · 2", html); Assert.Contains("Open · 1", html);
        Assert.Contains("class=\"chip on\"", html);
        Assert.Equal("t.title", page.TitleKey);
        Assert.Single(page.Children.OfType<ActionBar>());
    }

    [Fact]
    public void A_list_without_the_right_to_add_has_no_action_and_the_title_alone()
    {
        var page = new PageBody();
        List(b => b.NoAction = true).Apply(page);
        Assert.Empty(page.Children.OfType<ActionBar>());
        Assert.DoesNotContain("/things/new", Render(page));
    }

    [Fact]
    public void The_rows_of_a_spec_are_links_with_a_name_a_fact_and_a_state()
    {
        var page = new PageBody();
        List().Apply(page);
        var html = Render(page);
        Assert.Contains("href=\"/things/16\"", html);                       // the row is the link to the item's page (UI-22)
        Assert.Contains("Water the plants", html); Assert.Contains("Renew the card", html);
        Assert.Contains("class=\"rm\"", html);                               // the key fact is the second line
        Assert.Contains("badge wait", html); Assert.Contains("badge ok", html);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(html, "<li>"));
        Assert.DoesNotContain("class=\"empty\"", html);
    }

    [Fact]
    public void An_empty_list_writes_the_empty_state_with_its_first_step_and_keeps_the_bar()
    {
        var page = new PageBody();
        List(b => { b.Items = []; b.Search = ""; }).Apply(page);
        var html = Render(page);
        Assert.Contains("class=\"empty\"", html); Assert.Contains("Nothing yet", html); Assert.Contains("Add the first", html);
        Assert.DoesNotContain("<li>", html); Assert.DoesNotContain("No matches", html);
        Assert.Contains("name=\"q\"", html);
    }

    [Fact]
    public void A_search_that_finds_nothing_says_no_matches_keeps_the_bar_and_offers_the_list_without_filters()
    {
        var page = new PageBody();
        List(b => b.Items = []).Apply(page);
        var html = Render(page);
        Assert.Contains("No matches", html); Assert.Contains("href=\"/things\"", html); Assert.Contains("Reset filters", html);
        Assert.DoesNotContain("Nothing yet", html);
        Assert.Contains("name=\"q\"", html); Assert.Contains("value=\"pl\"", html);
    }

    [Fact]
    public void The_next_link_is_written_only_with_a_cursor()
    {
        var without = new PageBody(); List().Apply(without);
        Assert.DoesNotContain("rel=\"next\"", Render(without));
        var with = new PageBody(); List(b => b.Next = "/things?after=abc").Apply(with);
        Assert.Contains("href=\"/things?after=abc\" rel=\"next\"", Render(with));
    }

    [Fact]
    public void A_body_of_the_app_is_written_instead_of_the_rows_under_the_bar()
    {
        var page = new PageBody();
        List(b => { b.Body = new El(Tag.Div, new Text("DAYS")).Class("mine"); b.Items = null; }).Apply(page);
        var html = Render(page);
        Assert.Contains("class=\"mine\"", html);
        Assert.True(html.IndexOf("name=\"q\"", StringComparison.Ordinal) < html.IndexOf("DAYS", StringComparison.Ordinal), "the bar is above the body");
        Assert.DoesNotContain("<li>", html);
        Assert.DoesNotContain("class=\"empty\"", html);                    // the body knows whether it is empty: no items given, no empty state of ours
    }

    [Fact]
    public void A_list_is_given_its_rows_as_a_spec_or_as_a_body_never_both_or_neither()
    {
        var both = new ListSpec<Thing> { TitleKey = "t.title", Items = Things, Rows = new ListRowSpec<Thing> { Name = static t => t.Name }, Body = new Text("x") };
        Assert.Throws<InvalidOperationException>(() => both.Apply(new PageBody()));
        var neither = new ListSpec<Thing> { TitleKey = "t.title" };
        Assert.Throws<InvalidOperationException>(() => neither.Apply(new PageBody()));
    }

    [Fact]
    public void Chosen_rows_join_the_main_actions_bar_as_the_selection_bar()
    {
        var selection = new TableSelection<Thing>("/things/bulk", "id", static (ref Html h, Thing t) => h.Set(Attr.Value, t.Name), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));
        var page = new PageBody();
        List(b => b.Selection = selection).Apply(page);
        var bar = Assert.Single(page.Children.OfType<ActionBar>());
        Assert.Equal("bulk-id", bar.SelectionForm);
        Assert.Contains("form=\"bulk-id\"", HtmlWriterTests.Render((ref Html h) => bar.Write(ref h), HtmlWriterTests.Texts(("common.delete", "Delete"), ("t.new", "New thing"), ("bar.actions", "Actions"), ("bar.selected", "selected"), ("bar.clear", "Clear selection"))));
    }

    private sealed class ThingsPage : ListPage<Thing>
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        protected override ListSpec<Thing> Spec() => List();
    }

    [Fact]
    public void The_base_class_defines_the_page_from_the_spec()
    {
        var page = new PageBody();
        new ThingsPage().Define(page);
        Assert.Equal("t.title", page.TitleKey);
        Assert.Contains("Water the plants", Render(page));
    }

    private static ItemSpec Item(Action<ItemSpecBuilder>? tune = null)
    {
        var b = new ItemSpecBuilder();
        tune?.Invoke(b);
        return new ItemSpec
        {
            TitleKey = "t.title", BackHref = "/things",
            Head = b.NoHead ? null : new ItemHead { Lead = new Lead(Ic.Bookmark), NameText = "Water <b>the</b> plants", SubText = "Added yesterday", End = new El(Tag.Span, new Text("END-SLOT")), Under = new El(Tag.P, new Text("UNDER-SLOT")) },
            Facts = [new ItemFact("t.state", Badge.Wait("t.open")), ItemFact.Of("t.due", "Today")],
            Sections = [new ItemSection("t.note", new Text("The ferns need a lot."))],
            Actions = [ItemAction.Edit("/things/1/edit"), ItemAction.Post("/things/1/done", "t.mark", Ic.Check, ButtonKind.Primary, ("next", "/things"))],
            Delete = b.NoDelete ? null : new ItemDelete("/things/1/delete"),
        };
    }

    private sealed class ItemSpecBuilder { public bool NoHead, NoDelete; }

    [Fact]
    public void An_item_writes_the_head_with_its_slots_and_the_under_head_slot_right_after_it()
    {
        var page = new PageBody();
        Item().Apply(page);
        var html = Render(page);
        var name = html.IndexOf("Water &lt;b&gt;the&lt;/b&gt; plants", StringComparison.Ordinal);       // data is encoded
        var sub = html.IndexOf("Added yesterday", StringComparison.Ordinal);
        var end = html.IndexOf("END-SLOT", StringComparison.Ordinal);
        var under = html.IndexOf("UNDER-SLOT", StringComparison.Ordinal);
        var facts = html.IndexOf("class=\"facts\"", StringComparison.Ordinal);
        Assert.True(name > 0 && name < sub && sub < end && end < under && under < facts, "name, sub, end slot, under slot, then the facts");
        Assert.Contains("class=\"dot\"", html);                                                        // the lead
        Assert.True(html.IndexOf("</section>", sub, StringComparison.Ordinal) < under, "the under slot stands after the head's card, not inside it");
        Assert.Equal("/things", page.BackHref);
        Assert.Equal("narrow stack", page.LayoutClasses);
    }

    [Fact]
    public void An_item_writes_its_facts_with_any_component_as_the_value_and_its_sections_as_cards()
    {
        var page = new PageBody();
        Item().Apply(page);
        var html = Render(page);
        Assert.Contains("<dt>State</dt>", html); Assert.Contains("badge wait", html); Assert.Contains("<dt>Due</dt><dd>Today</dd>", html);
        Assert.Contains("<h2 class=\"ct\">Note</h2>", html); Assert.Contains("The ferns need a lot.", html);
        Assert.True(html.IndexOf("class=\"facts\"", StringComparison.Ordinal) < html.IndexOf("class=\"ct\"", StringComparison.Ordinal), "the facts come first, the sections after");
    }

    [Fact]
    public void The_actions_are_one_row_with_the_dialog_edit_and_the_main_step_at_the_left_and_delete_last()
    {
        var page = new PageBody();
        Item().Apply(page);
        var html = Render(page);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "class=\"cluster actions-row\""));
        var row = html[html.IndexOf("class=\"cluster actions-row\"", StringComparison.Ordinal)..];
        var edit = row.IndexOf("href=\"/things/1/edit\"", StringComparison.Ordinal);
        var done = row.IndexOf("action=\"/things/1/done\"", StringComparison.Ordinal);
        var delete = row.IndexOf("href=\"/things/1/delete\"", StringComparison.Ordinal);
        Assert.True(edit > 0 && edit < done && done < delete, "edit, then the main step, delete last");
        Assert.Contains("data-dialog", row[edit..done]);                                                // edit opens the app's dialog
        Assert.Contains("data-dialog", row[delete..]);                                                  // and so does the question before deleting
        Assert.Contains("name=\"next\"", row[done..delete]);
    }

    [Fact]
    public void Without_the_right_to_delete_there_is_no_delete_and_without_a_head_no_head()
    {
        var page = new PageBody();
        Item(b => { b.NoDelete = true; b.NoHead = true; }).Apply(page);
        var html = Render(page);
        Assert.DoesNotContain("/things/1/delete", html);
        Assert.DoesNotContain("actions-row", html);
        Assert.DoesNotContain("UNDER-SLOT", html);
        Assert.True(page.KeepsTitle, "the item's name is the title: a phone keeps it in the page");
    }

    [Fact]
    public void An_item_is_given_its_title_as_a_key_or_as_a_text_never_both_or_neither()
    {
        var text = new PageBody();
        new ItemSpec { TitleText = "Water the plants", BackHref = "/things" }.Apply(text);
        Assert.Equal("Water the plants", text.TitleText);
        Assert.Throws<InvalidOperationException>(() => new ItemSpec { BackHref = "/things" }.Apply(new PageBody()));
        Assert.Throws<InvalidOperationException>(() => new ItemSpec { TitleKey = "t.title", TitleText = "x", BackHref = "/things" }.Apply(new PageBody()));
    }

    [Fact]
    public void The_name_and_the_sub_line_of_the_head_take_any_component()
    {
        var page = new PageBody();
        new ItemSpec
        {
            TitleKey = "t.title", BackHref = "/things",
            Head = new ItemHead { Name = new Say("t.of", ("name", "A&B")), Sub = new El(Tag.Span, new T("t.open"), new Text(" · 3 days")) },
        }.Apply(page);
        var html = Render(page);
        Assert.Contains("<span class=\"rn\">Of A&amp;B</span>", html);                          // a key with data in it, encoded
        Assert.Contains("<span class=\"rm\"><span>Open · 3 days</span></span>", html);        // translated pieces and data together
        Assert.Throws<InvalidOperationException>(() => new ItemSpec { TitleKey = "t.title", BackHref = "/", Head = new ItemHead() }.Apply(new PageBody()));
    }

    [Fact]
    public void A_section_title_may_be_a_key_with_words_or_any_component()
    {
        var page = new PageBody();
        new ItemSpec { TitleKey = "t.title", BackHref = "/things", Sections = [ItemSection.Titled(new Say("t.of", ("name", "Acme")), new Text("BODY"))] }.Apply(page);
        var html = Render(page);
        Assert.Contains("<h2 class=\"ct\">Of Acme</h2><section class=\"card pad stack\">BODY</section>", html);     // the same heading above the card as a key title
    }

    [Fact]
    public void A_plain_section_writes_its_body_as_it_is_under_the_same_heading_with_no_card()
    {
        var page = new PageBody();
        new ItemSpec { TitleKey = "t.title", BackHref = "/things", Sections = [ItemSection.Plain(new Say("t.of", ("name", "Acme")), new El(Tag.Div, new Text("OWN-CARDS")).Class("mine")), ItemSection.Plain(null, new Text("NO-TITLE"))] }.Apply(page);
        var html = Render(page);
        Assert.Contains("<h2 class=\"ct\">Of Acme</h2><div class=\"mine\">OWN-CARDS</div>", html);
        Assert.Contains("NO-TITLE", html);
        Assert.DoesNotContain("<section", html);
    }

    private sealed class OneThingPage : ItemPage<Thing>
    {
        protected override ValueTask<Base.Core.Result<Thing>> Read(PageContext c) => ValueTask.FromResult<Base.Core.Result<Thing>>(Things[0]);
        protected override ItemSpec Spec(Thing item) => new() { TitleText = item.Name, BackHref = "/things" };
    }

    [Fact]
    public void An_item_page_that_read_nothing_defines_nothing()
    {
        var page = new PageBody();
        new OneThingPage().Define(page);
        Assert.Empty(page.Children);
    }
}
