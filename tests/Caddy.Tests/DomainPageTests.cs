using System.Net;
using Caddy.Dns;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The pages of the domains on 1.0 (group A of the pilot): the list, the form of a domain through the browser's own forms without script, the page of a domain with its tabs, every wrong field at once, and the permission of every page and every post. The pages are
/// asked as a real person with a real session and the token of their forms, as a browser asks them (the counterpart of the 0.x tests of the domain endpoints and of its JavaScript dialog).
/// </summary>
public sealed class DomainPageTests
{
    private static async Task<(PagesKit Kit, Who Admin, Who Guest)> StartAsync()
    {
        var kit = await PagesKit.StartAsync();
        return (kit, await kit.AddPersonAsync("Test Admin", "admin"), await kit.AddPersonAsync("Test Guest", "guest"));
    }

    [Fact]
    public async Task A_domain_is_made_changed_switched_off_and_deleted_through_the_forms_alone()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        var providerId = (await kit.Store.CreateProviderAsync("Main", "12345", "", "key", "pass")).Value.Id;

        // the list is empty and says what belongs here, with the first step as a link
        var empty = await kit.PageAsync("/domains", admin);
        Assert.Contains("No domains yet", empty);
        Assert.Contains("href=\"/domains/new\"", empty);

        // the form is a dialog page; the post makes the domain (the name in lower case, trimmed) and leads to its page
        var form = await kit.PageAsync("/domains/new", admin);
        Assert.Contains("<dialog class=\"sheet as-page\"", form);
        Assert.Contains("action=\"/domains/new\"", form);
        var made = await kit.SendAsync("/domains/new", admin, ("name", "  Example.COM "), ("certPlan", "wildcard"), ("coverApex", "1"), ("challenge", "dns"), ("dnsProviderId", providerId.ToString()), ("extraWildcards", "os, Pages"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        var id = await kit.ScalarAsync<Guid>("select id from domains where name = 'example.com'");
        Assert.Equal($"/domains/{id}", made.Headers.Location!.OriginalString);
        Assert.Equal(("wildcard", "dns", true), (await kit.ScalarAsync<string>("select cert_plan from domains where id = $1", id), await kit.ScalarAsync<string>("select challenge from domains where id = $1", id), await kit.ScalarAsync<bool>("select cover_apex from domains where id = $1", id)));
        Assert.Equal("os,pages", string.Join(',', await kit.ScalarAsync<string[]>("select extra_wildcards from domains where id = $1", id)));

        // the list shows it with its plan and the proof; the address of the domain is its page
        var list = await kit.PageAsync("/domains", admin);
        Assert.Contains("example.com", list);
        Assert.Contains($"href=\"/domains/{id}\"", list);
        Assert.Equal(HttpStatusCode.OK, (await kit.GetAsync($"/domains/{id}", admin)).StatusCode);
        foreach (var (tab, section) in new[] { ("dns", "dns"), ("certs", "certs"), ("ddns", "ddns"), ("routes", "routes") })   // the old tabs lead to the sections
            Assert.Equal($"/domains/{id}#{section}", (await kit.GetAsync($"/domains/{id}/{tab}", admin)).Headers.Location!.OriginalString);

        // edit: the page shows what is stored; a single-name plan with the HTTP proof leaves out the provider, the apex setting and the extra labels
        var edit = await kit.PageAsync($"/domains/{id}/edit", admin);
        Assert.Contains("value=\"example.com\"", edit);
        Assert.Contains($"href=\"/domains/{id}/delete\"", edit);
        var changed = await kit.SendAsync($"/domains/{id}/edit", admin, ("name", "example.com"), ("certPlan", "single"), ("challenge", "http"), ("dnsProviderId", providerId.ToString()), ("extraWildcards", "os"));
        Assert.Equal(HttpStatusCode.SeeOther, changed.StatusCode);
        Assert.Equal(("single", "http", true), (await kit.ScalarAsync<string>("select cert_plan from domains where id = $1", id), await kit.ScalarAsync<string>("select challenge from domains where id = $1", id), await kit.ScalarAsync<bool>("select cover_apex from domains where id = $1", id)));
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from domains where id = $1 and (dns_provider_id is not null or cardinality(extra_wildcards) > 0)", id));

        // switch off and on: a button of the same form that changes nothing else
        Assert.Contains("Switch off", edit);
        await kit.SendAsync($"/domains/{id}/edit", admin, ("do", "toggle"), ("name", "ignored.example.com"));
        Assert.False(await kit.ScalarAsync<bool>("select enabled from domains where id = $1", id));
        Assert.Equal("example.com", await kit.ScalarAsync<string>("select name from domains where id = $1", id));
        Assert.Contains("Switch on", await kit.PageAsync($"/domains/{id}/edit", admin));
        await kit.SendAsync($"/domains/{id}/edit", admin, ("do", "toggle"));
        Assert.True(await kit.ScalarAsync<bool>("select enabled from domains where id = $1", id));

        // delete: the question first, then the post; a domain a route uses is refused and stays
        var ask = await kit.PageAsync($"/domains/{id}/delete", admin);
        Assert.Contains("Delete this domain?", ask);
        Assert.Contains($"action=\"/domains/{id}/delete\"", ask);
        await kit.ExecAsync("insert into routes (id, domain_id, label, kind, answer_status, answer_body) values (gen_random_uuid(), $1, 'app', 'answer', 200, 'ok')", id);
        var refused = await kit.SendAsync($"/domains/{id}/delete", admin);
        Assert.Equal($"/domains/{id}/edit", refused.Headers.Location!.OriginalString);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from domains"));
        await kit.ExecAsync("delete from routes");
        var deleted = await kit.SendAsync($"/domains/{id}/delete", admin);
        Assert.Equal("/domains", deleted.Headers.Location!.OriginalString);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from domains"));
    }

    [Fact]
    public async Task A_wrong_domain_shows_the_form_again_with_every_wrong_field_named_and_what_was_typed()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        var providerId = (await kit.Store.CreateProviderAsync("Main", "12345", "", "key", "pass")).Value.Id;

        // a name that is no domain, a wildcard plan and the DNS proof without a provider, extra labels that are twice in the list
        var wrong = await kit.SendAsync("/domains/new", admin, ("name", "not a domain"), ("certPlan", "wildcard"), ("challenge", "dns"), ("dnsProviderId", ""), ("extraWildcards", "os, os"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        var html = await PagesKit.Text(wrong);
        Assert.Contains("value=\"not a domain\"", html);                                           // what was typed comes back
        Assert.Contains("A domain name like example.com", html);                                               // at the name
        Assert.Contains("Please fill this in.", html);                                             // the provider the DNS proof needs
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from domains"));

        // a name that exists is said at the name field, not as an error page
        await kit.SendAsync("/domains/new", admin, ("name", "example.com"), ("certPlan", "single"), ("challenge", "http"));
        var twice = await kit.SendAsync("/domains/new", admin, ("name", "example.com"), ("certPlan", "single"), ("challenge", "http"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, twice.StatusCode);
        Assert.Contains("This domain exists already.", await PagesKit.Text(twice));

        // the wildcard needs the DNS proof: the form forces it, so a provider without keys is what is refused
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from domains"));
        await kit.ExecAsync("update dns_providers set secret_box = '\\x'::bytea where id = $1", providerId);
        var noSecret = await kit.SendAsync("/domains/new", admin, ("name", "example.org"), ("certPlan", "single"), ("challenge", "dns"), ("dnsProviderId", providerId.ToString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noSecret.StatusCode);
        Assert.Contains("This provider has no usable secret.", await PagesKit.Text(noSecret));
    }

    [Fact]
    public async Task Every_tab_of_a_domain_is_a_page_with_its_head_and_the_certificates_and_jobs_and_routes_show_what_is_stored()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        var (provider, id) = await kit.AddDomainAsync("example.com", "wildcard");
        await kit.ExecAsync("update domains set challenge = 'dns', extra_wildcards = '{os}' where id = $1", id);
        await kit.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, cert_source) values (gen_random_uuid(), $1, 'app', 'proxy', 'upstream', 8080, 'inherit')", id);
        await kit.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at) values ('*.example.com', 'caddy-probe.example.com', 'CN=Test CA', now() - interval '10 days', now() + interval '50 days 2 hours', '{*.example.com,example.com}', now())");
        await kit.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, state, last_value, last_run_at) values (gen_random_uuid(), $1, $2, 'home', 'A', 'ok', '198.51.100.7', now())", id, provider);

        var html = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("<h1", html);
        Assert.Contains("example.com", html);
        Assert.Contains($"href=\"/domains/{id}/edit\"", html);                                    // "Edit" is in the head, once, whatever the section
        Assert.Contains("*.os.example.com", html.Replace("<wbr>", ""));                           // the extra wildcard is a fact of the head
        Assert.Contains("DDNS 198.51.100.7", html);
        foreach (var section in new[] { "dns", "certs", "ddns", "routes" }) Assert.Contains($"id=\"{section}\"", html);
        Assert.Contains("href=\"/certificates?domain=example.com\"", html);                      // the certificates are on the list, not shown twice
        Assert.DoesNotContain("name=\"extraWildcards\"", html);
        Assert.Contains("home.example.com", html);
        Assert.Contains("Up to date", html);
        Assert.Contains("198.51.100.7", html);
        Assert.Contains("upstream:8080", html);
        var certs = await kit.PageAsync("/certificates?domain=example.com", admin);
        Assert.Contains("*.example.com", certs);
        Assert.Contains("50 days left", certs);

        // a domain that does not exist is 404 on every tab
        foreach (var tab in new[] { "", "/edit", "/delete" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.GetAsync($"/domains/{Guid.NewGuid()}{tab}", admin)).StatusCode);
    }

