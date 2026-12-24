using System.Net;
using System.Text.RegularExpressions;
using Caddy.Dns;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The DNS tab of a domain on 1.0, through the browser's own forms and pages: the records are a part that reads the provider (and no GET calls it), a change is staged on the server per person and domain, previewed against the live zone, applied with its digest, undone, and
/// resolved when the provider did not confirm it. The provider is the fake that behaves like the real one. The counterpart of the 0.x flow whose state lived in the browser.
/// </summary>
public sealed partial class DnsPageTests
{
    private static async Task<(PagesKit Kit, Who Admin, Guid Domain)> StartAsync()
    {
        var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var (_, domain) = await kit.AddDomainAsync();
        return (kit, admin, domain);
    }

    /// <summary>The part as the loader of the page asks for it: the component alone.</summary>
    private static async Task<string> Part(PagesKit kit, string url, Who who)
    {
        var request = kit.Get(url, who);
        request.Headers.Add("X-Base-Part", "1");
        return await (await kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
    }

    private static string Item(string html, int n = 0) => ItemId().Matches(html).Select(m => m.Groups[1].Value).ElementAt(n);

    [GeneratedRegex("name=\"item\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex ItemId();

    [GeneratedRegex("name=\"expect\" value=\"([0-9a-f]{64})\"")]
    private static partial Regex Expect();

    [Fact]
    public async Task Loading_a_page_never_calls_the_provider_only_read_again_does_and_the_edit_page_starts_from_that_list()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;

        var tab = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("have not been read from the provider yet", tab);                    // nothing is held: a quiet line and "Read again", the page does not ask the provider
        Assert.Contains($"href=\"/domains/{id}?refresh=1\"", tab);
        Assert.Contains($"href=\"/domains/{id}/dns/new\"", tab);
        Assert.Contains("have not been read", await Part(kit, $"/domains/{id}/dns/records", admin));
        Assert.Equal(0, kit.Dns.Lists);

        // "Read again" reads the provider: the records with their edit links, the hidden challenge record is not there, the others are read-only
        kit.Dns.Zone.Add(new("3", "_acme-challenge", "TXT", null, "token"));
        kit.Dns.Zone.Add(new("4", "@", "MX", 10, "mail.example.com"));
        var part = await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        Assert.Equal(1, kit.Dns.Lists);
        Assert.Contains("app.example.com", part);
        Assert.Contains("203.0.113.21", part);
        Assert.Contains($"href=\"/domains/{id}/dns/records/2/edit\"", part);
        Assert.Contains($"action=\"/domains/{id}/dns/records/2/delete\"", part);              // a record without a route is deleted at once (a post, "Rückgängig" in the message)
        Assert.DoesNotContain("_acme-challenge", part);
        Assert.DoesNotContain("/records/4/edit", part);                                         // MX: shown, not edited
        Assert.Contains("10 mail.example.com", part);
        Assert.Contains("read only", part);
        var shown = await kit.PageAsync($"/domains/{id}", admin);                               // the page holds the last list, with the time it was read
        Assert.Contains("203.0.113.21", shown);
        Assert.Contains("read ", shown);
        await Part(kit, $"/domains/{id}/dns/records", admin);
        Assert.Equal(1, kit.Dns.Lists);                                                         // no load asks again
        await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        Assert.Equal(2, kit.Dns.Lists);

        // the pages that edit take the record from that list and never call the provider themselves
        var edit = await kit.PageAsync($"/domains/{id}/dns/records/2/edit", admin);
        Assert.Contains("value=\"203.0.113.21\"", edit);
        Assert.Contains("value=\"app\"", edit);
        var del = await kit.PageAsync($"/domains/{id}/dns/records/2/delete", admin);
        Assert.Contains("<dialog class=\"sheet as-page", del);
        Assert.Equal(2, kit.Dns.Lists);
        // a record that is not editable, or not there, leads back to the tab (which reads again)
        Assert.Equal($"/domains/{id}?refresh=1", (await kit.GetAsync($"/domains/{id}/dns/records/4/edit", admin)).Headers.Location!.OriginalString);
        Assert.Equal($"/domains/{id}?refresh=1", (await kit.GetAsync($"/domains/{id}/dns/records/nope/delete", admin)).Headers.Location!.OriginalString);

        // the provider cannot be reached: a notice in the place of the table, with "Try again", not an error page
        kit.Dns.Failure = new Base.Core.Error(Base.Core.ErrorKind.Failed, "dns.unreachable", "x");
        var down = await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        Assert.Contains("The provider cannot be reached", down);
        Assert.Contains("Try again", down);
        var kept = await kit.PageAsync($"/domains/{id}", admin);                                 // the last list that was read stays
        Assert.Contains("203.0.113.21", kept);
        Assert.Equal(3, kit.Dns.Lists);
    }

    [Fact]
    public async Task A_change_is_staged_per_person_previewed_against_the_live_zone_and_applied_with_its_digest()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        var tab = $"/domains/{id}/dns";

        // stage a change of a record, a new record and the deletion of the apex record: three changes wait, nothing is sent
        var changed = await kit.SendAsync($"{tab}/records/2/edit", admin, ("type", "A"), ("name", "app"), ("destination", "203.0.113.99"));
        Assert.Equal(HttpStatusCode.SeeOther, changed.StatusCode);
        Assert.Equal($"/domains/{id}", changed.Headers.Location!.OriginalString);
        await kit.SendAsync($"{tab}/new", admin, ("type", "A"), ("name", "Blog"), ("destination", "203.0.113.30"));
        await kit.SendAsync($"{tab}/records/1/delete", admin);
        Assert.Equal(3, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Equal(0, kit.Dns.Updates);
        var waiting = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("3 changes waiting", waiting);
        Assert.Contains("A record app.example.com changes from 203.0.113.21 to 203.0.113.99", waiting);
        Assert.Contains("New A record blog.example.com: 203.0.113.30", waiting);
        Assert.Contains("A record example.com (203.0.113.200) is deleted", waiting);
        var part = await Part(kit, $"/domains/{id}/dns/records", admin);                        // the rows carry the waiting change over them
        Assert.Contains("will change", part);
        Assert.Contains("will be deleted", part);
        Assert.Contains("blog.example.com", part);

        // a wrong value is said at its field, with what was typed, and nothing is staged
        var wrong = await kit.SendAsync($"{tab}/new", admin, ("type", "A"), ("name", "x"), ("destination", "not-an-address"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        var html = await PagesKit.Text(wrong);
        Assert.Contains("Not an IPv4 address.", html);
        Assert.Contains("value=\"not-an-address\"", html);
        Assert.Equal(3, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        var many = await kit.SendAsync($"{tab}/new", admin, ("type", "CNAME"), ("name", ""), ("destination", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, many.StatusCode);                     // the CNAME at the apex and the missing value, together
        var manyHtml = await PagesKit.Text(many);
        Assert.Contains("A CNAME cannot stand at the domain itself.", manyHtml);
        Assert.Contains("Please fill this in.", manyHtml);

        // take one back
        await kit.SendAsync($"{tab}/unstage", admin, ("item", Item(waiting, 1)));
        Assert.Equal(2, await kit.ScalarAsync<long>("select count(*) from dns_staged"));

        // the preview reads the live zone (one login) and shows what would be sent; deleting the apex record asks for its name to be confirmed
        var review = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin));
        Assert.Equal(1, kit.Dns.Lists - 1);
        Assert.Equal(0, kit.Dns.Updates);
        Assert.Contains("A record app.example.com changes from 203.0.113.21 to 203.0.113.99", review);
        Assert.Contains("name=\"confirm\" value=\"example.com\"", review);
        Assert.Contains("I confirm the change to example.com", review);
        var digest = Expect().Match(review).Groups[1].Value;
        Assert.NotEmpty(digest);

        // the apply without the tick on the names is refused and shows the preview again; nothing is sent
        var noTick = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", digest), ("confirm", "example.com")));
        Assert.Contains("Please tick the box.", noTick);
        Assert.Equal(0, kit.Dns.Updates);

        // the zone changes at the provider after the preview: the apply does not write, the preview is made again for the person to look at
        kit.Dns.Zone.Add(new("9", "extra", "A", null, "203.0.113.77"));
        var stale = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", digest), ("confirm", "example.com"), ("ack", "1")));
        Assert.Contains("The zone changed after the preview", stale);
        Assert.Equal(0, kit.Dns.Updates);
        Assert.Equal(2, await kit.ScalarAsync<long>("select count(*) from dns_staged"));         // still waiting
        var fresh = Expect().Match(stale).Groups[1].Value;
        Assert.NotEqual(digest, fresh);

        // the apply with the new digest sends exactly what was previewed, reads it back and clears the list
        var done = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", fresh), ("confirm", "example.com"), ("ack", "1")));
        Assert.Contains("Done and read back: the provider holds exactly this.", done);
        Assert.Equal(1, kit.Dns.Updates);
        Assert.Equal("203.0.113.99", kit.Dns.Zone.Single(z => z.Id == "2").Destination);
        Assert.DoesNotContain(kit.Dns.Zone, z => z.Id == "1");
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Equal("applied", await kit.ScalarAsync<string>("select result from dns_changes order by id desc limit 1"));
        Assert.Equal("Test Admin", await kit.ScalarAsync<string>("select actor_name from dns_changes order by id desc limit 1"));
        // nothing waits, so a post of the review leads back to the tab, and a get never previews
        Assert.Equal($"/domains/{id}", (await kit.SendAsync($"{tab}/review", admin)).Headers.Location!.OriginalString);
        Assert.Equal($"/domains/{id}", (await kit.GetAsync($"{tab}/review", admin)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Staged_changes_belong_to_a_person_and_a_domain_live_24_hours_and_can_be_discarded()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        var other = await kit.AddPersonAsync("Other Admin", "admin");
        var (_, domain2) = await kit.AddDomainAsync("example.org");
        await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        await kit.SendAsync($"/domains/{id}/dns/new", admin, ("type", "A"), ("name", "one"), ("destination", "203.0.113.1"));
        var mine = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("1 change waiting", mine);

        // another person sees none of it and cannot take it back; another domain has its own list
        Assert.DoesNotContain("changes waiting", await kit.PageAsync($"/domains/{id}", other));
        Assert.DoesNotContain("change waiting", await kit.PageAsync($"/domains/{domain2}", admin));
        await kit.SendAsync($"/domains/{id}/dns/unstage", other, ("item", Item(mine)));
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        await kit.SendAsync($"/domains/{id}/dns/discard", other);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Equal($"/domains/{id}", (await kit.SendAsync($"/domains/{id}/dns/review", other)).Headers.Location!.OriginalString);   // nothing of theirs waits: no preview, no provider
        Assert.Equal(1, kit.Dns.Lists);

        // after 24 hours a change is gone from the page, from the preview and from the table; the next change of the list removes the row
        await kit.ExecAsync("update dns_staged set created_at = now() - interval '25 hours'");
        Assert.DoesNotContain("change waiting", await kit.PageAsync($"/domains/{id}", admin));
        Assert.Equal($"/domains/{id}", (await kit.SendAsync($"/domains/{id}/dns/review", admin)).Headers.Location!.OriginalString);
        await kit.SendAsync($"/domains/{id}/dns/new", admin, ("type", "A"), ("name", "two"), ("destination", "203.0.113.2"));
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged where created_at < now() - interval '24 hours'"));

        // a change of a record that already waits takes the place of the old one; discard throws the rest away
        await kit.SendAsync($"/domains/{id}/dns/records/2/edit", admin, ("type", "A"), ("name", "app"), ("destination", "203.0.113.50"));
        await kit.SendAsync($"/domains/{id}/dns/records/2/edit", admin, ("type", "A"), ("name", "app"), ("destination", "203.0.113.51"));
        Assert.Equal(2, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Contains("to 203.0.113.51", await kit.PageAsync($"/domains/{id}", admin));
        await kit.SendAsync($"/domains/{id}/dns/discard", admin);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged"));

        // a domain that goes takes its waiting changes with it
        await kit.SendAsync($"/domains/{id}/dns/new", admin, ("type", "A"), ("name", "three"), ("destination", "203.0.113.3"));
        await kit.ExecAsync("delete from domains where id = $1", id);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
    }

    [Fact]
    public async Task A_record_a_route_answers_on_needs_the_tick_to_change_or_delete_and_the_preview_warns()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        await kit.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values (gen_random_uuid(), $1, 'app', 'proxy', 'upstream', 8080)", id);
        var part = await Part(kit, $"/domains/{id}/dns/records?refresh=1", admin);
        Assert.Contains("Route", part);                                                         // the row says what hangs on it
        var edit = await kit.PageAsync($"/domains/{id}/dns/records/2/edit", admin);
        Assert.Contains("name=\"ack\"", edit);
        Assert.Contains("app.example.com is served by a route of this app.", edit);
        Assert.DoesNotContain("name=\"ack\"", await kit.PageAsync($"/domains/{id}/dns/records/1/edit", admin));

        var untick = await kit.SendAsync($"/domains/{id}/dns/records/2/edit", admin, ("type", "A"), ("name", "app"), ("destination", "203.0.113.60"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, untick.StatusCode);
        Assert.Contains("Please tick the box.", await PagesKit.Text(untick));
        var noDelete = await kit.SendAsync($"/domains/{id}/dns/records/2/delete", admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noDelete.StatusCode);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged"));

        await kit.SendAsync($"/domains/{id}/dns/records/2/delete", admin, ("ack", "1"));
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        var review = await PagesKit.Text(await kit.SendAsync($"/domains/{id}/dns/review", admin));
        Assert.Contains("app.example.com is served by a route of this app.", review);            // the warning of the preview
        Assert.Contains("name=\"confirm\" value=\"app.example.com\"", review);                    // and its name has to be confirmed
    }

    [Fact]
    public async Task An_applied_change_is_in_the_history_and_is_undone_through_a_question_a_preview_and_an_apply()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        var tab = $"/domains/{id}/dns";
        await Part(kit, tab + "/records?refresh=1", admin);
        await kit.SendAsync($"{tab}/new", admin, ("type", "TXT"), ("name", "note"), ("destination", "hello"));
        var preview = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin));
        await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", Expect().Match(preview).Groups[1].Value));
        Assert.Contains(kit.Dns.Zone, z => z.Name == "note");
        var change = await kit.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1");

        var history = await kit.PageAsync($"{tab}/history", admin);
        Assert.Contains("New TXT record note.example.com: hello", history);
        Assert.Contains("Test Admin", history);
        Assert.Contains($"href=\"{tab}/undo/{change}\"", history);
        // the deleted-record and unclear rows come from the same history; a fresh creation is a plain record in the table
        Assert.Contains("note.example.com", await Part(kit, tab + "/records", admin));

        // the question calls no provider; the post asks what the undo would write; the second post writes it
        var lists = kit.Dns.Lists;
        var ask = await kit.PageAsync($"{tab}/undo/{change}", admin);
        Assert.Contains("Undo this change?", ask);
        Assert.Equal(lists, kit.Dns.Lists);
        var look = await PagesKit.Text(await kit.SendAsync($"{tab}/undo/{change}", admin));
        Assert.Contains("A record note.example.com", look.Replace("TXT record note.example.com", "A record note.example.com"));
        Assert.Contains("is deleted", look);
        var undone = await PagesKit.Text(await kit.SendAsync($"{tab}/undo/{change}", admin, ("do", "apply"), ("expect", Expect().Match(look).Groups[1].Value)));
        Assert.Contains("Done and read back", undone);
        Assert.DoesNotContain(kit.Dns.Zone, z => z.Name == "note");
        Assert.NotNull(await kit.ScalarAsync<Guid?>("select undone_by from dns_changes where id = $1", change));
        var after = await kit.PageAsync($"{tab}/history", admin);
        Assert.Contains("Undone", after);
        // it cannot be undone twice, and the page of another domain does not find the change
        var again = await PagesKit.Text(await kit.SendAsync($"{tab}/undo/{change}", admin));
        Assert.Contains("This change cannot be undone", again);
        var (_, other) = await kit.AddDomainAsync("example.org");
        Assert.Equal(HttpStatusCode.NotFound, (await kit.GetAsync($"/domains/{other}/dns/undo/{change}", admin)).StatusCode);
    }

    [Fact]
    public async Task A_change_the_provider_did_not_confirm_is_flagged_on_its_record_and_is_resolved_by_looking_sending_again_or_forgetting()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        var tab = $"/domains/{id}/dns";
        await Part(kit, tab + "/records?refresh=1", admin);
        await kit.SendAsync($"{tab}/new", admin, ("type", "A"), ("name", "blog"), ("destination", "203.0.113.30"));
        var preview = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin));
        kit.Dns.FailReads = true;                                                               // the write goes through, the read-back fails: it is not known what the provider holds
        var result = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", Expect().Match(preview).Groups[1].Value)));
        Assert.Contains("could not be read back", result);
        kit.Dns.FailReads = false;
        var change = await kit.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1");
        Assert.Equal("unknown", await kit.ScalarAsync<string>("select result from dns_changes where id = $1", change));

        // the record is there after all: no flag. When it is not there, a row stands for it with the flag and the way to resolve it
        Assert.DoesNotContain("not confirmed", await Part(kit, tab + "/records?refresh=1", admin));
        kit.Dns.Zone.RemoveAll(z => z.Name == "blog");
        var part = await Part(kit, tab + "/records?refresh=1", admin);
        Assert.Contains("not confirmed", part);
        Assert.Contains($"href=\"{tab}/clear/{change}\"", part);

        var ask = await kit.PageAsync($"{tab}/clear/{change}", admin);
        Assert.Contains("Look at the provider", ask);
        Assert.Contains("Send again", ask);
        Assert.Contains("Forget", ask);
        Assert.Equal($"/domains/{id}?refresh=1", (await kit.SendAsync($"{tab}/clear/{change}", admin, ("do", "look"))).Headers.Location!.OriginalString);

        // send again: the same change goes on the list (it is never sent behind the person's back)
        var updates = kit.Dns.Updates;
        await kit.SendAsync($"{tab}/clear/{change}", admin, ("do", "resend"));
        Assert.Equal(updates, kit.Dns.Updates);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
        Assert.Contains("New A record blog.example.com: 203.0.113.30", await kit.PageAsync($"/domains/{id}", admin));

        // forget: the note goes away and the record is as it was
        await kit.SendAsync($"{tab}/clear/{change}", admin, ("do", "forget"));
        Assert.True(await kit.ScalarAsync<bool>("select dismissed from dns_changes where id = $1", change));
        Assert.DoesNotContain("not confirmed", await Part(kit, tab + "/records", admin));
    }

    [Fact]
    public async Task A_deleted_record_stays_in_the_table_for_a_day_with_undo_and_a_domain_without_a_provider_or_inside_another_zone_says_so()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        var tab = $"/domains/{id}/dns";
        await Part(kit, tab + "/records?refresh=1", admin);
        await kit.SendAsync($"{tab}/records/2/delete", admin);
        var preview = await PagesKit.Text(await kit.SendAsync($"{tab}/review", admin));
        await kit.SendAsync($"{tab}/review", admin, ("do", "apply"), ("expect", Expect().Match(preview).Groups[1].Value));
        var change = await kit.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1");
        var part = await Part(kit, tab + "/records?refresh=1", admin);
        Assert.Contains("deleted", part);                                                      // a deleted record says so beside its name
        Assert.Contains($"href=\"{tab}/undo/{change}\"", part);
        await kit.ExecAsync("update dns_changes set at = now() - interval '25 hours'");
        Assert.DoesNotContain($"/undo/{change}", await Part(kit, tab + "/records", admin));      // after a day it is only in the history

        // a domain without a provider: no records, a way to connect one, no page of the records
        var none = (await kit.Store.CreateDomainAsync(new Caddy.Proxy.DomainData(Guid.Empty, "plain.example.net", "single", true, "http", null, true))).Value.Id;
        var noneTab = await kit.PageAsync($"/domains/{none}", admin);
        Assert.Contains("no DNS provider yet", noneTab);
        Assert.Contains($"href=\"/domains/{none}/edit\"", noneTab);
        Assert.DoesNotContain("/dns/records", noneTab);
        Assert.Equal($"/domains/{none}", (await kit.GetAsync($"/domains/{none}/dns/new", admin)).Headers.Location!.OriginalString);
        // a name inside the zone of another domain of this app is no zone of its own
        var sub = (await kit.Store.CreateDomainAsync(new Caddy.Proxy.DomainData(Guid.Empty, "os.example.com", "single", true, "http", null, true))).Value.Id;
        var subTab = await kit.PageAsync($"/domains/{sub}", admin);
        Assert.Contains("DNS provider", subTab);
        var inside = (await kit.Store.CreateDomainAsync(new Caddy.Proxy.DomainData(Guid.Empty, "lab.example.com", "single", true, "dns", (await kit.Store.ProvidersPageAsync(new Base.Core.PageRequest(10, null))).Items[0].Id, true))).Value.Id;
        var insideTab = await kit.PageAsync($"/domains/{inside}", admin);
        Assert.Contains("in the zone of the domain above it", insideTab);
        Assert.Contains($"href=\"/domains/{id}\"", insideTab);
        Assert.DoesNotContain("/dns/records", insideTab);
    }

