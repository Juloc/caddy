using System.Net;
using Base.Core;
using Caddy.Dns;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The DDNS pages of a domain (group A of the pilot): a job is made after the first run was looked at (the provider is called by that post, never by a GET), edited with the same look when it would take over a record, paused and resumed from its row, resolved when the
/// provider holds another value, and deleted after a question. The counterpart of the 0.x dialog whose preview was live.
/// </summary>
public sealed class DdnsPageTests
{
    private static async Task<(PagesKit Kit, Who Admin, Guid Provider, Guid Domain)> StartAsync()
    {
        var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var (provider, domain) = await kit.AddDomainAsync();
        return (kit, admin, provider, domain);
    }

    [Fact]
    public async Task A_job_is_made_only_after_the_first_run_was_looked_at_and_every_wrong_field_is_named()
    {
        var (kit, admin, _, id) = await StartAsync();
        await using var _ = kit;
        var page = $"/domains/{id}/ddns/new";
        var form = await kit.PageAsync(page, admin);
        Assert.Contains("<dialog class=\"sheet as-page size-l\"", form);
        Assert.Contains("Look at the first run", form);
        Assert.Equal(0, kit.Dns.Lists + kit.Finder.Asked);                                       // the GET asks nobody

        // the first post asks the address service and the zone and shows what the first run would do; nothing is made
        var look = await kit.SendAsync(page, admin, ("do", "preview"), ("recordType", "A"), ("name", " Home "), ("every", "900"), ("keepOnMyAddress", "1"));
        var html = await PagesKit.Text(look);
        Assert.Equal(HttpStatusCode.OK, look.StatusCode);
        Assert.Contains("The record does not exist: the first run creates it with 198.51.100.7.", html);
        Assert.Contains("value=\"home\"", html);                                                 // what was typed comes back, in lower case
        Assert.Contains("Make the job", html);
        Assert.Contains("name=\"do\" value=\"confirm\"", html);
        Assert.Equal(1, kit.Finder.Asked);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from ddns_jobs"));

        // only the post that confirms makes it
        var made = await kit.SendAsync(page, admin, ("do", "confirm"), ("recordType", "A"), ("name", "home"), ("every", "900"), ("keepOnMyAddress", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        Assert.Equal($"/domains/{id}#ddns", made.Headers.Location!.OriginalString);
        Assert.Equal(("home", "A", 900, true), (await kit.ScalarAsync<string>("select name from ddns_jobs"), await kit.ScalarAsync<string>("select record_type from ddns_jobs"), await kit.ScalarAsync<int>("select interval_seconds from ddns_jobs"), await kit.ScalarAsync<bool>("select keep_on_my_address from ddns_jobs")));
        var tab = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("home.example.com", tab);
        Assert.Contains("New", tab);                                                             // its state until the first run

        // a name that is no name, and a job that exists already, are said at the form
        var bad = await kit.SendAsync(page, admin, ("do", "preview"), ("recordType", "A"), ("name", "bad name!"), ("every", "300"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("This is not valid.", await PagesKit.Text(bad));
        Assert.Contains("value=\"bad name!\"", await PagesKit.Text(await kit.SendAsync(page, admin, ("do", "preview"), ("recordType", "A"), ("name", "bad name!"), ("every", "300"))));
        var twice = await kit.SendAsync(page, admin, ("do", "confirm"), ("recordType", "A"), ("name", "home"), ("every", "300"));
        Assert.NotEqual(HttpStatusCode.SeeOther, twice.StatusCode);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from ddns_jobs"));
    }

    [Fact]
    public async Task A_job_is_paused_and_resumed_from_its_row_edited_and_deleted_after_a_question()
    {
        var (kit, admin, provider, id) = await StartAsync();
        await using var _ = kit;
        var job = Guid.NewGuid();
        await kit.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, state, last_value) values ($1, $2, $3, 'home', 'A', 300, 'ok', '198.51.100.7')", job, id, provider);
        var tab = $"/domains/{id}";

        // the row carries the small form: pause now, back to the page it came from
        var list = await kit.PageAsync(tab, admin);
        Assert.Contains($"action=\"/ddns/{job}/enabled\"", list);
        Assert.Contains($"href=\"/ddns/{job}\"", list);
        var paused = await kit.SendAsync($"/ddns/{job}/enabled", admin, ("enabled", "0"), ("next", tab));
        Assert.Equal(tab, paused.Headers.Location!.OriginalString);
        Assert.False(await kit.ScalarAsync<bool>("select enabled from ddns_jobs where id = $1", job));
        Assert.Contains("Paused", await kit.PageAsync(tab, admin));
        await kit.SendAsync($"/ddns/{job}/enabled", admin, ("enabled", "1"), ("next", "https://evil.example/"));
        Assert.True(await kit.ScalarAsync<bool>("select enabled from ddns_jobs where id = $1", job));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.GetAsync($"/ddns/{job}/enabled", admin)).StatusCode);

        // edit: how often it checks changes at once; the name and the type are shown and cannot change
        var edit = await kit.PageAsync($"/ddns/{job}", admin);
        Assert.Contains("home.example.com", edit);
        Assert.DoesNotContain("name=\"recordType\"", edit);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendAsync($"/ddns/{job}", admin, ("do", "save"), ("every", "3600"))).StatusCode);
        Assert.Equal(3600, await kit.ScalarAsync<int>("select interval_seconds from ddns_jobs where id = $1", job));

