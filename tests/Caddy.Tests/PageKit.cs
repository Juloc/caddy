using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;

namespace Caddy.Tests;

/// <summary>A person of a page test: the cookie of the session and the token of its forms (SEC-04).</summary>
internal sealed record Person(Guid Id, string Token, string FormToken);

/// <summary>What the page tests of the routes and the apply share: people with a session, a visit as a browser makes it, a form as the page's own form sends it, and a few rows put in by hand.</summary>
internal static partial class PageKit
{
    public static async Task<Person> AddAsync(this AppKit kit, string name, string role)
    {
        var (id, token) = await kit.AddPersonAsync(name, role);
        return new Person(id, token, (await kit.Data.ScalarAsync<string>("select form_token from sessions where user_id = $1 order by created_at desc limit 1", default, id))!);
    }

    public static Task<Person> AdminAsync(this AppKit kit) => kit.AddAsync("Test Admin", "admin");

    /// <summary>A role the table of roles does not know has no permission at all (the base's rule): the person of "another role" of the tests.</summary>
    public static Task<Person> OtherAsync(this AppKit kit) => kit.AddAsync("Test Other", "viewer");

    private static string Cookie(Person who) => Cookies.SessionName(new AppId(CaddyHost.AppIdValue), https: false) + "=" + who.Token;

    public static async Task<(HttpResponseMessage Response, string Html)> VisitAsync(this AppKit kit, string url, Person? who)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Accept-Language", "en");
        if (who is not null) request.Headers.Add("Cookie", Cookie(who));
        var response = await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A part of a page, asked as the page's loader asks it.</summary>
    public static async Task<(HttpResponseMessage Response, string Html)> PartAsync(this AppKit kit, string url, Person who)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Base-Part", "1"); request.Headers.Add("Accept-Language", "en"); request.Headers.Add("Cookie", Cookie(who));
        var response = await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A form as the page's own form sends it: the origin of this server, the cookie and the token of the person (none when <paramref name="who"/> is null).</summary>
    public static async Task<(HttpResponseMessage Response, string Html)> PostAsync(this AppKit kit, string url, Person? who, params (string Name, string Value)[] fields)
    {
        var pairs = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList();
        if (who is not null) pairs.Add(new("_token", who.FormToken));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(pairs) };
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        if (who is not null) request.Headers.Add("Cookie", Cookie(who));
        var response = await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>For looking at a page while a test is written: with CADDY_DUMP set to a folder the html of a visit is written there.</summary>
    public static string Dump(string name, string html)
    {
        if (Environment.GetEnvironmentVariable("CADDY_DUMP") is { Length: > 0 } dir) File.WriteAllText(Path.Combine(dir, name + ".html"), html);
        return html;
    }

    public static string Location(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    public static string Plain(string html) => WebUtility.HtmlDecode(PlainTags().Replace(html, " "));

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex PlainTags();

    // ---------- rows put in by hand (made-up names only, SEC-06)

    public static async Task<Guid> DomainAsync(this AppKit kit, string name, bool enabled = true)
    {
        var id = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, $2, 'single', true, 'http', $3)", default, id, name, enabled);
        return id;
    }

    public static async Task<Guid> RouteAsync(this AppKit kit, Guid domain, string label, string path = "/", string host = "up", int port = 9000, bool enabled = true, bool protect = false, Guid? madeBy = null)
    {
        var id = Guid.CreateVersion7();
        await kit.Data.ExecAsync(
            "insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, enabled, protected, made_by) values ($1, $2, $3, $4, 'proxy', $5, $6, $7, $8, $9)",
            default, id, domain, label, path, host, port, enabled, protect, madeBy);
        return id;
    }

    public static Task<bool> EnabledAsync(this AppKit kit, Guid route) => kit.Data.ScalarAsync<bool>("select enabled from routes where id = $1", default, route);

    public static Task<long> CountAsync(this AppKit kit, string table) => kit.Data.ScalarAsync<long>($"select count(*) from {table}", default);
}