    [Fact]
    public async Task A_domain_with_more_than_five_routes_shows_five_and_links_to_all_of_them_in_Routes()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        var (_, id) = await kit.AddDomainAsync("example.com", "single");
        await kit.ExecAsync("insert into routes (id, domain_id, label, kind, answer_status, answer_body) select gen_random_uuid(), $1, 'r' || g, 'answer', 200, 'ok' from generate_series(1, 8) g", id);
        var html = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "href=\"/routes/[0-9a-f-]{36}\"").Count);
        Assert.Contains("All in Routes", html);
        Assert.Contains("href=\"/routes\"", html);
    }

    [Fact]
    public async Task The_list_of_domains_pages_by_cursor_and_shows_the_certificate_of_each()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        await kit.ExecAsync("insert into domains (id, name, cert_plan, challenge) select gen_random_uuid(), 'd' || lpad(g::text, 3, '0') || '.example.com', 'single', 'http' from generate_series(1, 60) g");
        await kit.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at) values ('d001.example.com', 'd001.example.com', 'CN=Test CA', now() - interval '10 days', now() + interval '9 days', '{d001.example.com}', now())");
        var first = await kit.PageAsync("/domains", admin);
        Assert.Contains("d001.example.com", first);
        Assert.Contains("d025.example.com", first);
        Assert.DoesNotContain("d026.example.com", first);                                         // twenty-five to a page
        Assert.Contains("data-fold-set=\"fold-domains\"", first);
        Assert.Contains("8 days left", first);                                                     // the certificate that runs out, in the colour of its state
        var next = System.Text.RegularExpressions.Regex.Match(first, "href=\"(/domains\\?after=[^\"]+)\" rel=\"next\"").Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);
        var second = await kit.PageAsync(next, admin);
        Assert.Contains("d026.example.com", second);
        Assert.DoesNotContain("d025.example.com", second);
    }

    [Fact]
    public async Task Every_page_and_every_post_of_the_domains_refuses_a_visitor_without_a_session_and_a_person_without_the_permission()
    {
        var (kit, admin, guest) = await StartAsync();
        await using var _ = kit;
        var (provider, id) = await kit.AddDomainAsync();
        var job = Guid.NewGuid();
        await kit.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type) values ($1, $2, $3, 'home', 'A')", job, id, provider);
        string[] gets = ["/domains", "/domains/new", $"/domains/{id}", $"/domains/{id}/edit", $"/domains/{id}/delete", $"/domains/{id}/dns", $"/domains/{id}/certs", $"/domains/{id}/ddns", $"/domains/{id}/routes", $"/domains/{id}/ddns/new", $"/ddns/{job}", $"/ddns/{job}/delete"];
        foreach (var url in gets)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.GetAsync(url, guest)).StatusCode);                        // a person who may do nothing
            var visitor = await kit.Client.GetAsync(url);
            Assert.True(visitor.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther or HttpStatusCode.Redirect, $"{url}: {visitor.StatusCode}");   // nobody signed in
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.GetAsync(url, admin)).StatusCode);
        }
        string[] posts = ["/domains/new", $"/domains/{id}/edit", $"/domains/{id}/delete", $"/domains/{id}/ddns/new", $"/ddns/{job}", $"/ddns/{job}/delete", $"/ddns/{job}/enabled"];
        foreach (var url in posts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendAsync(url, guest, ("name", "x.example.com"))).StatusCode);
            // a post without the token of the person's session, or from another origin, is refused before the page runs
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin, [new("name", "x.example.com")], token: null))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin, [new("name", "x.example.com")], origin: "https://evil.example"))).StatusCode);
        }
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from domains"));
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from ddns_jobs"));
    }
}
