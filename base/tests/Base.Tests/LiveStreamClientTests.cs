namespace Base.Tests;

/// <summary>The client side of the live streams: back-off after a refused stream, one reload per job, no bell stream in a desk frame (node, as the other script tests).</summary>
public class LiveStreamClientTests
{
    [Fact]
    public async Task A_refused_stream_backs_off_a_job_reloads_once_and_a_desk_frame_opens_no_bell()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the sources are still read by the tests below");
        var dir = Directory.CreateTempSubdirectory("base-stream-plan-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "Script", "stream-plan.js"), Path.Combine(dir.FullName, "StreamPlan.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "stream-plan.test.mjs"), Path.Combine(dir.FullName, "stream-plan.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "stream-plan.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_scripts_use_the_plan_and_no_stream_error_reloads_the_page()
    {
        var stream = Repo.Read("src", "Base.Ui", "Components", "Script", "stream.js");
        Assert.Contains("backoffMs", stream);
        Assert.DoesNotContain("location.reload", stream);
        var notify = Repo.Read("src", "Base.Ui", "Components", "Notify", "Notify.js");
        Assert.Contains("framed()", notify);
        var job = Repo.Read("src", "Base.Ui", "Components", "JobPanel", "JobPanel.js");
        Assert.Contains("reloadOnce", job);
        Assert.Equal(1, job.Split("location.reload()").Length - 1);          // the one place, behind the guard
    }
}
