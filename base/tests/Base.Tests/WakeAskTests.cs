using System.Buffers;
using System.Text;
using Base.Ui;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>The question before waking a sleeping resource and its progress (decision 734): texts are written as text (SEC-05), the post carries the form token, the poll script stops with the dialog.</summary>
public class WakeAskTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);

    private static string Render(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "tok-123", null, null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static WakeAsk Ask(string what = "Lies here") =>
        new("Wake <b>it</b>?", what, [("Takes", "2 min")], "Wake up", "/wake", "/back") { WaitText = "Wait", WaitAction = "/later" };

    [Fact]
    public void The_question_writes_its_words_as_text_never_as_markup()
    {
        var html = Render(Ask("<script>x()</script>"));
        Assert.DoesNotContain("<script>x()", html);
        Assert.DoesNotContain("<b>it</b>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("Wake up", html);
    }

    [Fact]
    public void The_main_button_posts_a_form_that_carries_the_token_and_the_wait_choice_posts_elsewhere()
    {
        var html = Render(Ask());
        Assert.Contains("action=\"/wake\"", html);
        Assert.Contains("tok-123", html);
        Assert.Contains("formaction=\"/later\"", html);
    }

    [Fact]
    public void An_address_of_another_server_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new WakeAsk("t", "w", [], "Go", "https://example.com/x", "/back"));
        Assert.Throws<ArgumentException>(() => WakeAsk.Waking("t", [], 0, 60, "//example.com/s", "/ok", "/c", "/r"));
    }

    [Fact]
    public void The_waking_dialog_shows_the_steps_the_meter_and_the_error_texts_hidden()
    {
        var html = Render(WakeAsk.Waking("Waking", [new WakeStep("a", "First", ApplyState.Done), new WakeStep("b", "<i>Second</i>", ApplyState.Running)], 5, 60, "/s", "/ok", "/c", "/r", ["wake_unreachable"]));
        Assert.Contains("<b-wake", html);
        Assert.Contains("data-status=\"/s\"", html);
        Assert.Contains("data-step=\"b\"", html);
        Assert.Contains("&lt;i&gt;Second", html);
        Assert.Contains("role=\"meter\"", html);
        Assert.Contains("data-err=\"wake_unreachable\"", html);
        Assert.Contains("<noscript>", html);
    }

    [Fact]
    public void The_poll_script_stops_with_the_dialog_and_writes_no_markup()
    {
        var js = Repo.Read("src", "Base.Ui", "Components", "WakeAsk", "WakeAsk.js");
        Assert.Contains("disconnectedCallback() { this.#stop(); }", js);
        Assert.Contains("if (!this.#open()) { this.#stop(); return; }", js);
        Assert.Contains("hasAttribute('open')", js);
        Assert.Contains("clearInterval", js);
        foreach (var bad in new[] { "innerHTML", "insertAdjacentHTML", "outerHTML", "document.write" }) Assert.DoesNotContain(bad, js);
    }
}
