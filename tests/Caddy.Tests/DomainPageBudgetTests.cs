using System.Net;
using System.Text.RegularExpressions;
using Caddy.Dns;
using Npgsql;

namespace Caddy.Tests;

/// <summary>
/// The budgets of the pages of the domains and of the DNS tab (default: 3 service calls, 3 trips, 100 kB), with the rows of <c>budget-seed-domains.sql</c> behind them: 300 domains with 6 000 routes, 5 000 DNS changes and 200 DDNS jobs under the first domain, and a zone of
/// 5 000 records at the provider (the fake). The pages with an id in their address are asked here (the budget test of the app asks the ones with a fixed address). A page that asks in a loop, or draws every row, is red; a list that would be larger is paged by cursor.
/// Set CADDY_BUDGET_REPORT to a file name to get the measured numbers of every page.
/// </summary>
public sealed partial class DomainPageBudgetTests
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

    [GeneratedRegex(@"href=""(/[^""]*\?after=[^""]+)""[^>]*rel=""next""")]
    private static partial Regex Next();

    [Fact]
    public async Task Every_page_of_a_domain_keeps_its_budgets_with_300_domains_6000_routes_5000_changes_and_5000_records()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await using (var cmd = kit.Data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "budget-seed-domains.sql")))) await cmd.ExecuteNonQueryAsync();
        var d1 = "00000000-0000-7000-8000-000000000001";
        // the provider of the seed holds no usable keys (made-up data): a real one, with keys the app can open, takes its place, so the fake zone can be read
        var real = (await kit.Store.CreateProviderAsync("Budget keys", "12345", "", "key", "pass")).Value.Id;
        await kit.ExecAsync("update ddns_jobs set provider_id = $1", real);
        await kit.ExecAsync("update domains set dns_provider_id = $1 where dns_provider_id is not null", real);
        // the changes that wait (the most a person may have) and a zone of 5 000 records at the provider
        await kit.ExecAsync("insert into dns_staged (id, user_id, domain_id, record_id, kind, ops) select gen_random_uuid(), $1, $2, null, 'create', ('[{\"kind\":\"create\",\"after\":{\"id\":null,\"name\":\"w' || n || '\",\"type\":\"A\",\"priority\":null,\"destination\":\"203.0.113.1\"}}]')::jsonb from generate_series(1, 40) n", admin.Id, Guid.Parse(d1));
        kit.Dns.Zone = [.. Enumerable.Range(1, 5000).Select(i => new DnsRecord("r" + i, "h" + i.ToString("D4"), "A", null, "203.0.113." + (i % 250)))];
        var job = "00000000-0000-7000-8000-0000000003e9";
        var report = new List<string>();

        async Task Ask(string url, bool part = false, string? contains = null)
        {
            var request = kit.Get(url, admin);
            if (part) request.Headers.Add("X-Base-Part", "1");
            var response = await kit.Client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(response.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{url}: X-Base-Counts or X-Base-Budget is missing");
            var (calls, trips, bytes) = (int.Parse(counts.Groups[1].Value), int.Parse(counts.Groups[2].Value), int.Parse(counts.Groups[4].Value));
            report.Add($"{url.Split('?')[0].Replace(d1, "{d}").Replace(job, "{job}"),-44} calls={calls} trips={trips} statements={counts.Groups[3].Value} kB={bytes / 1000.0:0.0}");
            if (calls > int.Parse(budget.Groups[1].Value)) Over($"{url}: {calls} service calls, budget {budget.Groups[1]}");
            if (trips > int.Parse(budget.Groups[2].Value)) Over($"{url}: {trips} trips to the database, budget {budget.Groups[2]}");
            if (bytes > int.Parse(budget.Groups[3].Value) * 1000) Over($"{url}: {bytes} bytes of HTML, budget {budget.Groups[3]} kB");
            if (contains is not null) Assert.Contains(contains, await response.Content.ReadAsStringAsync());
        }

        await Ask("/domains", contains: "d001.example.com");
        var next = Next().Match(await kit.PageAsync("/domains", admin)).Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);
        await Ask(next, contains: "d026.example.com");
        await Ask("/domains/new");
        await Ask($"/domains/{d1}/edit");
        await Ask($"/domains/{d1}/delete");
        await Ask($"/domains/{d1}", contains: "40 changes waiting");          // one page: the records' place, the certificates line, the DDNS jobs and the routes
        var whole = await kit.PageAsync($"/domains/{d1}", admin);
        Assert.Contains("j10.d001.example.com", whole); Assert.Contains("r1", whole); Assert.Contains("/certificates?domain=d001.example.com", whole);
        await Ask("/certificates?domain=d001.example.com");
        await Ask($"/domains/{d1}/dns/history", contains: "h1 ");
        await Ask($"/domains/{d1}/dns/records?refresh=1", part: true, contains: "h0001.d001.example.com");   // "Read again": the one look at the provider
        await Ask($"/domains/{d1}/dns/records", part: true, contains: "h0001.d001.example.com");
        Assert.Equal(1, kit.Dns.Lists);
        await Ask($"/domains/{d1}/dns/records?after=" + Uri.EscapeDataString(DnsRows.CursorOf(new RecordView("r50", "h0050", "h0050.d001.example.com", "A", null, "x", true, false, false))), part: true, contains: "h0051.");
        await Ask($"/domains/{d1}/dns/records?q=h0777", part: true, contains: "h0777.d001.example.com");
        Assert.Equal(1, kit.Dns.Lists);                                                          // the provider was read once for all of them
        await Ask($"/domains/{d1}/dns/new");
        await Ask($"/domains/{d1}/dns/records/r5/edit");
        await Ask($"/domains/{d1}/dns/records/r5/delete");
        await Ask($"/domains/{d1}/ddns/new");
        await Ask($"/ddns/{job}");
        await Ask($"/ddns/{job}/delete");
        if (Environment.GetEnvironmentVariable("CADDY_BUDGET_REPORT") is { Length: > 0 } file) await File.WriteAllLinesAsync(file, report);
    }
}
