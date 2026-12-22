using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The live terminal (decision 841): the markup (hidden, the addresses as same-origin paths, the words, the app's error texts), the refusal of any other address, the script's own checks, and the screen emulator, the pump, the input queue and the paste plan run by node
/// (js/live-terminal.test.mjs: hostile output, clamped counts, fuzz, slices, the input cap, replies, paste, addresses).
/// </summary>
public class LiveTerminalTests
{
    private static readonly (string, string)[] Words =
    [("screen.connecting", "Connecting"), ("screen.connected", "Connected"), ("screen.lost", "Lost"), ("screen.keys", "Extra keys"), ("liveterm.live", "Live"), ("liveterm.resumed", "Resumed"), ("liveterm.ended", "Ended"), ("liveterm.failed", "Failed"),
     ("liveterm.close", "End"), ("liveterm.new", "New"), ("liveterm.input", "Input"), ("liveterm.screen", "Screen"), ("liveterm.paste", "Paste"), ("liveterm.cancel", "Cancel"), ("liveterm.pasteask", "Paste {n} lines?"),
     ("liveterm.inputfull", "Full"), ("liveterm.inputlost", "Input lost"), ("app.limit", "Too many <terminals>")];

    private static string Render(IComponent c, out IReadOnlyList<string> uses)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var collected = new PageUses();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "form-token", null, collected);
        c.Write(ref h);
        uses = collected.Files;
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static LiveTerminal Part(string title = "web-1", string open = "/api/terminal/open", string api = "/api/terminal/", string live = "/api/live/terminal/") => new(title, "web-1", open, api, live);

    [Fact]
    public void It_is_written_hidden_with_the_frame_the_three_addresses_the_words_and_the_script()
    {
        var html = Render(new LiveTerminal("web-1", "web-1", "/api/terminal/open", "/api/terminal/", "/api/live/terminal/") { ErrorTexts = new Dictionary<string, string> { ["terminal_limit"] = "app.limit" } }, out var uses);
        Assert.StartsWith("<b-terminal hidden data-name=\"web-1\" data-open=\"/api/terminal/open\" data-api=\"/api/terminal/\" data-live=\"/api/live/terminal/\"", html);
        Assert.Contains("data-w-paste-ask=\"Paste {n} lines?\"", html);
        Assert.Contains("data-e-terminal-limit=\"Too many &lt;terminals&gt;\"", html);       // the app's own code, its own text, encoded
        Assert.Contains("class=\"term wait\"", html);                                          // the existing frame, in its connecting state
        Assert.Contains("data-key=\"Control\"", html);
        Assert.DoesNotContain("style=", html);
        Assert.Contains("c/LiveTerminal.js", uses);
    }

    [Fact]
    public void A_title_is_encoded()
    {
        var html = Render(Part(title: "<img src=x onerror=1>"), out _);
        Assert.DoesNotContain("<img", html);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://evil.example/x")]
    [InlineData("//evil.example/x")]
    [InlineData("/\\evil.example/x")]
    [InlineData("api/terminal/")]
    [InlineData("/api/terminal/?x=1")]
    [InlineData("/api/term inal/")]
    [InlineData("/api/\\x/")]
    [InlineData("javascript:alert(1)")]
    public void Any_address_that_is_not_a_path_of_this_server_throws_for_each_of_the_three(string bad)
    {
        Assert.Throws<ArgumentException>(() => Part(open: bad));
        Assert.Throws<ArgumentException>(() => Part(api: bad));
        Assert.Throws<ArgumentException>(() => Part(live: bad));
    }

    [Fact]
    public void The_api_and_live_base_end_with_a_slash_and_an_error_code_is_plain()
    {
        Assert.Throws<ArgumentException>(() => Part(api: "/api/terminal"));
        Assert.Throws<ArgumentException>(() => Part(live: "/api/live/terminal"));
        Assert.Throws<ArgumentException>(() => Render(new LiveTerminal("t", "n", "/o", "/a/", "/l/") { ErrorTexts = new Dictionary<string, string> { ["Bad Code"] = "app.limit" } }, out _));
    }

    [Fact]
    public void A_sample_is_the_still_frame_without_script_or_connection()
    {
        var html = Render(new LiveTerminal("web-1", "web-1", "/o", "/a/", "/l/") { SampleLines = ["$ ls"] }, out var uses);
        Assert.DoesNotContain("<b-terminal", html);
        Assert.Contains("$ ls", html);
        Assert.Empty(uses);
    }

    [Fact]
    public void The_script_checks_the_addresses_and_the_id_again_sends_the_header_and_leaves_nothing_in_the_browser()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "LiveTerminal", "LiveTerminal.js");
        var screen = Repo.Read("src", "Base.Ui", "Components", "LiveTerminal", "terminal-screen.js");
        Assert.Contains("safeAddress(this.dataset.open, location.origin)", script);
        Assert.Contains("safeAddress(this.dataset.api, location.origin)", script);
        Assert.Contains("safeAddress(this.dataset.live, location.origin)", script);
        Assert.Contains("safeId(body?.id)", script);
        Assert.Contains("encodeURIComponent(this.#id)", script);
        Assert.Contains("'X-Base': '1'", script);
        Assert.Contains("import { subscribe } from './stream.js'", script);
        Assert.Contains("const ID = /^[A-Za-z0-9_-]{1,64}$/", screen);
        // i: nothing typed or shown is logged or stored; a, j: no markup from output, no clipboard write, no link
        foreach (var text in new[] { script, screen })
        {
            Assert.DoesNotMatch(@"console\.|localStorage|sessionStorage|document\.cookie|indexedDB|innerHTML|outerHTML|insertAdjacentHTML|document\.title|window\.open|location\.(href|assign|replace)\s*=|clipboard\.write|execCommand|sendBeacon|EventSource|XMLHttpRequest|WebSocket", text);
        }
        // the review: no redirect carries typed input on, the input is the one tab stop, a composition is taken at its end, the paste question closes with its session, 16 px keeps iOS from zooming
        Assert.Contains("redirect: 'error'", script);
        Assert.Contains("this.#view.tabIndex = -1", script);
        Assert.Contains("addEventListener('compositionend'", script);
        Assert.Contains("this.#offsets.answer(next, bytes, lost)", script);
        Assert.Contains("if (this.#catching === mine) this.#catching = null", script);
        Assert.Contains("this.#replaying = body.resumed === true", script);
        foreach (var name in new[] { "#fail(text) {", "#finished(reason) {", "#lostInput() {" })
            Assert.Contains("this.#closeAsk();", script[script.IndexOf(name, StringComparison.Ordinal)..][..220]);
        Assert.Contains("font-size: 16px", Repo.Read("src", "Base.Ui", "Components", "LiveTerminal", "LiveTerminal.css"));
        // j: leaving the page stops the stream, the timers and the observer, and does not close the session
        var leave = script[script.IndexOf("disconnectedCallback()", StringComparison.Ordinal)..script.IndexOf("#el(tag", StringComparison.Ordinal)];
        Assert.Contains("this.#unsubscribe()", leave); Assert.Contains("disconnect()", leave); Assert.Contains("cancelAnimationFrame", leave); Assert.Contains("clearTimeout", leave); Assert.Contains("abort()", leave);
        Assert.DoesNotContain("'close'", leave); Assert.DoesNotContain("#end()", leave);
    }

    [Fact]
    public async Task The_screen_the_pump_the_input_queue_the_paste_plan_and_the_address_checks_pass_under_node()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the sources are still read by the tests above");
        var dir = Directory.CreateTempSubdirectory("base-live-terminal-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "LiveTerminal", "terminal-screen.js"), Path.Combine(dir.FullName, "TerminalScreen.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "live-terminal.test.mjs"), Path.Combine(dir.FullName, "live-terminal.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "live-terminal.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }
}
