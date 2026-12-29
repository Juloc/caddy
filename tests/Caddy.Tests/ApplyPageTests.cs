using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Data;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Caddy.Tests;

/// <summary>The proxy of the page tests: the fake of the apply tests behind a door that counts what the pages ask it, with a made-up adapter for custom routes. Nothing here talks to a real proxy.</summary>
internal sealed class TestProxy : IProxyGateway
{
    public readonly FakeGateway Fake = new();
    public int Reads;

    public Task<Result<string>> ReadConfigAsync(CancellationToken ct, string? adminSocket = null) { Interlocked.Increment(ref Reads); return Fake.ReadConfigAsync(ct); }
    public Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct, string? adminSocket = null) => Fake.LoadAsync(json, force, ct);
    public Task<bool> CanaryAsync(ProxySettings settings, CancellationToken ct) => Fake.CanaryAsync(settings, ct);
    public Task<HttpProbe> ProbeAsync(ProxySettings settings, string host, string path, CancellationToken ct) => Fake.ProbeAsync(settings, host, path, ct);

    /// <summary>The shapes Caddy's adapter returned for the wrap of a custom text (dev/confirm.sh): a text with "bogus" is a syntax error, any other is one reverse_proxy to the host named after it.</summary>
    public Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct)
    {
        if (caddyfile.Contains("bogus")) return Task.FromResult<Result<string>>(new Error(ErrorKind.Invalid, "custom.syntax", "unknown directive 'bogus' on line 3"));
        var dial = Regex.Match(caddyfile, @"reverse_proxy (\S+)") is { Success: true } m ? m.Groups[1].Value : null;
        var inner = dial is null ? "" : ",\"routes\":[{\"handle\":[{\"handler\":\"reverse_proxy\",\"upstreams\":[{\"dial\":\"" + dial + "\"}]}]}]";
        return Task.FromResult<Result<string>>("{\"result\":{\"apps\":{\"http\":{\"servers\":{\"srv0\":{\"listen\":[\":443\"],\"routes\":[{\"match\":[{\"host\":[\"route.invalid\"]}],\"handle\":[{\"handler\":\"subroute\",\"routes\":[{\"handle\":[{\"handler\":\"subroute\"" + inner + "}]}]}],\"terminal\":true}]}}}}}}");
    }
}

internal static class ProxyKit
{
    /// <summary>The app with the fake proxy, no secret files and an apply that waits only a moment for its end (so the page of a slow apply can be looked at).</summary>
    public static async Task<(AppKit Kit, TestProxy Proxy)> StartAsync(TimeSpan? wait = null)
    {
        var proxy = new TestProxy();
        var kit = await AppKit.StartAsync(services =>
        {
            services.AddSingleton<IProxyGateway>(proxy);
            services.AddSingleton<ISecretFiles>(new FakeData());
            services.AddSingleton<IApplyLock>(new FakeLock());                                          // the real one is a lock of the whole database (and of the process): tests of several apps at once would hold each other up
            services.AddSingleton(sp => new ApplyEngine(sp.GetRequiredService<IProxyGateway>(), sp.GetRequiredService<IApplyLock>(), sp.GetRequiredService<ISnapshotSource>(), sp.GetRequiredService<IProxySettingsSource>(),
                sp.GetRequiredService<ISecretFiles>(), sp.GetRequiredService<IRevisionStore>()) { Delay = (_, _) => Task.CompletedTask, UnknownInterval = TimeSpan.Zero });
            services.AddSingleton(sp => new ApplyRunner(sp.GetRequiredService<ApplyEngine>(), sp.GetRequiredService<RevisionStore>(), sp.GetRequiredService<ProxyStore>(), sp.GetRequiredService<CertificateService>(), sp.GetRequiredService<ProxyLive>(),
                sp.GetRequiredService<ILogger<ApplyRunner>>()) { Wait = wait ?? TimeSpan.FromSeconds(10) });
        }, background: false);          // no loop of the proxy reads the live configuration behind the back of the test: it counts only what its own requests ask
        return (kit, proxy);
    }

    public static string Digest(string html) => Regex.Match(html, "name=\"expect\" value=\"([^\"]+)\"").Groups[1].Value;
}

