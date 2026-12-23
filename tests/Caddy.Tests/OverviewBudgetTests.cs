using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The overview, the statistics and their parts against the budgets (3 calls, 3 trips, 100 kB, PERF-01) with the rows of <c>budget-seed.sql</c> behind them (10 000 blocks, 10 000 events of the guard, 2 000 certificate checks, 10 000 providers, 30 domains with
/// 2 010 routes, 300 revisions and the jobs). The page budget test of the app asks the pages with a fixed address; the parts are not pages, so they are asked here the way the loader asks them. A count is the same on every machine: the milliseconds are only
/// written down (to the file named by CADDY_BUDGET_OUT when it is set), never asserted.
/// </summary>
public partial class OverviewBudgetTests
{
    /// <summary>A page over its budget is reported, not red (decision 725 of the base): check.sh prints these lines as warnings.</summary>
    private static void Over(string line)
    {
        Console.WriteLine("budget over: " + line);
        if (Environment.GetEnvironmentVariable("BASE_BUDGET_REPORT") is { Length: > 0 } report) File.AppendAllLines(report, [line]);
    }

    [GeneratedRegex(@"calls=(\d+), trips=(\d+), statements=(\d+), bytes=(\d+)")]
    private static partial Regex Counts();

    [GeneratedRegex(@"calls=(\d+), trips=(\d+), kb=(\d+)")]
    private static partial Regex Budget();

    [Fact]
    public async Task The_overview_the_statistics_and_their_parts_keep_the_budgets_with_the_bulk_rows()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        await kit.SeedAsync("budget-seed.sql", admin.Id);
        var rows = new List<string>();
        string[] urls = ["/overview", "/overview/head", "/overview/chart", "/overview/requests", "/overview/recent", "/overview/tiles", "/statistics", "/statistics?span=30d&host=bulk01.example.com", "/statistics/view", "/statistics/view?span=all"];
        foreach (var url in urls)
        {
            var part = url.StartsWith("/overview/") || url.StartsWith("/statistics/view");
            var times = new List<double>();
            HttpResponseMessage? last = null; string html = "";
            for (var i = 0; i < 8; i++)
            {
                var sw = Stopwatch.StartNew();
                var (response, body) = part ? await kit.PartAsync(url, admin) : await kit.VisitAsync(url, admin);
                sw.Stop();
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                if (i > 0) times.Add(sw.Elapsed.TotalMilliseconds);                          // the first is cold (the caches of the proxy's view, the statistics file)
                last = response; html = body;
            }
            times.Sort();
            var counts = Counts().Match(last!.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(last.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{url}: X-Base-Counts or X-Base-Budget is missing");
            int calls = int.Parse(counts.Groups[1].Value), trips = int.Parse(counts.Groups[2].Value);
            long bytes = long.Parse(counts.Groups[4].Value);
            if (calls > int.Parse(budget.Groups[1].Value)) Over($"{url}: {calls} service calls, budget {budget.Groups[1]}");
            if (trips > int.Parse(budget.Groups[2].Value)) Over($"{url}: {trips} trips to the database, budget {budget.Groups[2]}");
            if (bytes > int.Parse(budget.Groups[3].Value) * 1000) Over($"{url}: {bytes} bytes, budget {budget.Groups[3]} kB");
            rows.Add($"{url,-52} calls {calls}  trips {trips}  {bytes / 1000.0,6:F1} kB  median {times[times.Count / 2],6:F1} ms");
        }
        if (Environment.GetEnvironmentVariable("CADDY_BUDGET_OUT") is { Length: > 0 } file) await File.WriteAllTextAsync(file, string.Join('\n', rows));
        Console.WriteLine(string.Join('\n', rows));
    }
}
