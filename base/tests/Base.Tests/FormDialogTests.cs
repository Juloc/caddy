using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The form page patterns (FormDialog, FormPage): the markup they write and what they take from the model; no look is checked, the dialog's own rules and tokens carry it.</summary>
public class FormDialogTests
{
    private static readonly (string, string)[] Words = [("t.title", "Edit <it>"), ("t.field", "Title"), ("common.cancel", "Cancel"), ("common.save", "Save"), ("common.close", "Close"), ("t.add", "Add"), ("common.delete", "Delete")];

    private static string R(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "tok", null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static IEnumerable<IComponent> Fields(string title) => [new FormControl("title", "t.field", FormState.Empty, start: title)];

    [Fact]
    public void A_form_dialog_holds_one_form_that_the_main_button_sends_and_cancel_leads_back()
    {
        var html = R(new FormDialog<string>("t.title", "/save", "/back", "Milk & eggs", Fields));
        Assert.Contains("<dialog class=\"sheet as-page\" aria-labelledby", html);
        Assert.DoesNotContain("size-s", html);                          // an edit dialog is the standard 720 px on a computer; only a question is small (decision 829)
        Assert.Contains("method=\"post\"", html);
        Assert.Contains("action=\"/save\"", html);
        Assert.Contains("id=\"form-dialog\"", html);
        Assert.Contains("Milk &amp; eggs", html);                       // the model reaches the fields, encoded
        Assert.Contains("form=\"form-dialog\"", html);                  // the foot sends the form from outside it
        Assert.Contains("href=\"/back\"", html);                        // cancel and the cross lead back
        Assert.Contains("Edit &lt;it&gt;", html);
        Assert.Equal(1, Count(html, "<form "));                          // one form, one save (UI-26)
        Assert.DoesNotMatch(@"\sstyle=", html);
        Assert.DoesNotMatch(@"\son[a-z]+=", html);
    }

    [Fact]
    public void The_large_size_is_the_large_dialog_and_over_stands_over_its_page()
    {
        var large = R(new FormDialog<int>("t.title", "/save", "/back", 1, _ => []) { Size = FormSize.Large });
        Assert.Contains("size-l", large);
        Assert.DoesNotContain("size-s", large);
        Assert.DoesNotContain("sheet-scrim", large);
        var over = R(new FormDialog<int>("t.title", "/save", "/back", 1, _ => []) { Over = true });
        Assert.Contains("sheet-scrim", over);
        Assert.DoesNotContain("as-page", over);
    }

    [Fact]
    public void Hidden_fields_travel_inside_the_form_and_delete_stands_apart_outside_it()
    {
        var d = new FormDialog<string>("t.title", "/save", "/back", "x", Fields)
        {
            Hidden = [("version", "7"), ("back", "/a\"b")],
            Start = [new LinkButton("/del", "common.delete", ButtonKind.QuietDanger)],
            SubmitKey = "t.add",
            FormId = "my-form",
        };
        var html = R(d);
        var form = html[html.IndexOf("<form ", StringComparison.Ordinal)..(html.IndexOf("</form>", StringComparison.Ordinal) + 7)];
        Assert.Contains("name=\"version\" value=\"7\"", form);
        Assert.Contains("value=\"/a&quot;b\"", form);                    // encoded
        Assert.DoesNotContain("/del", form);                             // delete is not part of the form
        Assert.Contains("sheet-foot-start", html);
        Assert.Contains("href=\"/del\"", html);
        Assert.Contains("id=\"my-form\"", html);
        Assert.Contains("form=\"my-form\"", html);
        Assert.Contains(">Add<", html);
    }

    [Fact]
    public void The_fields_are_made_from_the_model_when_the_dialog_is_written_and_the_hidden_ones_come_after_them()
    {
        var calls = 0;
        var d = new FormDialog<int>("t.title", "/s", "/b", 5, n => { calls++; return Fields("n=" + n); }) { Hidden = [("v", "1")] };
        Assert.Equal(0, calls);                                          // nothing is made before it is written
        var kids = d.Children();
        Assert.Equal(1, calls);
        Assert.Equal(2, kids.Length);
        Assert.IsType<HiddenField>(kids[^1]);
        Assert.Equal(5, d.Model);
        Assert.Equal("/b", d.CloseHref);
    }

    [Fact]
    public void A_page_that_adds_a_form_dialog_gets_its_way_back_from_it()
    {
        var page = new PageBody();
        page.AddDialog(new FormDialog<int>("t.title", "/s", "/where-it-came-from", 1, _ => []));
        Assert.Equal("/where-it-came-from", page.BackHref);
        Assert.True(page.IsDialog);
        Assert.True(page.NoHead);
    }

    [Fact]
    public void A_form_page_sets_the_title_the_way_back_one_narrow_column_and_the_one_save()
    {
        var page = new PageBody();
        var fp = new FormPage<string>("t.title", "/save", "/back", "x", Fields) { Hidden = [("version", "2")], SubmitKey = "t.add" };
        Assert.Same(page, fp.Into(page));
        Assert.Equal("t.title", page.TitleKey);
        Assert.Equal("/back", page.BackHref);
        Assert.Equal("narrow stack", page.LayoutClasses);
        Assert.Single(page.ActionList);
        Assert.Single(page.Children);
        var html = R(page.Children[0]);
        Assert.Contains("id=\"form-page\"", html);
        Assert.Contains("name=\"version\" value=\"2\"", html);
        var save = R(page.ActionList[0]);
        Assert.Contains("form=\"form-page\"", save);
        Assert.Contains(">Add<", save);
        var own = new PageBody();
        new FormPage<string>("t.title", "/save", "/back", "x", Fields) { TitleText = "Milk" }.Into(own);
        Assert.Equal("Milk", own.TitleText);
    }

    private static int Count(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
