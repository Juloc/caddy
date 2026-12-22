using System.Buffers;
using System.Text;
using Base.Ui;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>The panel of a long job (decision 679): the step in words, n of m with a bar, the way on, the reason and "try again"; the refresh without script.</summary>
public class JobPanelTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);

    private static string Render(IComponent c, string language = "en")
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real[language], "tok", null, null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static JobPanel Panel(JobProgress? job) => new(job, "/result", "/start") { StepPrefix = "catalog.job.step." };

    [Fact]
    public void Running_with_total_shows_n_of_m_and_a_meter()
    {
        var html = Render(Panel(new JobProgress("running", "copy", 3, 5, null)));
        Assert.Contains("data-job=\"running\"", html);
        Assert.Contains("role=\"status\"", html);
        Assert.Contains("<p class=\"job-step\">Copying file 3 of 5</p>", html);
        Assert.Contains("role=\"meter\"", html);
        Assert.Contains("aria-valuenow=\"3\"", html);
        Assert.Contains("3 of 5", html);
        Assert.Contains("<noscript>", html);
    }

    [Fact]
    public void Running_without_total_shows_the_step_only()
    {
        var html = Render(Panel(new JobProgress("running", "check", 0, 0, null)));
        Assert.Contains("<p class=\"job-step\">The result is being checked</p>", html);
        Assert.DoesNotContain("role=\"meter\"", html);
        // no step yet: the base's own "starting"
        var start = Render(new JobPanel(new JobProgress("running", null, 0, 0, null), "/result", "/start"));
        Assert.Contains("<p class=\"job-step\">Starting</p>", start);
        Assert.Equal(1, Count(Render(Panel(new JobProgress("done", null, 0, 0, null))), "href=\"/result\""));
    }

    [Fact]
    public void No_step_falls_back_to_the_base_starting_text_whatever_the_prefix()
    {
        var html = Render(new JobPanel(new JobProgress("running", null, 2, 5, null), "/result", "/start") { StepPrefix = "catalog.job.step." });
        Assert.Contains("<p class=\"job-step\">Starting</p>", html);
    }

    [Fact]
    public void Failed_uses_err_code_else_err_failed()
    {
        var known = Render(Panel(new JobProgress("failed", null, 0, 0, "failed")));
        Assert.Contains("role=\"alert\"", known);
        Assert.Contains("data-job=\"failed\"", known);
        Assert.Contains("Something went wrong. Please try again.", known);
        Assert.Contains("href=\"/start\"", known);
        Assert.Contains("Try again", known);
        var unknown = Render(Panel(new JobProgress("failed", null, 0, 0, "no_such_error_code")));
        Assert.Contains("Something went wrong. Please try again.", unknown);
        Assert.Contains("Something went wrong. Please try again.", Render(Panel(new JobProgress("failed", null, 0, 0, null))));
        Assert.DoesNotContain("no_such_error_code", unknown);
    }

    [Fact]
    public void Unknown_state_is_gone()
    {
        foreach (var job in new JobProgress?[] { null, new JobProgress("paused", "copy", 1, 2, null) })
        {
            var html = Render(Panel(job));
            Assert.Contains("data-job=\"gone\"", html);
            Assert.Contains("no longer here", html);
            Assert.Contains("href=\"/start\"", html);
            Assert.DoesNotContain("<noscript>", html);
        }
    }

    [Fact]
    public void Then_and_retry_must_be_local()
    {
        foreach (var bad in new[] { "https://example.com/x", "//example.com/x", "javascript:alert(1)", "", "x" })
        {
            Assert.Throws<ArgumentException>(() => new JobPanel(null, bad, "/start"));
            Assert.Throws<ArgumentException>(() => new JobPanel(null, "/result", bad));
        }
        Assert.Contains("data-region=\"job\"", Render(JobPanel.Region("job", "/jobs/panel?job=1", "/api/live/jobs", null, "/result", "/start")));
        // a region without a stream would never update (no refresh on the element): refused
        Assert.Throws<ArgumentException>(() => JobPanel.Region("job", "/jobs/panel?job=1", null, null, "/result", "/start"));
        Assert.Throws<ArgumentException>(() => JobPanel.Region("job", "/jobs/panel?job=1", "", null, "/result", "/start"));
    }

    [Fact]
    public void NoScriptRefresh_is_inside_noscript_and_clamped()
    {
        Assert.Equal("<noscript><meta http-equiv=\"refresh\" content=\"3\"></noscript>", Render(new NoScriptRefresh(3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NoScriptRefresh(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NoScriptRefresh(61));
        Assert.Contains("content=\"60\"", Render(new NoScriptRefresh(60)));
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;
}
