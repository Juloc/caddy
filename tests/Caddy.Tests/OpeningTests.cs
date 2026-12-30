using System.Net;
using Base.Data;

namespace Caddy.Tests;

/// <summary>Every address that an apply opens to everybody is said, whatever kind of change opens it: by the apply window, by a save that would apply at once, and nothing else is lost with a drop or an apply.</summary>
public class OpeningPageTests
{
    private const string Opens = "Reachable without a sign-in after applying:";

    private sealed record World(AppKit Kit, TestProxy Proxy, Person Admin) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();

        public async Task ApplyAsync()
        {
            var (response, html) = await Kit.PostAsync("/apply", Admin, ("expect", ProxyKit.Digest((await Kit.VisitAsync("/apply", Admin)).Html)));
            Assert.True(response.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(html));
        }

        public async Task<string> WindowAsync() => (await Kit.VisitAsync("/apply", Admin)).Html;

        /// <summary>What the red notice says, its folding list included: everything before the first change line.</summary>
        public async Task<string> NoticeAsync()
        {
            var html = await WindowAsync();
            var from = html.IndexOf(Opens, StringComparison.Ordinal);
            if (from < 0) return "";
            var to = html.IndexOf("tag-slot", from, StringComparison.Ordinal);
            return PageKit.Plain(to < 0 ? html[from..] : html[from..to]);
        }

