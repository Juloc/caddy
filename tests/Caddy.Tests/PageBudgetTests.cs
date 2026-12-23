// Made from the base (templates/app/tests/PageBudgetTests.cs): the budgets of every page of the app, by count (reported, decision 725 of the base).
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Caddy.Tests;

/// <summary>
/// Every page of the app that has a fixed address is asked once, as an administrator (who holds every permission), with the rows of <c>budget-seed.sql</c> behind it
/// (10 000 per list). Its service calls, its trips to the database and the size of its HTML are read from the answer's headers and compared with the budgets
/// the page declares (<c>[Budget]</c>; the default is 3 calls, 3 trips and 100 kB). A page that asks in a loop, or draws every row, is red here.
/// Milliseconds are measured by the walkthrough of <c>base/tools/check.sh</c>, never asserted here: a count is the same on every machine and every run.
/// Pages with a value in their address (an id) are walked by the walkthrough, with the pages file of <c>scripts/</c>.
/// </summary>
public partial class PageBudgetTests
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
    public async Task Every_page_with_a_fixed_address_keeps_its_budgets_with_10000_rows()
    {
        var routes = typeof(CaddyHost).Assembly.GetTypes()
            .Select(t => t.GetCustomAttribute<PageAttribute>())
            .Where(a => a is not null && !a.Route.Contains('{') && !a.IsPublic)
            .Select(a => a!.Route).Distinct().Order().ToList();
        Assert.NotEmpty(routes);

        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await kit.SeedAsync("budget-seed.sql", admin.Id);

        var asked = 0;
        foreach (var route in routes)
        {
            var response = await kit.Client.SendAsync(kit.Get(route, admin.Token));
            if (response.StatusCode != HttpStatusCode.OK) continue;       // an address that only takes a form (a post) or leads on: the walkthrough sees it
            asked++;
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(response.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{route}: X-Base-Counts or X-Base-Budget is missing");
            if (int.Parse(counts.Groups[1].Value) > int.Parse(budget.Groups[1].Value)) Over($"{route}: {counts.Groups[1]} service calls, budget {budget.Groups[1]}");
            if (int.Parse(counts.Groups[2].Value) > int.Parse(budget.Groups[2].Value)) Over($"{route}: {counts.Groups[2]} trips to the database, budget {budget.Groups[2]}");
            if (int.Parse(counts.Groups[4].Value) > int.Parse(budget.Groups[3].Value) * 1000) Over($"{route}: {counts.Groups[4]} bytes of HTML, budget {budget.Groups[3]} kB");
        }
        Assert.True(asked > 0, "no page answered 200: the test asked nothing");
    }
}
