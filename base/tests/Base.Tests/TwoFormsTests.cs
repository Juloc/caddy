using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>A page of several forms: the post that is answered names its form (the hidden <c>_form</c> of a <see cref="Form"/> with an id), the others keep their own starting values and the error stands in the form that was sent.</summary>
public class TwoFormsTests
{
    private static readonly TextSet Words = HtmlWriterTests.Texts(("a", "A"), ("b", "B"), ("c", "C"), ("go", "Save"), ("err.name_taken", "That name is taken."), ("form.error.required", "Required"));

    private static string Render(FormState state)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: state);
        new Form("/one", new FormControl("a", "a", state, start: "start-a"), new FormCheck("c", "c", state, start: true), Button.Primary("go")) { Id = "one" }.Write(ref h);
        new Form("/two", new FormControl("b", "b", state, start: "start-b"), Button.Primary("go")) { Id = "two" }.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void The_form_that_was_posted_shows_what_was_entered_and_the_other_keeps_its_own_values()
    {
        var state = FormState.Failed(new Dictionary<string, string> { ["_form"] = "two", ["b"] = "typed-b" }, new Dictionary<string, string> { ["b"] = "required" });
        var html = Render(state);
        Assert.Contains("value=\"typed-b\"", html);
        Assert.Contains("value=\"start-a\"", html);
        Assert.Contains("checked", html);                       // the check box of the other form keeps its start
        Assert.DoesNotContain("start-b", html);

        var first = Render(FormState.Failed(new Dictionary<string, string> { ["_form"] = "one", ["a"] = "typed-a" }, new Dictionary<string, string>()));
        Assert.Contains("value=\"typed-a\"", first);
        Assert.Contains("value=\"start-b\"", first);
        Assert.DoesNotContain("checked", first);                // unticked in the form that was sent
        Assert.Equal("start-b", FormState.Failed(new Dictionary<string, string> { ["_form"] = "one" }, new Dictionary<string, string>()).Value("b", "start-b"));
    }

    [Fact]
    public void A_control_with_its_own_id_keeps_two_fields_of_one_name_apart()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: FormState.Empty);
        new FormControl("a", "a", FormState.Empty).Write(ref h);
        new FormControl("a", "b", FormState.Empty).Id("f-a-second").Write(ref h);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("id=\"f-a\"", html);
        Assert.Contains("id=\"f-a-second\"", html);
        Assert.Contains("for=\"f-a-second\"", html);
    }

    [Fact]
    public void Without_ids_the_page_behaves_as_before()
    {
        var state = FormState.Failed(new Dictionary<string, string> { ["a"] = "typed-a" }, new Dictionary<string, string>());
        Assert.Equal("", state.Value("b", "start-b"));
    }

    [Fact]
    public void Suggestions_are_a_datalist_of_encoded_options_tied_to_the_input()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: FormState.Empty);
        new FormControl("a", "a", FormState.Empty).Suggestions(["alpha", "<b>\"x\" & y</b>"]).Write(ref h);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("list=\"f-a-list\"", html);
        Assert.Contains("<datalist id=\"f-a-list\">", html);
        Assert.Contains("<option value=\"alpha\">", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("&lt;b&gt;", html);
        Assert.Equal(2, html.Split("<option").Length - 1);
    }

    [Fact]
    public void Empty_suggestions_write_nothing_and_two_ids_give_two_lists()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: FormState.Empty);
        new FormControl("a", "a", FormState.Empty).Suggestions([]).Write(ref h);
        var none = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.DoesNotContain("datalist", none);
        Assert.DoesNotContain("list=", none);

        buffer.ResetWrittenCount();
        h = new Html(buffer, Words, "tok", posted: FormState.Empty);
        new FormControl("a", "a", FormState.Empty).Id("one-a").Suggestions(["x"]).Write(ref h);
        new FormControl("a", "a", FormState.Empty).Id("two-a").Suggestions(["y"]).Write(ref h);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("<datalist id=\"one-a-list\">", html);
        Assert.Contains("<datalist id=\"two-a-list\">", html);
        Assert.Contains("list=\"one-a-list\"", html);
        Assert.Contains("list=\"two-a-list\"", html);
    }
}

