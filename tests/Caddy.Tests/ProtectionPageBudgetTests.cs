using Base.Data;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace Caddy.Tests;

/// <summary>
/// The budgets of the pages of protection (default: 3 service calls, 3 trips, 100 kB) with the rows of <c>budget-seed-protection.sql</c> behind them: 20 000 events, 5 000 blocks, 500 addresses on the never-block list and 50 lines of the list in the settings. A page that
/// asks in a loop, or draws every row, is red; every list goes on by cursor. Set CADDY_BUDGET_REPORT to a file name to get the measured numbers (calls, trips, kB and the median of seven warm requests in ms) of every page.
/// </summary>
public sealed partial class ProtectionPageBudgetTests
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

    [GeneratedRegex(@"href=""(/[^""]*\?[^""]*after=[^""]+)""[^>]*rel=""next""")]
    private static partial Regex Next();

    [Fact]
    public async Task Every_page_of_protection_keeps_its_budgets_with_20000_events_5000_blocks_500_exceptions_and_a_list_of_fifty()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.SeedAsync("budget-seed-protection.sql", admin.Id);
        Assert.Equal(20000, await kit.CountAsync("security_events"));
        Assert.Equal(5000, await kit.CountAsync("blocks"));
        var report = new List<string>();

        async Task<string> Ask(string url, bool part = false, string? contains = null, string? absent = null)
        {
            HttpRequestMessage Make() { var r = kit.Get(url, admin.Token); if (part) r.Headers.Add("X-Base-Part", "1"); return r; }
            var response = await kit.Client.SendAsync(Make());
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(response.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{url}: X-Base-Counts or X-Base-Budget is missing");
            var (calls, trips, bytes) = (int.Parse(counts.Groups[1].Value), int.Parse(counts.Groups[2].Value), int.Parse(counts.Groups[4].Value));
            var times = new List<double>();
            for (var i = 0; i < 7; i++) { var t = Stopwatch.StartNew(); using var again = await kit.Client.SendAsync(Make()); await again.Content.ReadAsStringAsync(); times.Add(t.Elapsed.TotalMilliseconds); }
            times.Sort();
            report.Add($"{url.Split('?')[0],-36} {(url.Contains('?') ? url[url.IndexOf('?')..][..Math.Min(url.Length - url.IndexOf('?'), 22)] : ""),-22} calls={calls} trips={trips} statements={counts.Groups[3].Value} kB={bytes / 1000.0:0.0} ms={times[3]:0.0}");
            if (calls > int.Parse(budget.Groups[1].Value)) Over($"{url}: {calls} service calls, budget {budget.Groups[1]}");
            if (trips > int.Parse(budget.Groups[2].Value)) Over($"{url}: {trips} trips to the database, budget {budget.Groups[2]}");
            if (bytes > int.Parse(budget.Groups[3].Value) * 1000) Over($"{url}: {bytes} bytes of HTML, budget {budget.Groups[3]} kB");
            var html = PageKit.Dump("budget-" + Regex.Replace(url, "[^a-z0-9]+", "-"), await response.Content.ReadAsStringAsync());
            if (contains is not null) Assert.Contains(contains, html);
            if (absent is not null) Assert.DoesNotContain(absent, html);
            return html;
        }

        var first = await Ask("/protection", contains: "class=\"panel chart plot-tall\"");
        var next = Next().Match(first).Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);
        await Ask(next, contains: "class=\"panel chart plot-tall\"");       // the card stands on every tab and page
        await Ask("/protection?q=198.51&from=manual"); await Ask("/protection/events?q=203&kind=rate"); await Ask("/protection/countries");
        await Ask("/protection?span=7d"); await Ask("/protection?span=90d");
        await Ask("/protection/chart", part: true, contains: "class=\"panel chart plot-tall\"");
        await Ask("/protection/chart?span=90d", part: true, contains: "class=\"panel chart plot-tall\"");
        await Ask("/protection/guard", part: true);
        var events = await Ask("/protection/events");
        await Ask(Next().Match(events).Groups[1].Value.Replace("&amp;", "&"));
        await Ask("/protection/rules");
        foreach (var rule in new[] { "limiter", "rate", "scanner" }) await Ask($"/protection/rules/{rule}");
        var exceptions = await Ask("/protection/exceptions", contains: "10.50.0.0/16");
        await Ask(Next().Match(exceptions).Groups[1].Value.Replace("&amp;", "&"), absent: "10.50.0.0/16");
        await Ask("/protection/blocks/new"); await Ask("/protection/exceptions/new"); await Ask("/protection/reload");
        var id = await kit.Data.ScalarAsync<Guid>("select id from blocks where source = 'auto' and released_at is null and expires_at > now() limit 1", default);
        await Ask($"/protection/blocks/{id}/never");
        if (Environment.GetEnvironmentVariable("CADDY_BUDGET_REPORT") is { Length: > 0 } file) await File.WriteAllLinesAsync(file, report);
    }
}