        public Task SqlAsync(string sql, params object[] args) => Kit.Data.ExecAsync(sql, default, args);
    }

    private static async Task<World> StartAsync()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('gate.appUrl', to_jsonb('https://caddy.example.com'::text))", default);
        return new World(kit, proxy, admin);
    }

    private static async Task<Guid> WildcardDomainAsync(World w, string name)
    {
        var provider = Guid.CreateVersion7();
        await w.SqlAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, 'netcup', 'Main', '1', '', '\\x00')", provider);
        var d = await w.Kit.DomainAsync(name);
        await w.SqlAsync("update domains set cert_plan = 'wildcard', challenge = 'dns', dns_provider_id = $2 where id = $1", d, provider);
        return d;
    }

    [Fact]
    public async Task A_wildcard_under_a_deleted_and_under_a_switched_off_route_is_said()
    {
        await using var w = await StartAsync();
        var d = await WildcardDomainAsync(w, "example.com");
        await w.Kit.RouteAsync(d, "*");
        var shut = await w.Kit.RouteAsync(d, "shut", protect: true, port: 9001);
        var off = await w.Kit.RouteAsync(d, "off", protect: true, port: 9002);
        await w.ApplyAsync();

        await w.SqlAsync("delete from routes where id = $1", shut);
        await w.SqlAsync("update routes set enabled = false where id = $1", off);
        var notice = await w.NoticeAsync();
        Assert.Contains("shut.example.com", notice);
        Assert.Contains("off.example.com", notice);
        Assert.Contains("Sign-in → Open to all", PageKit.Plain(await w.WindowAsync()));
    }

    [Fact]
    public async Task A_route_moved_to_another_path_says_that_its_old_address_falls_open()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        await w.Kit.RouteAsync(d, "app");
        var secret = await w.Kit.RouteAsync(d, "app", "/secret", protect: true, port: 9001);
        await w.ApplyAsync();

        await w.SqlAsync("update routes set path_prefix = '/other' where id = $1", secret);
        var notice = await w.NoticeAsync();
        Assert.Contains("app.example.com/secret", notice);
        Assert.DoesNotContain("app.example.com/other", notice);
        Assert.Contains("app.example.com/secret: reachable without a sign-in", PageKit.Plain(await w.WindowAsync()));   // the line of that change says it in red
    }

    [Fact]
    public async Task A_domain_that_is_switched_on_or_renamed_says_every_address_it_opens()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com", enabled: false);
        await w.Kit.RouteAsync(d, "open");
        await w.Kit.RouteAsync(d, "shut", protect: true, port: 9001);
        await w.ApplyAsync();

        await w.SqlAsync("update domains set enabled = true where id = $1", d);
        var on = await w.NoticeAsync();
        Assert.Contains("open.example.com", on);
        Assert.DoesNotContain("shut.example.com", on);
        await w.ApplyAsync();
        Assert.Empty(await w.NoticeAsync());

        await w.SqlAsync("update domains set name = 'example.net' where id = $1", d);
        var renamed = await w.NoticeAsync();
        Assert.Contains("open.example.net", renamed);
        Assert.DoesNotContain("shut.example.net", renamed);
    }

    [Fact]
    public async Task Home_only_taken_away_from_a_route_with_a_sign_in_is_said_and_is_not_red()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        var one = await w.Kit.RouteAsync(d, "one", protect: true);
        await w.SqlAsync("update routes set home_only = true where id = $1", one);
        await w.ApplyAsync();

        await w.SqlAsync("update routes set home_only = false where id = $1", one);
        var html = await w.WindowAsync();
        Assert.Contains("Sign-in, from home only → Sign-in", PageKit.Plain(html));
        Assert.DoesNotContain(Opens, html);
    }

    [Theory]
    [InlineData(false)]   // the app's route is gone
    [InlineData(true)]    // the app has only asked for the removal: the row is still there
    public async Task Drop_all_skips_a_route_an_app_made_and_drops_the_rest(bool asked)
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        var grant = Guid.CreateVersion7();
        await w.SqlAsync("insert into app_grants (id, name, label, upstream_host, upstream_port, mode, key_id, key_hash, enabled) values ($1, 'notes', 'Notes', 'notes-app', 8080, 'public', 'k1', 'x', true)", grant);
        var own = await w.Kit.RouteAsync(d, "own");
        var app = await w.Kit.RouteAsync(d, "notes", port: 9001, madeBy: grant);
        await w.ApplyAsync();

        await w.SqlAsync("update routes set upstream_port = 9999 where id = $1", own);
        await w.SqlAsync(asked ? "update routes set removal_asked = true where id = $1" : "delete from routes where id = $1", app);
        var (response, html) = await w.Kit.PostAsync("/apply/discard", w.Admin);
        Assert.True(response.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(html));
        Assert.Equal(9000, await w.Kit.Data.ScalarAsync<int>("select upstream_port from routes where id = $1", default, own));
        Assert.Equal(asked ? 1L : 0L, await w.Kit.Data.ScalarAsync<long>("select count(*) from routes where id = $1", default, app));
        Assert.Equal(0L, await w.Kit.Data.ScalarAsync<long>("select count(*) from routes where id = $1 and made_by is null", default, app));   // never the owner's own
    }

    [Fact]
    public async Task A_change_noted_while_an_apply_runs_keeps_its_author()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        var early = await w.Kit.RouteAsync(d, "early");
        var late = await w.Kit.RouteAsync(d, "late", port: 9001);
        await w.SqlAsync("insert into pending_by (route_id, actor, tool, at) values ($1, 'before', true, now() - interval '1 minute')", early);
        w.Proxy.Fake.AfterLoad = _ => w.SqlAsync("insert into pending_by (route_id, actor, tool) values ($1, 'during', true)", late).GetAwaiter().GetResult();
        await w.ApplyAsync();
        Assert.Equal(["during"], await w.Kit.Data.QueryAsync("select actor from pending_by", r => r.GetString(0), default));
    }

    [Fact]
    public async Task More_than_ten_openings_are_all_named()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        for (var i = 0; i < 14; i++) await w.Kit.RouteAsync(d, $"n{i:D2}", port: 9100 + i);
        var notice = await w.NoticeAsync();
        for (var i = 0; i < 14; i++) Assert.Contains($"n{i:D2}.example.com", notice);
        Assert.DoesNotContain("…", notice);
    }

    [Fact]
    public async Task A_save_that_opens_another_address_goes_to_the_window_and_one_that_opens_only_its_own_is_applied()
    {
        await using var w = await StartAsync();
        var d = await w.Kit.DomainAsync("example.com");
        await w.Kit.RouteAsync(d, "app");
        var secret = await w.Kit.RouteAsync(d, "app", "/secret", protect: true, port: 9001);
        await w.ApplyAsync();
        var loads = w.Proxy.Fake.Loads.Count;

        async Task<string> Save(Guid id, string label, string path, int port, string access) => PageKit.Location((await w.Kit.PostAsync($"/routes/{id}", w.Admin,
            ("hostMode", "sub"), ("label", label), ("domainId", d.ToString()), ("pathPrefix", path), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", port.ToString()), ("certSource", "inherit"), ("access", access))).Response);

        Assert.Equal("/apply", await Save(secret, "app", "/other", 9001, "login"));     // /secret falls to the open route under it
        Assert.Equal(loads, w.Proxy.Fake.Loads.Count);

        await w.ApplyAsync();
        Assert.Equal("/routes", await Save(secret, "app", "/other", 9001, "open"));     // its own address alone opens: applied
    }
}
