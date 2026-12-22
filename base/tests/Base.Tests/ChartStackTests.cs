using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// A hidden layer of a stacked area chart stacks the rest again from 0 under the same scale (decision 534). The server writes what the script needs (<c>data-top</c> on the svg, <c>data-v</c> on a layer); the geometry
/// (<c>ChartStack.js</c>) is one pure function that must draw the very path the server draws, so node checks it against paths the server wrote here.
/// </summary>
public class ChartStackTests
{
    private static string Render(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "test-token", null, null);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Base.Web.Catalogue.Catalogue).Assembly);

    private static Chart Sample(int points) => new("cs", [new("A"), new("B"), new("C")], Enumerable.Range(0, points).Select(i => new ChartPoint("P" + i, [10 + i * 3, 4 + (i % 2) * 5, 2 + (i % 3)])).ToArray());

    [Fact]
    public void A_layer_carries_its_values_and_the_svg_the_top_of_the_scale_but_bars_do_not()
    {
        var html = Render(Sample(4));
        Assert.Matches(@"<svg [^>]*data-top=""\d+""", html);
        Assert.Contains("data-v=\"10,13,16,19\"", html);        // the values of the series A, in order
        Assert.Equal(3, Regex.Matches(html, "<path class=\"ch-layer [^>]*data-v=").Count);
        var bars = Render(new Chart("cb", [new("A")], [new ChartPoint("x", [3])]) { Kind = ChartKind.Bars });
        Assert.DoesNotContain("data-top", bars);
        Assert.DoesNotContain("data-v=", bars);
    }

    [Fact]
    public async Task The_script_draws_the_same_path_as_the_server_and_a_hidden_layer_lets_the_rest_sit_on_nought()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here");
        var cases = new List<object>();
        foreach (var n in new[] { 1, 2, 5 })
        {
            var html = Render(Sample(n));
            var top = double.Parse(Regex.Match(html, @"data-top=""([^""]+)""").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var layers = Regex.Matches(html, @"<path class=""ch-layer [^""]*"" data-k=""\d+"" data-v=""([^""]+)"" d=""([^""]+)""");
            cases.Add(new { top, values = layers.Select(m => m.Groups[1].Value.Split(',').Select(double.Parse).ToArray()).ToArray(), paths = layers.Select(m => m.Groups[2].Value).ToArray() });
        }
        var dir = Directory.CreateTempSubdirectory("base-chart-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "Chart", "ChartStack.js"), Path.Combine(dir.FullName, "ChartStack.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "chart-stack.test.mjs"), Path.Combine(dir.FullName, "chart-stack.test.mjs"));
            File.WriteAllText(Path.Combine(dir.FullName, "cases.json"), JsonSerializer.Serialize(cases));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "chart-stack.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }
}
