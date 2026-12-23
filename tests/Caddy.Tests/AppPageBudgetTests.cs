using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Caddy.Tests;

/// <summary>
/// The budgets of the pages of the apps, the proxy's settings (default: 3 service calls, 3 trips, 100 kB), with the rows of <c>budget-seed.sql</c> behind them: 300 apps with two domains, five routes and twenty calls each (and 30 domains with 2 010 routes and a live
/// revision under them). The pages with an id in their address are asked here (the budget test of the app asks the ones with a fixed address). The median of seven warm requests is the time (a debug build and the test server: named, never a gate). Set CADDY_BUDGET_REPORT to a file
/// name to get the measured numbers of every page.
/// </summary>
public sealed partial class AppPageBudgetTests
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

    [GeneratedRegex(@"href=""(/apps\?after=[^""]+)""[^>]*rel=""next""")]
    private static partial Regex Next();

    [Fact]
    public async Task Every_page_of_the_apps_and_the_settings_keeps_its_budgets_with_300_apps_and_2010_routes()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await kit.SeedAsync("budget-seed.sql", admin.Id);
        var id = await kit.Data.ScalarAsync<Guid>("select id from app_grants order by label limit 1", default);
        var report = new List<string>();

        async Task Ask(string url, string? contains = null)
        {
            HttpResponseMessage response = null!;
            var times = new List<double>();
            for (var i = 0; i < 7; i++)
            {
                var t = Stopwatch.GetTimestamp();
                response = await kit.Client.SendAsync(kit.Get(url, admin.Token));
                _ = await response.Content.ReadAsStringAsync();
                times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            }
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(response.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{url}: X-Base-Counts or X-Base-Budget is missing");
            var (calls, trips, bytes) = (int.Parse(counts.Groups[1].Value), int.Parse(counts.Groups[2].Value), int.Parse(counts.Groups[4].Value));
            times.Sort();
            report.Add($"{url.Split('?')[0].Replace(id.ToString(), "{id}"),-28} calls={calls} trips={trips} statements={counts.Groups[3].Value} kB={bytes / 1000.0:0.0} ms={times[3]:0.0}");
            if (calls > int.Parse(budget.Groups[1].Value)) Over($"{url}: {calls} service calls, budget {budget.Groups[1]}");
            if (trips > int.Parse(budget.Groups[2].Value)) Over($"{url}: {trips} trips to the database, budget {budget.Groups[2]}");
            if (bytes > int.Parse(budget.Groups[3].Value) * 1000) Over($"{url}: {bytes} bytes of HTML, budget {budget.Groups[3]} kB");
            if (contains is not null) Assert.Contains(contains, await (await kit.Client.SendAsync(kit.Get(url, admin.Token))).Content.ReadAsStringAsync());
        }

        await Ask("/apps", contains: "App 0001");
        var next = Next().Match(await (await kit.Client.SendAsync(kit.Get("/apps", admin.Token))).Content.ReadAsStringAsync()).Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);                                                                 // twenty to a page: 300 apps are fifteen pages
        await Ask(next, contains: "App 0021");
        await Ask("/apps/new");
        await Ask($"/apps/{id}", contains: "app");
        await Ask($"/apps/{id}/edit");
        await Ask($"/apps/{id}/key");
        await Ask($"/apps/{id}/off");
        await Ask("/settings");
        await Ask("/settings/proxy");
        if (Environment.GetEnvironmentVariable("CADDY_BUDGET_REPORT") is { Length: > 0 } file) await File.WriteAllLinesAsync(file, report);
    }
}
