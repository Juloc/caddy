using System.Buffers;
using System.Text;
using Base.Core;
using Base.Ui;

namespace Base.Tests;

/// <summary>A failure that belongs to no field (PageResult.Again) stands at the top of the first form of the page, in the words of its code (FORM-02), without the page placing it by hand.</summary>
public class FormNoticeTests
{
    private static readonly TextSet Words = HtmlWriterTests.Texts(("err.name_taken", "That name is taken."), ("err.failed", "Something went wrong."), ("err.too_many", "Too many tries; wait {seconds} s."), ("field.name", "Name"), ("go", "Save"));

    private static string Page(FormState? posted, Func<IComponent[]> forms, Action<FormState?>? define = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Words, "tok", posted: posted);
        define?.Invoke(posted);
        foreach (var f in forms()) f.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static FormState Taken(string code = "name_taken") => new(null, null, Error.Conflict(code, "English for the log"));

    [Fact]
    public void The_notice_is_the_first_thing_in_the_first_form_with_the_text_of_the_code()
    {
        var html = Page(Taken(), () => [new Form("/save", Button.Primary("go"))]);
        var form = html.IndexOf("<form", StringComparison.Ordinal);
        var notice = html.IndexOf("class=\"notice danger\"", StringComparison.Ordinal);
        Assert.True(notice > form);
        Assert.True(notice < html.IndexOf("<button", StringComparison.Ordinal));
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("That name is taken.", html);
    }

    [Fact]
    public void Only_the_first_form_shows_it_a_search_form_never_and_a_first_visit_shows_nothing()
    {
        var twice = Page(Taken(), () => [new Form("/search", Button.Primary("go")) { Get = true }, new Form("/one", Button.Primary("go")), new Form("/two", Button.Primary("go"))]);
        Assert.Equal(1, twice.Split("class=\"notice danger\"").Length - 1);
        Assert.True(twice.IndexOf("That name", StringComparison.Ordinal) > twice.IndexOf("action=\"/one\"", StringComparison.Ordinal));
        Assert.True(twice.IndexOf("That name", StringComparison.Ordinal) < twice.IndexOf("action=\"/two\"", StringComparison.Ordinal));
        Assert.DoesNotContain("notice", Page(FormState.Empty, () => [new Form("/one", Button.Primary("go"))]));
        Assert.DoesNotContain("notice", Page(null, () => [new Form("/one", Button.Primary("go"))]));
        // a failure that has its fields is shown at the fields, not as a notice
        var fields = FormState.Failed(new Dictionary<string, string> { ["name"] = "" }, new Dictionary<string, string> { ["name"] = "required" });
        Assert.DoesNotContain("notice", Page(fields, () => [new Form("/one", Button.Primary("go"))]));
    }

    [Fact]
    public void A_page_that_reads_the_problem_itself_is_not_given_a_second_notice()
    {
        var state = Taken();
        var html = Page(state, () => [new Form("/one", Button.Primary("go"))], s => _ = s!.Problem);
        Assert.DoesNotContain("notice", html);
    }

    [Fact]
    public void A_code_the_texts_do_not_know_says_something_went_wrong_and_a_lockout_says_how_long()
    {
        Assert.Contains("Something went wrong.", Page(Taken("no_such_text"), () => [new Form("/one", Button.Primary("go"))]));
        var locked = new FormState(null, null, new Error(ErrorKind.TooMany, "too_many", "wait", RetryAfter: 30));
        Assert.Contains("wait 30 s", Page(locked, () => [new Form("/one", Button.Primary("go"))]));
    }
}
