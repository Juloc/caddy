using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Caddy.Protection;
using Caddy.Statistics;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The pages of Protection on 1.0 (the 0.x tests below the endpoints stay: BlockTests, ProtectionTests; these go through the pages with the browser's own forms and no script): permission on every page and every post, the blocks with their numbers, their cursor and their
/// bulk release, the block by hand with every rule of blocking at its place (the address the person uses now, the owner's, the never-block list, a block that exists), the suggestions, the events, the rules with each wrong number at its field, and the exceptions.
/// </summary>
public class ProtectionPageTests
{
    private const string Id1 = "00000000-0000-7000-8000-000000000001";

    private static readonly string[] Pages =
    [
        "/protection", "/protection?span=7d", "/protection/suggestions", "/protection/events", "/protection/rules", "/protection/rules/limiter", "/protection/rules/scanner", "/protection/lists", "/protection/countries",
        "/protection/exceptions", "/protection/exceptions/new", "/protection/exceptions/own", "/protection/proxies", "/protection/gateways", "/protection/blocks/new", "/protection/reload", $"/protection/blocks/{Id1}/never", "/protection/chart", "/protection/guard",
    ];

    private static readonly string[] Posts =
    [
        "/protection/blocks/new", $"/protection/blocks/{Id1}/release", $"/protection/blocks/{Id1}/never", "/protection/blocks/bulk", "/protection/reload", "/protection/exceptions/new", "/protection/exceptions/own", "/protection/proxies", "/protection/gateways", "/protection/exceptions/remove",
        "/protection/rules/limiter", "/protection/rules/rate", $"/protection/rules/{RuleId(1)}/active", "/protection/lists", "/protection/lists/refresh", "/protection/countries",
    ];

    private static string Flat(string html) => Regex.Replace(PageKit.Plain(html), @"\s+", " ");

    private static string RuleId(int n) => new[] { "", "limiter", "rate", "errors", "scanner", "agent" }[n];       // the rules are named in the address, not numbered

    private static async Task BlockAsync(AppKit kit, string address, string source = "manual", string? rule = null, int[]? numbers = null, int minutes = 60, Guid? id = null, bool forever = false, int createdMinutesAgo = 5)
    {
        await kit.Data.ExecAsync("insert into blocks (id, address, reason, source, rule, rule_numbers, created_at, expires_at, actor_name) values ($1, $2::inet, $3, $4, $5, $6, now() - $7 * interval '1 minute', $8, 'Test Admin')", default,
            id ?? Guid.CreateVersion7(), address, rule is null ? "a reason of the test" : "rule", source, rule, numbers ?? [], createdMinutesAgo, forever ? new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero) : DateTimeOffset.UtcNow.AddMinutes(minutes));
    }

    private static Task EventAsync(AppKit kit, string kind, string address, DateTimeOffset at, string host = "app.example.com", int? retry = null) =>
        kit.Data.ExecAsync("insert into security_events (at, kind, address, host, endpoint, reason, retry_after) values ($1, $2, $3::inet, $4, '/x', 'r', $5)", default, at, kind, address, host, retry);

    [Fact]
    public void The_defaults_the_rule_forms_show_are_the_ones_the_proxy_runs_with_when_nothing_is_stored()
    {
        var read = Caddy.Proxy.ProxySettingRules.Read(new Dictionary<string, string>());
        var fields = Caddy.Pages.RuleDef.All.SelectMany(r => r.Numbers).ToDictionary(n => n.Key, n => n.Default.ToString());
        Assert.Equal((read.GuardRequests.ToString(), read.GuardBurst.ToString(), read.GuardWindow), (fields["guard.requests"], fields["guard.burst"], Caddy.Pages.RuleDef.WindowDefault));
        var protection = ProtectionSettings.Read(new Dictionary<string, string>());
        Assert.Equal((protection.Rules.RatePerMinute.ToString(), protection.Rules.RateMinutes.ToString(), protection.Rules.ErrorsMinRequests.ToString(), protection.Rules.ErrorsPercent.ToString(), protection.Rules.ScannerHits.ToString(), protection.Rules.AgentMinRequests.ToString()),
            (fields["protection.rate.perMinute"], fields["protection.rate.minutes"], fields["protection.errors.minRequests"], fields["protection.errors.percent"], fields["protection.scanner.hits"], fields["protection.agent.minRequests"]));
    }

    [Fact]
    public async Task Every_page_and_every_post_of_protection_demands_the_permission_and_a_session()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var other = await kit.OtherAsync();
        foreach (var url in Pages)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);                  // another role: nothing is shown
            var anon = (await kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, admin)).Response.StatusCode);
        }
        foreach (var url in Posts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync(url, other, ("go", "1"))).Response.StatusCode);       // another role: refused before anything is read or changed
            var anon = (await kit.PostAsync(url, null, ("go", "1"))).Response.StatusCode;                                      // no session: refused before anything is read
            Assert.True(anon is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther, $"{url} without a session answered {anon}");
        }
        Assert.Equal(0, await kit.CountAsync("blocks"));                                                                         // nothing of it changed anything
        // a post of the administrator without the token of the session is refused too (SEC-04)
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/protection/blocks/new", admin with { FormToken = "wrong" }, ("address", "198.51.100.9"), ("reason", "x"), ("minutes", "15"))).Response.StatusCode);
        Assert.Equal(0, await kit.CountAsync("blocks"));
    }

    [Fact]
    public async Task The_first_tab_shows_the_numbers_of_the_span_the_blocks_with_their_buttons_and_the_limiters_own_refusals_and_works_without_script()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var auto = Guid.CreateVersion7(); var manual = Guid.CreateVersion7(); var forever = Guid.CreateVersion7();
        await BlockAsync(kit, "198.51.100.10", "auto", "scanner", [7, 0], 10, auto);
        await BlockAsync(kit, "198.51.100.11", id: manual, minutes: 120);
        await BlockAsync(kit, "198.51.100.12", id: forever, forever: true);
        await kit.Data.ExecAsync("insert into blocks (id, address, reason, source, created_at, expires_at, released_at) values ($1, '198.51.100.13'::inet, 'released', 'manual', now(), now() + interval '1 hour', now())", default, Guid.CreateVersion7());   // a released block is none
        var now = DateTimeOffset.UtcNow;
        // today: 3 refused over the rate limit (429), 2 because blocked (403) and 1 from a list (403); eight days ago: one more of each, which only the longer spans count
        for (var i = 0; i < 3; i++) await EventAsync(kit, "rate_limit", "203.0.113.5", now.AddSeconds(-3 - i));
        await EventAsync(kit, "blocked", "203.0.113.6", now.AddSeconds(-4), retry: 600);        // the limiter's own escalation, still running
        await EventAsync(kit, "blocked", "203.0.113.7", now.AddSeconds(-5), retry: 1);          // one that ended already
        await EventAsync(kit, "list_block", "203.0.113.8", now.AddSeconds(-6));
        await EventAsync(kit, "rate_limit", "203.0.113.5", now.AddDays(-8)); await EventAsync(kit, "list_block", "203.0.113.8", now.AddDays(-8));

        var (response, html) = await kit.VisitAsync("/protection", admin);
        PageKit.Dump("protection", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1 class=\"page-title\">Protection</h1>", html);
        var plain = Flat(html);
        Assert.Contains("3 Active blocks", plain);
        Assert.Contains("3 Refused: blocked", plain);                                                  // 403: two "blocked" and the list block of today
        Assert.Contains("3 Refused: over the rate limit", plain);                                      // 429
        Assert.Contains("href=\"/protection#suggestions\"", html);
        // the four tabs are links to pages of their own; the span is a choice in the address
        foreach (var tab in new[] { "/protection/events", "/protection/rules", "/protection/exceptions" }) Assert.Contains($"href=\"{tab}\"", html);
        Assert.Contains("href=\"/protection?span=30d\"", html);
        Assert.Contains("class=\"panel chart\"", html);                                                  // the chart and the proxy's guard are in the page
        Assert.Matches("The proxy runs the guard|could not be checked|has no guard", html);
        // the blocks: each has its release button (a form that posts), an automatic one the way to "never block again", and a box for the bulk release
        foreach (var id in new[] { auto, manual, forever }) Assert.Contains($"action=\"/protection/blocks/{id}/release\"", html);
        Assert.Contains($"href=\"/protection/blocks/{auto}/never\"", html);
        Assert.DoesNotContain($"/protection/blocks/{manual}/never", html);
        Assert.DoesNotContain("198.51.100.13", html);
        Assert.Contains("action=\"/protection/blocks/bulk\"", html);
        Assert.Contains("name=\"do\" value=\"release\"", html);
        Assert.Contains("7 requests for paths that only scanners ask for", plain);                     // an automatic block says which rule and what it saw, with its numbers
        Assert.Contains("a reason of the test", plain);
        Assert.Contains("no end", plain);                                                              // a block for ever has none
        // the addresses the limiter itself refuses now: the running escalation is listed, the one that ended is not
        Assert.Contains("203.0.113.6", html); Assert.DoesNotContain("203.0.113.7</span>", html.Replace("203.0.113.7</span></li>", "x"));
        Assert.Contains("href=\"/protection/reload\"", html);
        Assert.DoesNotContain("<script", System.Text.RegularExpressions.Regex.Replace(html,   // nothing is written into the page: only linked modules, and the base's "*.first.js" files that must run before the first paint
            "<script type=\"module\" src=\"[^\"]+\"></script>|<script src=\"/a/[^\"]+\\.first\\.js\"></script>", ""), StringComparison.Ordinal);

        // a longer span counts the older events too; an unknown span is today
        var week = Flat((await kit.VisitAsync("/protection?span=30d", admin)).Html);
        Assert.Contains("4 Refused: blocked", week); Assert.Contains("4 Refused: over the rate limit", week);
        Assert.Contains("3 Refused: blocked", Flat((await kit.VisitAsync("/protection?span=forever", admin)).Html));
    }

    [Fact]
    public async Task The_blocks_go_on_by_cursor_twenty_five_to_a_page_and_the_last_page_has_no_link()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        for (var i = 1; i <= 60; i++) await BlockAsync(kit, "198.51.100." + i, minutes: 10 + i);
        var brief = (await kit.VisitAsync("/protection", admin)).Html;
        Assert.Equal(5, Regex.Matches(brief, "action=\"/protection/blocks/[0-9a-f-]+/release\"").Count);          // the first page shows five rows and the way to all of them
        Assert.Contains("Show all (60)", Flat(brief)); Assert.Contains("href=\"/protection?all=1\"", brief); Assert.DoesNotContain("rel=\"next\"", brief);
        var first = (await kit.VisitAsync("/protection?all=1", admin)).Html;
        Assert.Equal(25, Regex.Matches(first, "action=\"/protection/blocks/[0-9a-f-]+/release\"").Count);
        Assert.Contains("198.51.100.1<", first); Assert.DoesNotContain("198.51.100.26<", first);          // the soonest to end come first
        var next = Regex.Match(first, "href=\"(/protection\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);
        var second = (await kit.VisitAsync(next, admin)).Html;
        Assert.Contains("198.51.100.26<", second); Assert.DoesNotContain("198.51.100.25<", second);
        Assert.DoesNotContain("pr-limiter", second);                                                   // the head belongs to the first page only
        Assert.DoesNotContain("class=\"panel chart\"", second);
        var third = Regex.Match(second, "href=\"(/protection\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var last = (await kit.VisitAsync(third, admin)).Html;
        Assert.Contains("198.51.100.60<", last);
        Assert.DoesNotContain("rel=\"next\"", last);
        Assert.Contains("60 Active blocks", Flat((await kit.VisitAsync("/protection", admin)).Html));
        // a cursor that is none of ours is the first page, not an error
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/protection?after=not-a-cursor", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task A_release_ends_the_block_leads_back_where_the_person_was_and_the_bulk_release_takes_all_chosen_and_drops_what_is_not_an_id()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToArray();
        for (var i = 0; i < 5; i++) await BlockAsync(kit, "198.51.100." + (20 + i), id: ids[i]);
        var (one, _) = await kit.PostAsync($"/protection/blocks/{ids[0]}/release", admin, ("go", "1"), ("next", "/protection?span=7d"));
        Assert.Equal(HttpStatusCode.SeeOther, one.StatusCode);
        Assert.Equal("/protection?span=7d", PageKit.Location(one));
        Assert.True(await kit.Data.ScalarAsync<bool>("select released_at is not null from blocks where id = $1", default, ids[0]));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/protection/blocks/{ids[0]}/release", admin, ("go", "1"))).Response.StatusCode);   // released already
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/protection/blocks/{Guid.NewGuid()}/release", admin, ("go", "1"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.VisitAsync($"/protection/blocks/{ids[1]}/release", admin)).Response.StatusCode);
        Assert.Equal("/protection", PageKit.Location((await kit.PostAsync($"/protection/blocks/{ids[1]}/release", admin, ("go", "1"), ("next", "https://evil.example/"))).Response));   // only a path of this server

        // the bulk release: the chosen rows (a row that is none is dropped), all of them or none
        var (bulk, _) = await kit.PostAsync("/protection/blocks/bulk", admin, ("do", "release"), ("id", ids[2].ToString()), ("id", ids[3].ToString()), ("id", "not-an-id"), ("id", Guid.Empty.ToString()), ("id", ids[2].ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, bulk.StatusCode);
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from blocks where released_at is null", default));       // the fifth is the only one left
        Assert.Equal("/protection", PageKit.Location((await kit.PostAsync("/protection/blocks/bulk", admin, ("do", "release"))).Response));            // none chosen: nothing
        Assert.Equal("/protection", PageKit.Location((await kit.PostAsync("/protection/blocks/bulk", admin, ("do", "explode"), ("id", ids[4].ToString()))).Response));   // an action it does not know: nothing
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from blocks where released_at is null", default));
    }

    [Fact]
    public async Task A_block_by_hand_names_every_wrong_field_and_every_rule_of_blocking_stays_the_servers()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var form = (await kit.VisitAsync("/protection/blocks/new?address=198.51.100.77&reason=scanner%3A+5&minutes=360", admin)).Html;     // a suggestion leads here with the form filled in
        Assert.Contains("value=\"198.51.100.77\"", form); Assert.Contains("value=\"scanner: 5\"", form);
        Assert.Matches("<option value=\"360\" selected", form);
        Assert.Contains("<option value=\"forever\"", form);

        // wrong input at its own fields: all at once, nothing stored
        var (bad, badHtml) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "not an address"), ("reason", ""), ("minutes", "15"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("id=\"f-address\"", badHtml); Assert.Matches("field-error|class=\"error", badHtml);
        Assert.Equal(2, Regex.Matches(badHtml, "aria-invalid=\"true\"").Count);                      // the address and the reason, both named
        Assert.Contains("value=\"not an address\"", badHtml);                                         // what was typed is kept
        Assert.Equal(0, await kit.CountAsync("blocks"));
        var (length, _) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "198.51.100.9"), ("reason", "x"), ("minutes", "9999999"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, length.StatusCode);
        var (word, _) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "198.51.100.9"), ("reason", "x"), ("minutes", "soon"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, word.StatusCode);
        Assert.Equal(0, await kit.CountAsync("blocks"));

        // the address the person is using right now: 192.0.2.7 in these tests (c.Client.Ip, as the proxy headers resolve it)
        var (self, selfHtml) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "192.0.2.7"), ("reason", "oops"), ("minutes", "15"));
        Assert.True(self.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict, self.StatusCode.ToString());
        Assert.Contains("This is the address you are using now. Blocking it would lock you out.", selfHtml);
        Assert.Equal(0, await kit.CountAsync("blocks"));
        // an address on the fixed list, an exception, the list in the settings: never blocked
        await kit.Data.ExecAsync("insert into fixed_addresses (key, note) values ('198.51.100.40', 'home')", default);
        await kit.Data.ExecAsync("insert into block_trusted (address, note) values ('198.51.100.41'::inet, 'friend')", default);
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('protection.allowlist', '[\"198.51.100.0/28\"]'::jsonb)", default);
        foreach (var (address, text) in new[] { ("198.51.100.40", "fixed list of own addresses"), ("198.51.100.41", "never blocked"), ("198.51.100.5", "one of your own addresses") })
        {
            var (refused, html) = await kit.PostAsync("/protection/blocks/new", admin, ("address", address), ("reason", "x"), ("minutes", "15"));
            Assert.True(refused.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict, $"{address}: {refused.StatusCode}");
            Assert.Contains(text, html);
        }
        Assert.Equal(0, await kit.CountAsync("blocks"));

        // a good block, for a time and for ever; the same address twice is refused
        var (ok, _) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "198.51.100.77"), ("reason", "scanner"), ("minutes", "360"));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode); Assert.Equal("/protection", PageKit.Location(ok));
        var row = (await kit.Data.QueryAsync("select source, reason, expires_at - created_at, actor_name from blocks", r => (r.GetString(0), r.GetString(1), r.GetTimeSpan(2), r.GetString(3)), default)).Single();
        Assert.Equal(("manual", "scanner", "Test Admin"), (row.Item1, row.Item2, row.Item4));
        Assert.InRange(row.Item3.TotalMinutes, 359.9, 360.1);
        var (dup, dupHtml) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "198.51.100.77"), ("reason", "again"), ("minutes", "15"));
        Assert.True(dup.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);
        Assert.Contains("blocked already", dupHtml);
        var (ever, _) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "2001:db8::5"), ("reason", "for good"), ("minutes", "forever"));
        Assert.Equal(HttpStatusCode.SeeOther, ever.StatusCode);
        Assert.True(await kit.Data.ScalarAsync<bool>("select expires_at >= '9999-01-01' from blocks where address = '2001:db8::/64'::inet", default));   // an IPv6 block is its /64 key (P3)
        Assert.Contains("no end", Flat((await kit.VisitAsync("/protection", admin)).Html));
    }

    [Fact]
    public async Task Never_block_this_address_again_asks_first_then_releases_the_block_and_keeps_the_address_out()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var id = Guid.CreateVersion7();
        await BlockAsync(kit, "198.51.100.30", "auto", "rate", [500, 3], id: id);
        var (response, html) = await kit.VisitAsync($"/protection/blocks/{id}/never", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("198.51.100.30", html);                                                       // the question names the address
        Assert.Equal(0, await kit.CountAsync("block_trusted"));                                      // a get changes nothing
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/protection/blocks/{Guid.NewGuid()}/never", admin)).Response.StatusCode);
        var (done, _) = await kit.PostAsync($"/protection/blocks/{id}/never", admin, ("go", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal(1, await kit.CountAsync("block_trusted"));
        Assert.True(await kit.Data.ScalarAsync<bool>("select released_at is not null from blocks where id = $1", default, id));
        // and now it cannot be blocked by hand either
        var (again, againHtml) = await kit.PostAsync("/protection/blocks/new", admin, ("address", "198.51.100.30"), ("reason", "x"), ("minutes", "15"));
        Assert.True(again.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);
        Assert.Contains("never blocked", againHtml);
    }

    [Fact]
    public async Task The_events_come_newest_first_ten_to_a_page_with_what_they_were()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 60; i++) await EventAsync(kit, i % 3 == 0 ? "rate_limit" : i % 3 == 1 ? "blocked" : "list_block", "203.0.113." + (i + 1), now.AddMinutes(-i), host: "host" + i + ".example.com");
        var first = (await kit.VisitAsync("/protection/events", admin)).Html;
        Assert.Equal(10, Regex.Matches(first, "<tr class=\"t-row").Count);
        Assert.Contains("203.0.113.1<", first); Assert.DoesNotContain("203.0.113.11<", first);
        Assert.Contains("over the rate limit", Flat(first)); Assert.Contains("refused: blocked", Flat(first));
        var next = Regex.Match(first, "href=\"(/protection/events\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var second = (await kit.VisitAsync(next, admin)).Html;
        Assert.Contains("203.0.113.11<", second); Assert.DoesNotContain("203.0.113.10<", second);
        var last = second;
        for (var page = 3; page <= 6; page++) last = (await kit.VisitAsync(Regex.Match(last, "href=\"(/protection/events\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&"), admin)).Html;
        Assert.Contains("203.0.113.60<", last); Assert.DoesNotContain("rel=\"next\"", last);
        // two events of the same moment are not lost at a page border
        await kit.Data.ExecAsync("delete from security_events", default);
        for (var i = 0; i < 30; i++) await EventAsync(kit, "rate_limit", "203.0.113." + (i + 1), now);
        var seen = new HashSet<string>(); var url = "/protection/events";
        while (url is not null)
        {
            var html = (await kit.VisitAsync(url, admin)).Html;
            foreach (Match m in Regex.Matches(html, "203\\.0\\.113\\.\\d+<")) seen.Add(m.Value);
            var link = Regex.Match(html, "href=\"(/protection/events\\?after=[^\"]+)\"");
            url = link.Success ? link.Groups[1].Value.Replace("&amp;", "&") : null;
        }
        Assert.Equal(30, seen.Count);
        await kit.Data.ExecAsync("delete from security_events", default);
        Assert.Contains("No events yet", Flat((await kit.VisitAsync("/protection/events", admin)).Html));
    }

    [Fact]
    public async Task The_chart_is_a_part_of_its_own_per_hour_of_today_and_per_day_of_a_span()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var now = DateTimeOffset.UtcNow;
        await EventAsync(kit, "rate_limit", "203.0.113.1", now.AddSeconds(-5)); await EventAsync(kit, "list_block", "203.0.113.2", now.AddSeconds(-6)); await EventAsync(kit, "blocked", "203.0.113.3", now.AddDays(-2));
        await EventAsync(kit, "other", "203.0.113.4", now);                                          // another kind is no refused request
        var (today, html) = await kit.PartAsync("/protection/chart", admin);
        Assert.Equal(HttpStatusCode.OK, today.StatusCode);
        Assert.Contains("class=\"panel chart\"", html);
        Assert.Contains("Refused requests per hour", html);
        Assert.Contains($"{now.UtcDateTime.Hour + 1} values", Flat(html));     // one point per hour up to the hour that runs
        var span = (await kit.PartAsync("/protection/chart?span=7d", admin)).Html;
        Assert.Contains("Refused requests per day", span);
        Assert.Contains("7 values", Flat(span));
        Assert.Equal(HttpStatusCode.OK, (await kit.PartAsync("/protection/chart?span=nonsense", admin)).Response.StatusCode);   // an unknown span is today
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PartAsync("/protection/chart", await kit.OtherAsync())).Response.StatusCode);
    }

    [Fact]
    public async Task What_the_lists_and_the_countries_refused_is_in_the_chart_as_layers_of_their_own_and_in_the_number_of_blocked_requests()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var now = DateTimeOffset.UtcNow; var hour = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.UtcDateTime.Hour), TimeSpan.Zero);
        await EventAsync(kit, "blocked", "203.0.113.3", now.AddSeconds(-5));
        await kit.Data.ExecAsync("insert into refused_counts (hour, rule, key, requests) values ($1, 'list', 'drop', 4), ($1, 'list', 'firehol', 3), ($1, 'country', 'CN', 5), ($2, 'country', 'CN', 7), ($3, 'country', '??', 1)", default, hour, hour.AddDays(-2), hour.AddDays(-20));
        var chart = (await kit.PartAsync("/protection/chart", admin)).Html;
        foreach (var layer in new[] { "over the rate limit", "blocked addresses", "block lists", "countries" }) Assert.Contains(layer, Flat(chart));
        Assert.Contains("block lists: 7 in total", Flat(chart)); Assert.Contains("countries: 5 in total", Flat(chart));
        var week = Flat((await kit.PartAsync("/protection/chart?span=7d", admin)).Html);
        Assert.Contains("countries: 12 in total", week); Assert.Contains("block lists: 7 in total", week);
        var quarter = Flat((await kit.PartAsync("/protection/chart?span=90d", admin)).Html);
        Assert.Contains("countries: 13 in total", quarter);
        Assert.Contains("13 Refused: blocked", Flat((await kit.VisitAsync("/protection", admin)).Html));                       // 1 (guard) + 7 (lists) + 5 (countries) of today
    }

    [Fact]
    public async Task The_guard_bar_says_when_the_proxy_cannot_be_read()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.PartAsync("/protection/guard", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("class=\"notice\"", html);
        Assert.Contains("could not be read", Flat(html));
    }

    [Fact]
    public async Task A_rule_that_only_suggests_lists_its_addresses_with_the_form_to_block_them_filled_in()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var protection = kit.App.Services.GetRequiredService<ProtectionService>();
        var now = DateTimeOffset.UtcNow;
        protection.Count(Enumerable.Range(0, 6).Select(_ => new AccessEvent(now, "198.51.100.50", "app.example.com", "GET", "/.env", "/.env", 404, 0, 1, "curl", "")).ToList(), null);
        var found = await protection.EvaluateAsync(default);
        Assert.Contains(found, s => s.Address == "198.51.100.50");
        var html = (await kit.VisitAsync("/protection", admin)).Html;
        PageKit.Dump("protection-suggestions", html);
        Assert.Contains("198.51.100.50", html);
        Assert.Matches("href=\"/protection/blocks/new\\?address=198\\.51\\.100\\.50&amp;reason=[^\"]+&amp;minutes=15\"", html);   // the first rule's own length, the rule's sentence as the reason
        Assert.Contains("1 Open suggestions", Flat((await kit.VisitAsync("/protection", admin)).Html));
        // nothing is blocked by looking
        Assert.Equal(0, await kit.CountAsync("blocks"));
        await kit.Data.ExecAsync("insert into block_trusted (address, note) values ('198.51.100.50'::inet, 'x')", default);
        await protection.EvaluateAsync(default);                                                       // an exception is never suggested
        Assert.Contains("No suggestions", Flat((await kit.VisitAsync("/protection", admin)).Html));
    }

    [Fact]
    public async Task The_rules_show_their_numbers_switch_with_a_form_and_are_saved_with_each_wrong_value_at_its_field()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var list = (await kit.VisitAsync("/protection/rules", admin)).Html;
        PageKit.Dump("protection-rules", list);
        var plain = Flat(list);
        Assert.Contains("More than 300 requests per minute, up to 60 at once", plain);
        Assert.Contains("More than 400 requests a minute for 3 minutes", plain);
        Assert.Contains("At least 40 requests, 80 % of them errors", plain);
        Assert.Contains("5 requests for paths only scanners ask for", plain);
        Assert.Contains("suggest", plain);
        foreach (var n in new[] { 1, 2, 3, 4, 5 }) Assert.Contains($"action=\"/protection/rules/{RuleId(n)}/active\"", list);
        foreach (var key in new[] { "limiter", "rate", "errors", "scanner", "agent" }) Assert.Contains($"href=\"/protection/rules/{key}\"", list);

        // the switch of a row: the rule goes off, and back
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/protection/rules/{RuleId(2)}/active", admin, ("active", "0"), ("next", "/protection/rules"))).Response.StatusCode);
        Assert.Equal("false", await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'protection.rate.enabled'", default));
        await kit.PostAsync($"/protection/rules/{RuleId(2)}/active", admin, ("active", "1"));
        Assert.Equal("true", await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'protection.rate.enabled'", default));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync("/protection/rules/nosuchrule/active", admin, ("active", "1"))).Response.StatusCode);   // a rule that does not exist

        // the page of a rule: its fields, its action, its length
        var edit = (await kit.VisitAsync("/protection/rules/rate", admin)).Html;
        Assert.Contains("name=\"protection.rate.perMinute\"", edit); Assert.Contains("value=\"400\"", edit);
        Assert.Contains("name=\"protection.rate.action\" value=\"suggest\" checked", edit.Replace("checked=\"\"", "checked"));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/protection/rules/nothing", admin)).Response.StatusCode);

        // wrong numbers: each at its own field, all at once, nothing stored
        var (bad, badHtml) = await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "1"), ("protection.rate.perMinute", "5"), ("protection.rate.minutes", "99"), ("protection.rate.action", "block"), ("protection.rate.blockMinutes", "15"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal(2, Regex.Matches(badHtml, "aria-invalid=\"true\"").Count);
        Assert.Contains("value=\"5\"", badHtml);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key like 'protection.rate.%' and key <> 'protection.rate.enabled'", default));
        var (word, _) = await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "1"), ("protection.rate.perMinute", "many"), ("protection.rate.minutes", "3"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, word.StatusCode);
        var (len, _) = await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "1"), ("protection.rate.perMinute", "400"), ("protection.rate.minutes", "3"), ("protection.rate.action", "block"), ("protection.rate.blockMinutes", "100000"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, len.StatusCode);                              // a length that is none of the choices (the server's cap is a day)

        // a good save: the numbers, the action and a length; defaults are not stored
        var (ok, _) = await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "1"), ("protection.rate.perMinute", "250"), ("protection.rate.minutes", "3"), ("protection.rate.action", "block"), ("protection.rate.blockMinutes", "360"));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode); Assert.Equal("/protection/rules", PageKit.Location(ok));
        var s = ProtectionSettings.Read(await kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>().GetInstanceAsync());
        Assert.Equal(250, s.Rules.RatePerMinute); Assert.True(s.ActionOf("rate").Block); Assert.Equal(360, s.ActionOf("rate").Minutes); Assert.True(s.Rules.RateOn);
        var again = Flat((await kit.VisitAsync("/protection/rules", admin)).Html);
        Assert.Contains("More than 250 requests a minute for 3 minutes", again); Assert.Contains("block 6 h", again);
        await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "0"), ("protection.rate.perMinute", "250"), ("protection.rate.minutes", "3"), ("protection.rate.action", "suggest"));
        s = ProtectionSettings.Read(await kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>().GetInstanceAsync());
        Assert.False(s.Rules.RateOn); Assert.False(s.ActionOf("rate").Block);

        // the scanner's own paths (a path must start with a slash or a dot), the limiter's window (one of three words)
        var (paths, pathsHtml) = await kit.PostAsync("/protection/rules/scanner", admin, ("enabled", "1"), ("protection.scanner.hits", "5"), ("protection.scanner.extraPaths", "/backup.zip\nnot a path"), ("protection.scanner.action", "suggest"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, paths.StatusCode); Assert.Contains("name=\"protection.scanner.extraPaths\"", pathsHtml);
        var (good, _) = await kit.PostAsync("/protection/rules/scanner", admin, ("enabled", "1"), ("protection.scanner.hits", "5"), ("protection.scanner.extraPaths", "/backup.zip\n.git/config"), ("protection.scanner.action", "suggest"));
        Assert.Equal(HttpStatusCode.SeeOther, good.StatusCode);
        Assert.Equal(["/backup.zip", ".git/config"], ProtectionSettings.Read(await kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>().GetInstanceAsync()).Rules.ScannerExtra);
        var (window, _) = await kit.PostAsync("/protection/rules/limiter", admin, ("enabled", "1"), ("guard.requests", "300"), ("guard.burst", "60"), ("guard.window", "1h"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, window.StatusCode);
        var (floor, _) = await kit.PostAsync("/protection/rules/limiter", admin, ("enabled", "1"), ("guard.requests", "10"), ("guard.burst", "60"), ("guard.window", "1m"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, floor.StatusCode);                            // the limiter's floor: one limiter serves every host, a value that locks everybody out is refused
        var (lim, _) = await kit.PostAsync("/protection/rules/limiter", admin, ("enabled", "1"), ("guard.requests", "600"), ("guard.burst", "90"), ("guard.window", "5m"));
        Assert.Equal(HttpStatusCode.SeeOther, lim.StatusCode);
        Assert.Equal(("600", "\"5m\""), (await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'guard.requests'", default)!, await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'guard.window'", default)!));
        // the page only writes the settings of protection: a key of anywhere else in the form changes nothing
        await kit.PostAsync("/protection/rules/rate", admin, ("enabled", "1"), ("protection.rate.perMinute", "400"), ("protection.rate.minutes", "3"), ("accent", "#ff0000"), ("trustedProxy", "[]"), ("shield.country.mode", "allow"));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key in ('accent', 'shield.country.mode')", default));
    }

    private static Task<string?> StoredAsync(AppKit kit, string key) => kit.Data.ScalarAsync<string?>("select value::text from instance_settings where key = $1", default, key);

    [Fact]
    public async Task An_own_address_is_added_to_the_list_of_the_settings_through_the_rule_of_the_setting_a_wrong_one_stands_at_its_field_and_the_exceptions_page_leads_to_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var exceptions = (await kit.VisitAsync("/protection/exceptions", admin)).Html;
        Assert.Contains("href=\"/protection/exceptions/own\"", exceptions);                                                  // the button is there for the one who may write
        Assert.Contains("Add an own address", Flat((await kit.VisitAsync("/protection/exceptions/own", admin)).Html));
        // a wrong value: at the field, nothing stored; a network wider than the rule allows, a word, an empty field
        foreach (var bad in new[] { "nope", "10.0.0.0/4", "2001:db8::/16", "" })
        {
            var (response, html) = await kit.PostAsync("/protection/exceptions/own", admin, ("address", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("aria-invalid=\"true\"", html);
        }
        Assert.Null(await StoredAsync(kit, "protection.allowlist"));
        // a good one is stored in its canonical form, and the same one again is not added twice
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", "203.0.113.9"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", " 198.51.100.77/24 "))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", "203.0.113.9"))).Response.StatusCode);
        Assert.Equal("[\"203.0.113.9\",\"198.51.100.0/24\"]", (await StoredAsync(kit, "protection.allowlist"))!.Replace(" ", ""));
        var page = (await kit.VisitAsync("/protection/exceptions", admin)).Html;
        Assert.Contains("203.0.113.9", page); Assert.Contains("198.51.100.0/24", page);
        // the proxy reads it (the apply builds it into the guard)
        var settings = await kit.App.Services.GetRequiredService<Caddy.Proxy.IProxySettingsSource>().ReadAsync(default);
        Assert.Equal(["203.0.113.9", "198.51.100.0/24"], settings.GuardAllowlist);
        // the list holds fifty at most: the fifty-first is refused at the field and nothing changes
        for (var i = 3; i <= 50; i++) Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", "192.0.2." + i))).Response.StatusCode);
        var (full, fullHtml) = await kit.PostAsync("/protection/exceptions/own", admin, ("address", "192.0.2.200"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, full.StatusCode); Assert.Contains("aria-invalid=\"true\"", fullHtml);
        Assert.Equal(50, System.Text.Json.JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "protection.allowlist"))!)!.Length);
        // another role cannot post
        var other = await kit.OtherAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/protection/exceptions/own", other, ("address", "192.0.2.201"))).Response.StatusCode);
    }

    [Fact]
    public async Task The_front_proxies_of_the_guard_are_shown_beside_its_state_and_changed_on_a_page_of_their_own_through_the_rule_of_the_setting()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var rules = (await kit.VisitAsync("/protection/rules", admin)).Html;
        Assert.Contains("Front proxies", rules); Assert.Contains("href=\"/protection/proxies\"", rules); Assert.Matches("The proxy runs the guard|could not be checked|has no guard", rules);             // the guard's state is written with the page
        Assert.Contains("None: the address the guard sees", Flat(rules));
        // wrong lines: each is refused as a whole at the one field, with what was typed; nothing stored (a wide network, a word, twenty-one lines)
        foreach (var bad in new[] { "192.0.2.10\n0.0.0.0/0", "proxy.example.com", string.Join('\n', Enumerable.Range(1, 21).Select(i => "192.0.2." + i)) })
        {
            var (response, html) = await kit.PostAsync("/protection/proxies", admin, ("guard.trustedProxy", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("id=\"f-guard.trustedProxy-error\"", html);
        }
        Assert.Null(await StoredAsync(kit, "guard.trustedProxy"));
        var (saved, _) = await kit.PostAsync("/protection/proxies", admin, ("guard.trustedProxy", "192.0.2.10\r\n198.51.100.77/24\n\n"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("/protection/rules", PageKit.Location(saved));
        Assert.Equal("[\"192.0.2.10\",\"198.51.100.77/24\"]", (await StoredAsync(kit, "guard.trustedProxy"))!.Replace(" ", ""));
        var settings = await kit.App.Services.GetRequiredService<Caddy.Proxy.IProxySettingsSource>().ReadAsync(default);
        Assert.Equal(["192.0.2.10", "198.51.100.0/24"], settings.GuardTrustedProxy);               // the proxy reads it canonical, as it builds it into the server's and the guard's configuration
        Assert.Contains("192.0.2.10, 198.51.100.77/24", Flat((await kit.VisitAsync("/protection/rules", admin)).Html));
        Assert.Contains("192.0.2.10\n198.51.100.0/24", (await kit.VisitAsync("/protection/proxies", admin)).Html);               // one to a line in the form
        // only this setting is written, whatever else the form says
        await kit.PostAsync("/protection/proxies", admin, ("guard.trustedProxy", "192.0.2.10"), ("protection.allowlist", "[\"192.0.2.1\"]"), ("accent", "#ff0000"));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key in ('accent', 'protection.allowlist')", default));
        // an empty form takes the setting back
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/proxies", admin, ("guard.trustedProxy", ""))).Response.StatusCode);
        Assert.Null(await StoredAsync(kit, "guard.trustedProxy"));
        // another role cannot post
        var other = await kit.OtherAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/protection/proxies", other, ("guard.trustedProxy", "192.0.2.10"))).Response.StatusCode);
    }

    [Fact]
    public async Task The_gateways_of_the_docker_networks_are_shown_with_the_exceptions_and_changed_on_a_page_of_their_own_through_the_rule_of_the_setting()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var exceptions = Flat((await kit.VisitAsync("/protection/exceptions", admin)).Html);
        Assert.Contains("Docker network gateways", exceptions); Assert.Contains("href=\"/protection/gateways\"", (await kit.VisitAsync("/protection/exceptions", admin)).Html);
        Assert.Contains("never counted as the home network", exceptions);
        // a network and a word are refused as a whole at the one field; nothing stored
        foreach (var bad in new[] { "172.20.0.1\n172.20.0.0/16", "gateway.example.com", string.Join('\n', Enumerable.Range(1, 21).Select(i => "172.20.0." + i)) })
        {
            var (response, html) = await kit.PostAsync("/protection/gateways", admin, ("proxy.gateways", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("id=\"f-proxy.gateways-error\"", html);
        }
        Assert.Null(await StoredAsync(kit, "proxy.gateways"));
        var (saved, _) = await kit.PostAsync("/protection/gateways", admin, ("proxy.gateways", "172.20.0.1\r\nfd00::1\n\n"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("/protection/exceptions", PageKit.Location(saved));
        var settings = await kit.App.Services.GetRequiredService<Caddy.Proxy.IProxySettingsSource>().ReadAsync(default);
        Assert.Contains("172.20.0.1", settings.Gateways!); Assert.Contains("fd00::1", settings.Gateways!);   // the builder gets them with the ones the app found
        Assert.Contains("172.20.0.1, fd00::1", Flat((await kit.VisitAsync("/protection/exceptions", admin)).Html));
        Assert.Contains("172.20.0.1\nfd00::1", (await kit.VisitAsync("/protection/gateways", admin)).Html);
        // only this setting is written, whatever else the form says
        await kit.PostAsync("/protection/gateways", admin, ("proxy.gateways", "172.20.0.1"), ("protection.allowlist", "[\"192.0.2.1\"]"));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key = 'protection.allowlist'", default));
        // an empty form takes the setting back
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/gateways", admin, ("proxy.gateways", ""))).Response.StatusCode);
        Assert.Null(await StoredAsync(kit, "proxy.gateways"));
        var other = await kit.OtherAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/protection/gateways", other, ("proxy.gateways", "172.20.0.1"))).Response.StatusCode);
    }

    [Fact]
    public async Task A_gateway_address_is_refused_as_an_own_address_a_never_block_entry_or_a_fixed_address_and_an_old_entry_is_marked_as_ignored()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.PostAsync("/protection/gateways", admin, ("proxy.gateways", "172.20.0.1\nfd00::1"));
        const string Text = "This is a Docker network gateway; it can never count as home.";
        foreach (var gateway in new[] { "172.20.0.1", "172.20.0.1/32", "fd00::1", "fd00::1/128" })
        {
            var (own, ownHtml) = await kit.PostAsync("/protection/exceptions/own", admin, ("address", gateway));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, own.StatusCode); Assert.Contains(Text, Flat(ownHtml));
            if (gateway.Contains('/')) continue;                           // the never-block list takes single addresses
            var (never, neverHtml) = await kit.PostAsync("/protection/exceptions/new", admin, ("address", gateway), ("note", "x"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, never.StatusCode); Assert.Contains(Text, Flat(neverHtml));
        }
        foreach (var gateway in new[] { "172.20.0.1", "fd00::1" })
        {
            var (fixedOne, fixedHtml) = await kit.PostAsync("/protection/signins/add", admin, ("address", gateway));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, fixedOne.StatusCode); Assert.Contains(Text, Flat(fixedHtml));
        }
        Assert.Null(await StoredAsync(kit, "protection.allowlist"));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from block_trusted", default));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from fixed_addresses", default));
        // a range around a gateway and an ordinary address are fine
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", "172.20.0.0/16"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/own", admin, ("address", "203.0.113.9"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/new", admin, ("address", "172.20.0.7"), ("note", "a container"))).Response.StatusCode);
        // an entry that was there before the gateway was known stays stored, is shown as ignored and is not in what the proxy is given
        await kit.Data.ExecAsync("update instance_settings set value = '[\"172.20.0.0/16\", \"203.0.113.9\", \"172.20.0.1\"]'::jsonb where key = 'protection.allowlist'", default);
        await kit.Data.ExecAsync("insert into block_trusted (address, note) values ('172.20.0.1', 'old')", default);
        var page = Flat((await kit.VisitAsync("/protection/exceptions", admin)).Html);
        Assert.Contains("Ignored: this is a Docker network gateway", page);
        Assert.Contains("172.20.0.1", page); Assert.Contains("203.0.113.9", page);
        var settings = await kit.App.Services.GetRequiredService<Caddy.Proxy.IProxySettingsSource>().ReadAsync(default);
        var built = Caddy.Proxy.ConfigBuilder.Build(new Caddy.Proxy.Snapshot([], [], []), settings with { Shield = null });
        Assert.True(built.Ok);
        Assert.DoesNotContain("172.20.0.1", string.Join(",", Caddy.Proxy.ConfigBuilder.HomeRanges(settings)));
        Assert.Contains("172.20.0.0/16", Caddy.Proxy.ConfigBuilder.HomeRanges(settings));
    }

    [Fact]
    public async Task The_exceptions_list_what_is_never_blocked_add_and_remove_each_with_its_own_rules()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('protection.allowlist', '[\"198.51.100.0/24\", \"203.0.113.9\"]'::jsonb)", default);
        for (var i = 0; i < 30; i++) await kit.Data.ExecAsync("insert into block_trusted (address, note, created_at) values ($1::inet, $2, now() - $3 * interval '1 minute')", default, "192.0.2." + (100 + i), "friend " + i, i);
        var first = (await kit.VisitAsync("/protection/exceptions", admin)).Html;
        var plain = Flat(first);
        Assert.Contains("198.51.100.0/24", first); Assert.Contains("203.0.113.9", first); Assert.Contains("list in the settings", plain);
        Assert.Contains("This server and front proxies", plain); Assert.Contains("DDNS addresses", plain); Assert.Contains("Signed-in devices", plain);   // what is exempt by itself, three lines that cannot be removed
        Assert.Equal(20 + 2, Regex.Matches(first, "action=\"/protection/exceptions/remove\"").Count);                     // twenty of the never-block list, two of the list; the three automatic lines have no button
        Assert.Contains("192.0.2.100<", first); Assert.DoesNotContain("192.0.2.120<", first);
        var next = Regex.Match(first, "href=\"(/protection/exceptions\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var second = (await kit.VisitAsync(next, admin)).Html;
        Assert.Contains("192.0.2.120<", second); Assert.DoesNotContain("198.51.100.0/24", second); Assert.DoesNotContain("DDNS addresses", second);

        // adding: a wrong address and a too long note at their fields; a good one is on the list
        var (bad, badHtml) = await kit.PostAsync("/protection/exceptions/new", admin, ("address", "nope"), ("note", new string('x', 101)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode); Assert.Equal(2, Regex.Matches(badHtml, "aria-invalid=\"true\"").Count);
        var (added, _) = await kit.PostAsync("/protection/exceptions/new", admin, ("address", "2001:db8::77"), ("note", "my phone"));
        Assert.Equal(HttpStatusCode.SeeOther, added.StatusCode);
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from block_trusted where address = '2001:db8::77'::inet", default));
        // removing: a line of the never-block list, a line of the list in the settings, one that is none, and a kind that does not exist
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "trusted"), ("address", "2001:db8::77"))).Response.StatusCode);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from block_trusted where address = '2001:db8::77'::inet", default));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "list"), ("address", "203.0.113.9"))).Response.StatusCode);
        Assert.Equal("[\"198.51.100.0/24\"]", (await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'protection.allowlist'", default))!.Replace(" ", ""));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "list"), ("address", "198.51.100.0/24"))).Response.StatusCode);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key = 'protection.allowlist'", default));        // the last line takes the setting away
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "list"), ("address", "198.51.100.0/24"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "trusted"), ("address", "2001:db8::77"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.PostAsync("/protection/exceptions/remove", admin, ("kind", "auto"), ("address", "x"))).Response.StatusCode);   // a line that cannot be removed
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.VisitAsync("/protection/exceptions/remove", admin)).Response.StatusCode);
        Assert.Equal(30, await kit.CountAsync("block_trusted"));
    }

    [Fact]
    public async Task The_reload_asks_first_and_a_proxy_that_cannot_be_read_says_so_at_the_form()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (page, html) = await kit.VisitAsync("/protection/reload", admin);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Reload the proxy?", html); Assert.Contains("action=\"/protection/reload\"", html);
        var (post, after) = await kit.PostAsync("/protection/reload", admin, ("go", "1"));
        Assert.NotEqual(HttpStatusCode.SeeOther, post.StatusCode);                                // a proxy that cannot be read is no "reloaded"
        Assert.True((int)post.StatusCode >= 400, post.StatusCode.ToString());
        Assert.DoesNotContain("Proxy reloaded", after);
    }
}