        // taking over an existing record is the step that overwrites a value somebody else set: it asks for the first-run look, and only the second post saves it
        var look = await PagesKit.Text(await kit.SendAsync($"/ddns/{job}", admin, ("do", "save"), ("every", "3600"), ("keepOnMyAddress", "1")));
        Assert.Contains("The record does not exist: the first run creates it with 198.51.100.7.", look);
        Assert.False(await kit.ScalarAsync<bool>("select keep_on_my_address from ddns_jobs where id = $1", job));
        await kit.SendAsync($"/ddns/{job}", admin, ("do", "confirm"), ("every", "3600"), ("keepOnMyAddress", "1"));
        Assert.True(await kit.ScalarAsync<bool>("select keep_on_my_address from ddns_jobs where id = $1", job));

        // delete: the question first; the record stays as it is
        var ask = await kit.PageAsync($"/ddns/{job}/delete", admin);
        Assert.Contains("Delete this job?", ask);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from ddns_jobs"));
        var gone = await kit.SendAsync($"/ddns/{job}/delete", admin);
        Assert.Equal(tab + "#ddns", gone.Headers.Location!.OriginalString);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from ddns_jobs"));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.GetAsync($"/ddns/{job}", admin)).StatusCode);
    }

    [Fact]
    public async Task A_value_changed_elsewhere_is_flagged_on_the_record_and_resolved_on_the_page_of_the_job()
    {
        var (kit, admin, provider, id) = await StartAsync();
        await using var _ = kit;
        var job = Guid.NewGuid();
        await kit.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, state, state_detail, last_value) values ($1, $2, $3, 'home', 'A', 'changed_elsewhere', 'ddns.found 203.0.113.9', '198.51.100.7')", job, id, provider);
        var tab = $"/domains/{id}/dns";

        // the table flags the name the job keeps (a row stands for it when the provider holds nothing under that name) and leads to the job
        var part = await Part(kit, tab + "/records?refresh=1", admin);
        Assert.Contains("changed elsewhere", part);
        Assert.Contains($"href=\"/ddns/{job}\"", part);
        var edit = await kit.PageAsync($"/ddns/{job}", admin);
        Assert.Contains("holds another value at the provider than this job set", edit);
        Assert.Contains("name=\"do\" value=\"take_theirs\"", edit);
        Assert.Contains("name=\"do\" value=\"write_mine\"", edit);
        Assert.Contains("found 203.0.113.9", await kit.PageAsync($"/domains/{id}", admin));

        // "write my value again": the job keeps the name on this address again and runs at once
        await kit.SendAsync($"/ddns/{job}", admin, ("do", "write_mine"), ("every", "300"));
        Assert.Equal(("new", true), (await kit.ScalarAsync<string>("select state from ddns_jobs where id = $1", job), await kit.ScalarAsync<bool>("select keep_on_my_address from ddns_jobs where id = $1", job)));
        // "take the provider's value": the job is paused
        await kit.ExecAsync("update ddns_jobs set state = 'changed_elsewhere' where id = $1", job);
        await kit.SendAsync($"/ddns/{job}", admin, ("do", "take_theirs"), ("every", "300"));
        Assert.False(await kit.ScalarAsync<bool>("select enabled from ddns_jobs where id = $1", job));
    }

    private static async Task<string> Part(PagesKit kit, string url, Who who)
    {
        var request = kit.Get(url, who);
        request.Headers.Add("X-Base-Part", "1");
        return await (await kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
    }

    // ---------- the run against the live services: what the runner does, and what the pages of the job (their services) do to it

    private static DdnsRunner Runner(PagesKit kit) => kit.App.Services.GetRequiredService<DdnsRunner>();

    private static async Task<DdnsJob> Job(PagesKit kit, Guid domain, string name, bool keep = false)
    {
        var made = await Runner(kit).CreateAsync(domain, name, "A", 60, keep, default);
        Assert.True(made.Ok, made.Error?.Code); return made.Value;
    }

    private static async Task<DdnsJob?> Run(PagesKit kit, DdnsJob j) { await Runner(kit).RunAsync((await Runner(kit).FindAsync(j.Id, default))!, default); return await Runner(kit).FindAsync(j.Id, default); }

    [Fact]
    public async Task The_first_run_changes_a_record_it_may_overwrite_only_when_the_job_was_made_to_keep_the_name_on_the_address()
    {
        var (kit, admin, _, domain) = await StartAsync();
        await using var _ = kit;
        var refused = (await Run(kit, await Job(kit, domain, "app")))!;     // app A holds 203.0.113.21, which this job did not set
        Assert.Equal("changed_elsewhere", refused.State); Assert.Equal(0, kit.Dns.Updates);
        Assert.Equal("203.0.113.21", kit.Dns.Zone.First(z => z.Id == "2").Destination);

        await kit.SendAsync($"/ddns/{refused.Id}/delete", admin);
        var kept = (await Run(kit, await Job(kit, domain, "app", keep: true)))!;
        Assert.Equal(("ok", "198.51.100.7"), (kept.State, kept.LastValue));
        Assert.Equal("198.51.100.7", kit.Dns.Zone.First(z => z.Id == "2").Destination);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_changes where kind = 'ddns' and result = 'applied'"));   // the write is in the history, by "ddns"
    }

    [Fact]
    public async Task A_job_that_was_deleted_while_its_run_was_busy_does_not_write_once_more()
    {
        var (kit, admin, _, domain) = await StartAsync();
        await using var _ = kit;
        var job = (await Run(kit, await Job(kit, domain, "home")))!;
        kit.Finder.A = kit.Finder.B = "203.0.113.50";
        job = (await Run(kit, job))!;                                        // the first sight
        await kit.ExecAsync("update ddns_jobs set last_seen_at = last_seen_at - interval '61 seconds' where id = $1", job.Id);
        var updates = kit.Dns.Updates;
        kit.Dns.OnList = async () => await kit.SendAsync($"/ddns/{job.Id}/delete", admin);   // the owner deletes it while the run reads the zone
        await Run(kit, job);
        Assert.Equal(updates, kit.Dns.Updates);
        Assert.Equal("198.51.100.7", kit.Dns.Zone.First(z => z.Name == "home").Destination);
    }

    [Fact]
    public async Task Changing_a_job_changes_only_what_is_sent_and_keeping_the_name_on_my_address_needs_the_look_again()
    {
        var (kit, admin, _, domain) = await StartAsync();
        await using var _ = kit;
        var job = await Job(kit, domain, "home");
        async Task<(int, bool, bool)> Now() => (await kit.ScalarAsync<int>("select interval_seconds from ddns_jobs where id = $1", job.Id), await kit.ScalarAsync<bool>("select enabled from ddns_jobs where id = $1", job.Id), await kit.ScalarAsync<bool>("select keep_on_my_address from ddns_jobs where id = $1", job.Id));
        await kit.SendAsync($"/ddns/{job.Id}/enabled", admin, ("enabled", "0"), ("next", "/domains"));       // only "switched off"
        Assert.Equal((60, false, false), await Now());
        await kit.SendAsync($"/ddns/{job.Id}", admin, ("do", "save"), ("every", "3600"));                    // only the interval: it does not switch the job on
        Assert.Equal((3600, false, false), await Now());
        await kit.SendAsync($"/ddns/{job.Id}", admin, ("do", "save"), ("every", "3600"), ("keepOnMyAddress", "1"));   // keep on: not without the look at the first run
        Assert.False((await Now()).Item3);
        await kit.SendAsync($"/ddns/{job.Id}", admin, ("do", "confirm"), ("every", "3600"), ("keepOnMyAddress", "1"));
        Assert.True((await Now()).Item3);
    }

    [Fact]
    public async Task A_refused_login_stops_the_job_instead_of_trying_again_and_again_the_owner_resumes_it_and_an_unreachable_provider_backs_off()
    {
        var (kit, admin, _, domain) = await StartAsync();
        await using var _ = kit;
        var job = await Job(kit, domain, "home");
        kit.Dns.Failure = new Error(ErrorKind.Failed, "dns.login_failed", "x");
        var stopped = (await Run(kit, job))!;
        Assert.Equal(("stopped", "dns.login_failed"), (stopped.State, stopped.StateDetail));
        Assert.Null(await Runner(kit).NextDueAsync(default));
        await kit.SendAsync($"/ddns/{job.Id}", admin, ("do", "resume"));
        Assert.Equal("new", (await Runner(kit).FindAsync(job.Id, default))!.State);
        kit.Dns.Failure = new Error(ErrorKind.Failed, "dns.unreachable", "x");
        var one = (await Run(kit, job))!; var first = one.NextRunAt - DateTimeOffset.UtcNow;
        var two = (await Run(kit, job))!; var second = two.NextRunAt - DateTimeOffset.UtcNow;
        Assert.Equal("error", two.State); Assert.True(second > first);       // 1 minute, then 2
    }
}