    [Fact]
    public async Task Every_page_and_every_post_of_the_DNS_tab_refuses_a_person_without_the_permission_and_a_post_without_its_token()
    {
        var (kit, admin, id) = await StartAsync();
        await using var _ = kit;
        var guest = await kit.AddPersonAsync("Test Guest", "guest");
        var change = Guid.NewGuid();
        var tab = $"/domains/{id}/dns";
        string[] gets = [tab, tab + "/records", tab + "/new", tab + "/records/2/edit", tab + "/records/2/delete", tab + "/history", tab + "/review", tab + "/undo/" + change, tab + "/clear/" + change];
        foreach (var url in gets)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.GetAsync(url, guest)).StatusCode);
            Assert.True((await kit.Client.GetAsync(url)).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther or HttpStatusCode.Redirect, url);
        }
        string[] posts = [tab + "/new", tab + "/records/2/edit", tab + "/records/2/delete", tab + "/review", tab + "/unstage", tab + "/discard", tab + "/undo/" + change, tab + "/clear/" + change];
        foreach (var url in posts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendAsync(url, guest, ("destination", "203.0.113.1"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin, [new("destination", "203.0.113.1")], token: null))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin, [new("destination", "203.0.113.1")], origin: "https://evil.example"))).StatusCode);
        }
        // the pages that only take a post answer a get with 405
        foreach (var url in new[] { tab + "/unstage", tab + "/discard" })
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.GetAsync(url, admin)).StatusCode);
        Assert.Equal(0, kit.Dns.Lists + kit.Dns.Updates);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_staged"));
    }
}