/// <summary>The check list of a form and the error of the choice tiles.</summary>
public class CheckListTests
{
    private static readonly TextSet Words = HtmlWriterTests.Texts(("l", "Days"), ("a", "Mon"), ("b", "Tue"), ("form.error.required", "Pick one."), ("t", "T"));

    private static string Render(FormState state, params IComponent[] parts)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: state);
        new Form("/x", parts) { Id = "f" }.Write(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_check_list_posts_one_name_keeps_what_was_ticked_and_shows_its_error()
    {
        CheckRow[] rows = [new("mon", "a", true), new("tue", "b"), new("wed", null, false, "Wednesday <b>")];
        var first = Render(FormState.Empty, new CheckList("days", "l", FormState.Empty, rows));
        Assert.Equal(3, first.Split("name=\"days\"").Length - 1);
        Assert.Contains("value=\"mon\" checked", first);
        Assert.Contains("Wednesday &lt;b&gt;", first);

        var failed = FormState.Failed(new Dictionary<string, string> { ["_form"] = "f" }, new Dictionary<string, string> { ["days"] = "required" });
        var again = Render(failed, new CheckList("days", "l", failed, rows));
        Assert.DoesNotContain("checked", again);                      // the form was sent with nothing ticked: that is what it shows
        Assert.Contains("Pick one.", again);
        Assert.Contains("aria-invalid=\"true\"", again);
    }

    [Fact]
    public void Choice_tiles_show_their_error_at_the_field()
    {
        var failed = FormState.Failed(new Dictionary<string, string> { ["mode"] = "" }, new Dictionary<string, string> { ["mode"] = "required" });
        var html = Render(failed, new ChoiceTiles("mode", "l", failed, [new Tile("a", "a"), new Tile("b", "b")]));
        Assert.Contains("Pick one.", html);
        Assert.Contains("class=\"field invalid\"", html);
    }
}

public class RowKeyAndCheckReadTests
{
    private static FormData Posted(params (string, string[])[] fields) =>
        new(new Microsoft.AspNetCore.Http.FormCollection(fields.ToDictionary(f => f.Item1, f => new Microsoft.Extensions.Primitives.StringValues(f.Item2))));

    [Fact]
    public void A_checked_group_keeps_only_what_was_offered_in_the_order_offered()
    {
        CheckRow[] rows = [new("mon", "a"), new("tue", "a"), new("wed", "a")];
        Assert.Equal(["mon", "wed"], CheckList.Read(Posted(("days", ["wed", "mon", "wed"])), "days", rows));
        Assert.True(CheckList.TryRead(Posted(("days", ["tue"])), "days", rows, out var ok));
        Assert.Equal(["tue"], ok);
        Assert.False(CheckList.TryRead(Posted(("days", ["tue", "fri"])), "days", rows, out _));
        Assert.True(CheckList.TryRead(Posted(), "days", rows, out var none));
        Assert.Empty(none);
    }

    [Theory]
    [InlineData("proxy-timeout", true)]
    [InlineData("A1-b2", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    [InlineData("a?x=1", false)]
    [InlineData("a_b", false)]
    [InlineData("../x", false)]
    public void A_row_key_is_letters_digits_and_dashes(string key, bool ok) => Assert.Equal(ok, Html.IsRowKey(key));

    [Fact]
    public void A_row_button_and_a_switch_take_a_text_key_encoded_and_checked()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("t", "T")), "tok");
        RowAction.Link(ref h, "/rules/", "proxy-timeout", "/edit", "t", Ic.Edit);
        RowAction.Post(ref h, "/rules/", "proxy-timeout", "/toggle", "t", Ic.Check, RowKind.Main, "on", "1", "/rules");
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("href=\"/rules/proxy-timeout/edit\"", html);
        Assert.Contains("action=\"/rules/proxy-timeout/toggle\"", html);
        Assert.Throws<ArgumentException>(() => { var b = new System.Buffers.ArrayBufferWriter<byte>(); var x = new Html(b, HtmlWriterTests.Texts(("t", "T"))); RowAction.Link(ref x, "/rules/", "a/../b", "", "t", Ic.Edit); });
        var sw = TableActive<string>.ByKey("t", static r => true, static r => r, "/rules/", "/toggle", "/rules");
        Assert.Equal("x-1", sw.Key!("x-1"));
    }
}
