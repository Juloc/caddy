using System.Net;
using Base.Data;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The apply window: what it lists and who made it, the warning for an address that opens, dropping one change or all of them, and a save that never takes another's change along.</summary>
public class PendingTests
{
    [Fact]
    public void An_address_opens_also_when_the_route_with_the_sign_in_over_it_goes()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        RouteData Route(string path, bool protect) => new(Guid.NewGuid(), d.Id, "app", path, "proxy", 0, true, "inherit", "up", 80, false, false, false, null, false, null, null, null, null, Protected: protect);
        var host = Route("/", false);
        var admin = Route("/admin", true);
        var before = new Snapshot([], [d], [host, admin]);
        var after = new Snapshot([], [d], [host]);
        var row = Assert.Single(PendingRows.Of(before, after, Changes.Compute(before, after), Array.Empty<Author>().ToLookup(_ => Guid.Empty), new Dictionary<Guid, string>()));
        Assert.Equal("removed", row.Kind);
        Assert.True(row.Opens);
        Assert.Equal(Reach.SignIn, row.Before);
    }

    [Fact]
    public async Task The_window_lists_every_change_with_who_made_it_and_one_change_or_all_can_be_dropped()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var __ = kit;
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('gate.appUrl', to_jsonb('https://caddy.example.com'::text))", default);   // a sign-in needs the app's own address
        var d = await kit.DomainAsync("example.com");
        var moved = await kit.RouteAsync(d, "moved", protect: true);
        var gone = await kit.RouteAsync(d, "gone");
        var (first, firstHtml) = await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest((await kit.VisitAsync("/apply", admin)).Html)));
        Assert.True(first.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(firstHtml));

        // open "moved" to everybody, delete "gone", add one
        await kit.PostAsync($"/routes/{moved}", admin, ("hostMode", "sub"), ("label", "moved"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", "9000"), ("certSource", "inherit"), ("access", "open"), ("then", "save"));
        await kit.PostAsync($"/routes/{gone}/delete", admin);
        await kit.PostAsync("/routes/new", admin, ("hostMode", "sub"), ("label", "fresh"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", "1"), ("certSource", "inherit"), ("access", "login"), ("then", "save"));

        var html = (await kit.VisitAsync("/apply", admin)).Html;
        PageKit.Dump("apply-window", html);
        Assert.Contains("Apply 3 changes", html);
        Assert.Contains("Reachable without a sign-in after applying: moved.example.com", html);
        Assert.Contains("Sign-in → Open to all", html);
        Assert.Contains("by " + await kit.Data.ScalarAsync<string>("select name from users where id = $1", default, admin.Id), html);
        Assert.Contains("Drop all", html);

        var (drop, _) = await kit.PostAsync("/apply", admin, ("do", "drop"), ("id", gone.ToString()));
        Assert.Equal(HttpStatusCode.OK, drop.StatusCode);
        Assert.Equal(1L, await kit.Data.ScalarAsync<long>("select count(*) from routes where id = $1", default, gone));      // it is back under its own number
        Assert.Contains("Apply 2 changes", (await kit.VisitAsync("/apply", admin)).Html);

        var (all, allHtml) = await kit.PostAsync("/apply/discard", admin);
        Assert.True(all.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(allHtml));
        Assert.True(await kit.Data.ScalarAsync<bool>("select protected from routes where id = $1", default, moved));
        Assert.Equal(2L, await kit.Data.ScalarAsync<long>("select count(*) from routes", default));
        Assert.Equal(0L, await kit.Data.ScalarAsync<long>("select count(*) from pending_by", default));
        Assert.Contains("The proxy runs what is in the list.", (await kit.VisitAsync("/apply", admin)).Html);
    }

    [Fact]
    public async Task Saving_a_route_applies_it_at_once_only_when_nothing_else_waits()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var one = await kit.RouteAsync(d, "one");
        await kit.PostAsync("/apply", admin, ("expect", ProxyKit.Digest((await kit.VisitAsync("/apply", admin)).Html)));
        var loads = proxy.Fake.Loads.Count;

        async Task<string> Save(int port) => PageKit.Location((await kit.PostAsync($"/routes/{one}", admin, ("hostMode", "sub"), ("label", "one"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", port.ToString()), ("certSource", "inherit"), ("access", "open"))).Response);

        Assert.Equal("/routes", await Save(9100));                          // its own change alone: applied
        Assert.Equal(loads + 1, proxy.Fake.Loads.Count);
        await kit.RouteAsync(d, "somebody-else");                           // a change of another waits
        Assert.Equal("/apply", await Save(9200));                           // nothing is applied, the window names all of it
        Assert.Equal(loads + 1, proxy.Fake.Loads.Count);
    }
}