/// <summary>
/// The apply on 1.0 as pages: the preview that asks the proxy nothing, its part that does, the post that applies, the page of the revision that was made (the steps with their states), the rollback, the apply that runs longer than a request waits, "back to
/// this one", and a change that was made after the look. The proxy is the fake of the apply tests: no real proxy is asked.
/// </summary>
public class ApplyPageTests
{
    private static async Task<string> Preview(AppKit kit, Person who, string url = "/apply") => (await kit.VisitAsync(url, who)).Html;

    [Fact]
    public async Task The_preview_says_what_will_change_in_words_and_asks_the_proxy_once_through_its_part()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "wiki", host: "wiki-up", port: 8081);

        var reads = proxy.Reads;
        var (response, html) = await kit.VisitAsync("/apply", admin);
        PageKit.Dump("apply", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(reads + 1, proxy.Reads);                                                                // one look at the proxy (same machine): the part that asks it is written with the page (base 2.0.1-dev.89), cut off after 2 s into an error line
        Assert.Contains("Apply 2 changes", html);                                                       // the window says how many; every change is one folding line
        Assert.Contains("class=\"panel fold-card\"", html);
        Assert.Contains("example.com", html);
        Assert.Contains("wiki.example.com", html);
        Assert.Contains("Points to wiki-up:8081", html);                                                           // the target of a new route stands beside its change
        Assert.Matches("name=\"expect\" value=\"[0-9a-f]{16,}\"", html);                                 // the digest of what was shown goes back with the post
        Assert.Contains("action=\"/apply\"", html); Assert.Contains("id=\"apply-form\"", html);
        Assert.Contains("Technical change (JSON,", html);                                                  // what only the proxy can say is in the page, behind "Technical"
        // the part has its own address too: here the proxy answers with nothing, so it runs nothing at all
        var part = (await kit.PartAsync("/apply/live", admin)).Html;
        Assert.Equal(reads + 2, proxy.Reads);
        Assert.Contains("Technical change (JSON,", part);                                                // folded; the diff is what the new configuration adds
        Assert.DoesNotContain("name=\"acceptDrift\"", part);                                             // nothing foreign runs: nothing to accept
        proxy.Fake.Reachable = false;
        Assert.Contains("The proxy does not answer", (await kit.PartAsync("/apply/live", admin)).Html);
        // nothing saved, nothing to apply: the page says so
        await kit.Data.ExecAsync("delete from routes", default); await kit.Data.ExecAsync("delete from domains", default);
        Assert.Contains("The proxy runs what is in the list.", await Preview(kit, admin));
    }

    [Fact]
    public async Task An_apply_is_a_post_with_the_digest_of_the_preview_and_leads_to_the_page_of_the_revision_it_made()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var r = await kit.RouteAsync(d, "wiki");
        var digest = ProxyKit.Digest(await Preview(kit, admin));

        var (post, postHtml) = await kit.PostAsync("/apply", admin, ("expect", digest));
        Assert.True(post.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(postHtml));
        var address = PageKit.Location(post);
        Assert.Matches("^/apply/[0-9a-f-]{36}$", address);
        Assert.Single(proxy.Fake.Loads);
        Assert.Equal("applied", await kit.Data.ScalarAsync<string>("select state from revisions", default));
        var page = (await kit.VisitAsync(address, admin)).Html;
        PageKit.Dump("apply-outcome", page);
        Assert.Contains("Applied. The proxy answers as configured.", page);
        Assert.Matches("(class=\"ap-step ok\".*){3}", page);                                             // the three steps, all done
        Assert.Contains("Route wiki.example.com added", page);
        Assert.Contains("Running now", page);
        Assert.DoesNotContain("Back to the state before", page);                                         // the first apply has no state before
        // the proxy runs it now: the preview of the same data has nothing to change, and a second apply is "nothing to apply"
        Assert.Contains("The proxy runs what is in the list.", await Preview(kit, admin));
        var (again, _) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        Assert.Equal("/routes", PageKit.Location(again));
        Assert.Equal(1L, await kit.CountAsync("revisions"));
        // a second change and apply: its page offers the way back to the state before
        await kit.Data.ExecAsync("update routes set upstream_port = 9100 where id = $1", default, r);
        var second = PageKit.Location((await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))))).Response);
        var secondPage = (await kit.VisitAsync(second, admin)).Html;
        var first = await kit.Data.ScalarAsync<Guid>("select id from revisions order by id limit 1", default);
        Assert.Contains($"href=\"/apply/back/{first}\"", secondPage);
        Assert.Contains("Route wiki.example.com changed: port", secondPage);
    }

    [Fact]
    public async Task The_preview_and_the_apply_read_the_same_settings_with_own_addresses_and_gateways_also_for_back_to_a_revision()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var r = await kit.RouteAsync(d, "wiki");
        await kit.Data.ExecAsync("update routes set home_only = true where id = $1", default, r);
        await kit.Data.ExecAsync("insert into fixed_addresses (key, note) values ('192.0.2.50', 'mine')", default);
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('proxy.gateways', '[\"172.20.0.1\"]'::jsonb)", default);
        var source = kit.App.Services.GetRequiredService<IProxySettingsSource>();
        var revisions = kit.App.Services.GetRequiredService<RevisionStore>();
        var store = kit.App.Services.GetRequiredService<ProxyStore>();

        // the digest of the page is the one the engine computes from the settings it reads, so the apply is not refused as changed
        var html = await Preview(kit, admin);
        var plan = await ApplyLogic.PlanAsync(await store.SnapshotAsync(default), revisions, source, default);
        Assert.Equal(plan.Value.Digest, ProxyKit.Digest(html));
        var (post, postHtml) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(html)));
        Assert.True(post.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(postHtml));
        Assert.Contains("192.0.2.50", proxy.Fake.Running!); Assert.Contains("172.20.0.1", proxy.Fake.Running!);
        // what runs was built with the same settings: nothing is to change and the technical diff is empty (the own addresses are not shown as removed)
        Assert.Contains("The proxy runs what is in the list.", await Preview(kit, admin));
        var live = await ApplyLogic.LiveAsync(await store.SnapshotAsync(default), await source.ReadAsync(default), await revisions.LiveAsync(default), kit.App.Services.GetRequiredService<IProxyGateway>(), default);
        Assert.DoesNotContain(live.Value.Diff, l => l.Op != DiffOp.Same);
        var part = (await kit.PartAsync("/apply/live", admin)).Html;
        Assert.DoesNotContain("192.0.2.50", part);

        // back to the first revision after a second one: the page and the engine agree again
        var first = await kit.Data.ScalarAsync<Guid>("select id from revisions order by id limit 1", default);
        await kit.Data.ExecAsync("update routes set upstream_port = 9100 where id = $1", default, r);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))))).Response.StatusCode);
        var back = await Preview(kit, admin, "/apply/back/" + first);
        var wanted = await ApplyLogic.BackToData(first, revisions, store, default);
        Assert.Equal((await ApplyLogic.PlanAsync(wanted.Value, revisions, source, default)).Value.Digest, ProxyKit.Digest(back));
        Assert.DoesNotContain("192.0.2.50", (await kit.PartAsync("/apply/live?back=" + first, admin)).Html);
        var (goBack, goBackHtml) = await kit.PostAsync("/apply/back/" + first, admin, ("expect", ProxyKit.Digest(back)));
        Assert.True(goBack.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(goBackHtml));
    }

    [Fact]
    public async Task A_redirect_whose_certificate_is_not_there_yet_is_applied_with_a_note_that_it_is_still_being_ordered()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.Data.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, redirect_target, redirect_permanent) values ($1, $2, 'go', '/', 'redirect', 'https://elsewhere.example.net/', true)", default, Guid.NewGuid(), d);
        var (post, _) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        var page = (await kit.VisitAsync(PageKit.Location(post), admin)).Html;
        Assert.Contains("Applied. 1 certificate is still being ordered.", page);                          // the fake proxy serves no certificate yet: pending is a note, never a rollback
        Assert.Contains("class=\"notice warn\"", page);
    }

    [Fact]
    public async Task A_change_after_the_look_is_refused_and_the_page_comes_again_with_the_new_state()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "wiki");
        var digest = ProxyKit.Digest(await Preview(kit, admin));
        await kit.RouteAsync(d, "other");                                                                // somebody saves another route after the look

        var (post, html) = await kit.PostAsync("/apply", admin, ("expect", digest));
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        Assert.Contains("The data changed after the preview. Review it again.", html);
        Assert.Contains("other.example.com", html);                                                        // the window shows what is now
        Assert.NotEqual(digest, ProxyKit.Digest(html));
        Assert.Empty(proxy.Fake.Loads);                                                                  // nothing was loaded
        Assert.Equal(0L, await kit.Data.ScalarAsync<long>("select count(*) from revisions where state = 'applied'", default));
        Assert.StartsWith("/apply/", PageKit.Location((await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(html)))).Response));   // with the digest of the new state it goes through
        // an apply without the digest of a look is refused as it was in 0.x for "back to this one"
        var (none, noneHtml) = await kit.PostAsync("/apply", admin);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
    }

    [Fact]
    public async Task A_difference_at_the_proxy_must_be_accepted_before_the_apply_goes_over_it()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "wiki");
        await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));    // the first apply: the record and the proxy agree
        await kit.RouteAsync(d, "second");
        proxy.Fake.Running = "{\"somebody\":\"edited this\"}";                                            // somebody changed the proxy by hand

        var part = (await kit.PartAsync("/apply/live", admin)).Html;
        Assert.Contains("The proxy runs something other than what this app applied last.", part);
        Assert.Matches("<input type=\"checkbox\" name=\"acceptDrift\" value=\"1\" form=\"apply-form\">", part);   // the box belongs to the form of the page
        var digest = ProxyKit.Digest(await Preview(kit, admin));
        var (refused, html) = await kit.PostAsync("/apply", admin, ("expect", digest));                  // without script the refusal shows the same box
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("name=\"acceptDrift\"", html);
        Assert.Single(proxy.Fake.Loads);                                                         // only the first apply loaded
        var (accepted, _) = await kit.PostAsync("/apply", admin, ("expect", digest), ("acceptDrift", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, accepted.StatusCode);
        Assert.Equal(2, proxy.Fake.Loads.Count);
    }

    [Fact]
    public async Task A_failed_check_rolls_back_and_the_page_of_the_revision_says_so_with_the_rollback_as_a_step_and_a_way_to_review_again()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "wiki");
        await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        var before = proxy.Fake.Running;
        await kit.RouteAsync(d, "two");
        proxy.Fake.AfterLoad = g => { if (g.Loads.Count == 2) g.CanaryOk = false; };                       // the canary dies right after the new document is loaded
        proxy.Fake.LoadScript.Enqueue((g, j) => g.Apply(j));
        proxy.Fake.LoadScript.Enqueue((g, j) => { g.CanaryOk = true; return g.Apply(j); });               // the rollback load brings it back

        var (post, _) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        var page = (await kit.VisitAsync(PageKit.Location(post), admin)).Html;
        PageKit.Dump("apply-rolled-back", page);
        Assert.Contains("Rolled back: the check failed", page);
        Assert.Contains("class=\"ap-step fail\"", page);                                               // the verify step
        Assert.Matches("class=\"ap-step ok\"[^>]*>(?:(?!</li>).)*Roll back", page.Replace("\n", " "));
        Assert.Contains("href=\"/apply\"", page);                                                        // review again
        Assert.DoesNotContain("Back to the state before", page);                                         // nothing was applied that one could go back from
        Assert.Equal(before, proxy.Fake.Running);                                                        // the proxy runs what it ran before
        Assert.Equal("rolled_back", await kit.Data.ScalarAsync<string>("select state from revisions order by id desc limit 1", default));
    }

    [Fact]
    public async Task An_apply_that_runs_longer_than_a_request_waits_is_shown_as_it_is_with_a_refresh_link_and_ends_by_itself()
    {
        var (kit, proxy) = await ProxyKit.StartAsync(TimeSpan.FromMilliseconds(300));
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "wiki");
        var gate = new TaskCompletionSource();
        proxy.Fake.LoadScript.Enqueue((g, j) => { gate.Task.Wait(); return g.Apply(j); });                // the proxy takes its time to load

        var (post, _) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);                                          // the request did not wait for the end
        var address = PageKit.Location(post);
        var running = (await kit.VisitAsync(address, admin)).Html;
        PageKit.Dump("apply-running", running);
        Assert.Contains("The apply is still running.", running);
        Assert.Contains($"href=\"{address}\"", running);                                                 // a plain refresh link
        Assert.Contains("Refresh", running);
        Assert.Contains("class=\"ap-step run\"", running); Assert.Contains("class=\"ap-step wait\"", running);
        // a second apply meanwhile is refused (one at a time) with its reason on the page
        var (busy, busyHtml) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("Another apply is running.", busyHtml);
        gate.SetResult();
        for (var i = 0; i < 100 && await kit.Data.ScalarAsync<string>("select state from revisions limit 1", default) != "applied"; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        var done = (await kit.VisitAsync(address, admin)).Html;
        Assert.Contains("Applied.", done);
        Assert.DoesNotContain("Refresh", done);
    }

    [Fact]
    public async Task Back_to_an_earlier_state_is_a_preview_and_a_post_like_any_apply_and_restores_the_data()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var wiki = await kit.RouteAsync(d, "wiki");
        await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));
        var first = await kit.Data.ScalarAsync<Guid>("select id from revisions order by id limit 1", default);
        await kit.RouteAsync(d, "second");
        await kit.Data.ExecAsync("delete from routes where id = $1", default, wiki);
        await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest(await Preview(kit, admin))));

        var url = $"/apply/back/{first}";
        var preview = await Preview(kit, admin, url);
        Assert.Contains("Go back to this state?", preview);
        Assert.Contains("wiki.example.com", preview);                                                     // what the old state brings back
        Assert.Contains("second.example.com", preview); Assert.Contains("Removed", preview);
        Assert.Contains($"action=\"{url}\"", preview);
        var (post, _) = await kit.PostAsync(url, admin, ("expect", ProxyKit.Digest(preview)));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        Assert.Equal("back_to", await kit.Data.ScalarAsync<string>("select kind from revisions order by id desc limit 1", default));
        Assert.Equal(new[] { "wiki" }, (await kit.Data.QueryAsync("select label from routes order by label", r => r.GetString(0), default)).ToArray());   // the tables are what they were then
        // an unknown revision is not found, and a get at the preview of nothing is a 404 too
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/apply/back/{Guid.NewGuid()}", admin)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/apply/{Guid.NewGuid()}", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task An_entry_that_is_not_valid_is_listed_by_the_preview_with_its_fields_and_nothing_can_be_applied()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "Not A Label");                                                          // a row that did not go through the form (an import, a script)
        var (response, html) = await kit.VisitAsync("/apply", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Some entries are not valid. Nothing can be applied until they are fixed.", html);
        Assert.Contains("label:", html);
        Assert.DoesNotContain("name=\"expect\"", html);
        var (post, _) = await kit.PostAsync("/apply", admin, ("expect", "x"));
        Assert.NotEqual(HttpStatusCode.SeeOther, post.StatusCode);
        Assert.Empty(proxy.Fake.Loads);
    }

    [Fact]
    public async Task A_custom_route_goes_to_the_adapter_first_and_what_it_says_is_shown_at_the_text()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        (string, string)[] custom(string text) => [("hostMode", "sub"), ("label", "tool"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "custom"), ("customText", text), ("certSource", "inherit"), ("access", "open"), ("then", "save")];

        var (bad, badHtml) = await kit.PostAsync("/routes/new", admin, custom("bogus thing"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("Caddy does not understand the text.", badHtml);
        Assert.Contains("unknown directive &#39;bogus&#39; on line 3", badHtml);                           // the adapter's own words stand above the text
        Assert.Contains("bogus thing", badHtml);                                                          // what was typed stays
        var (refused, refusedHtml) = await kit.PostAsync("/routes/new", admin, custom("import /etc/passwd"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("import is not allowed in a custom route.", refusedHtml);
        Assert.Equal(0L, await kit.CountAsync("routes"));
        var (good, _) = await kit.PostAsync("/routes/new", admin, custom("reverse_proxy tool-up:9000"));
        Assert.Equal(HttpStatusCode.SeeOther, good.StatusCode);
        Assert.Equal("reverse_proxy tool-up:9000", await kit.Data.ScalarAsync<string>("select custom_text from routes", default));
        Assert.Equal("tool-up:9000", await kit.Data.ScalarAsync<string>("select custom_adapted -> 0 -> 'handle' -> 0 -> 'upstreams' -> 0 ->> 'dial' from routes", default));
    }
}
