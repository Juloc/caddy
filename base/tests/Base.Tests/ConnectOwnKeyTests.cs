using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The key an app makes for the hub it is install-linked to, from its own code (<see cref="HubGrantKeys"/>, decision 752): made through the one write of connect, only for the rights the app declares, refused without a hub link,
/// and a second call replaces the first key. Through the start app, throwaway values only.
/// </summary>
public sealed class ConnectOwnKeyTests
{
    private static readonly ConnectScope Manage = new("apps.manage", "connect.scope.demo");

    private static async Task<(TestDb Db, StartAppKit Kit, HubGrantKeys Keys)> StartAsync(bool linked, bool address = true)
    {
        var db = await TestDb.CreateAsync(migrate: false);
        var kit = await StartAppKit.StartAsync(db, options: o => o with { Connect = new ConnectOptions { Scopes = [ConnectScope.Tools, Manage] } });
        if (linked)
            await db.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values ($1, 'https://hub.example', 'hub', 'The hub', 'https://hub.example', $2, now())", Guid.NewGuid(), new[] { "signin" });
        if (linked)
        {
            await db.ExecAsync("insert into instance_settings (key, value) values ('hub.url', '\"https://hub.example\"'::jsonb), ('hub.enabled', 'true'::jsonb)");
        }
        if (address) kit.App.Services.GetRequiredService<PasskeySite>().Apply("\"https://app.example\"");
        return (db, kit, kit.App.Services.GetRequiredService<HubGrantKeys>());
    }

    [Fact]
    public async Task A_key_is_made_for_the_hub_with_the_declared_rights_and_the_history_line_has_no_key()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: true);
        await using var _ = kit; await using var __ = db;
        var made = await keys.MakeAsync(["apps.manage"], ct);
        Assert.True(made.Ok);
        Assert.Equal("https://hub.example", made.Value.HubOrigin);
        var app = await kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(made.Value.Key, "apps.manage", ct, "192.0.2.1");
        Assert.NotNull(app);
        Assert.Equal("https://hub.example#own-key", app!.Origin);          // a row of its own
        Assert.Equal("https://app.example", app.BaseUrl);
        Assert.Null(await kit.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(made.Value.Key, "tools", ct, "192.0.2.1"));          // only the right it was made with
        var line = await db.ScalarAsync<string>("select detail from account_audit where event = 'connect.own_key'");
        Assert.Contains("https://hub.example", line);
        Assert.Contains("apps.manage", line);
        Assert.DoesNotContain(made.Value.Key, await db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));
        Assert.DoesNotContain(made.Value.Key, await db.ScalarAsync<string>("select string_agg(key_hash, ' ') from connected_apps"));      // only the hash is stored
    }

    [Fact]
    public async Task The_hubs_own_grant_is_untouched_and_a_second_call_replaces_only_the_own_key()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: true);
        await using var _ = kit; await using var __ = db;
        var apps = kit.App.Services.GetRequiredService<ConnectedApps>();
        var toolsKey = ConnectRules.NewKey();
        await db.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://hub.example', 'The hub', 'https://hub.example/back', $2, $3, now(), 'ai', 'https://app.example')", Guid.NewGuid(), new[] { "tools" }, ConnectRules.Hash(toolsKey));
        var first = (await keys.MakeAsync(["apps.manage"], ct)).Value.Key;
        Assert.NotNull(await apps.CheckAsync(toolsKey, "tools", ct, "192.0.2.1"));          // the earlier grant still works
        Assert.Equal("ai", await db.ScalarAsync<string>("select client_id from connected_apps where origin = 'https://hub.example'"));
        var second = (await keys.MakeAsync(["apps.manage"], ct)).Value.Key;
        Assert.Null(await apps.CheckAsync(first, "apps.manage", ct, "192.0.2.1"));
        Assert.NotNull(await apps.CheckAsync(second, "apps.manage", ct, "192.0.2.1"));
        Assert.NotNull(await apps.CheckAsync(toolsKey, "tools", ct, "192.0.2.1"));
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    [Fact]
    public async Task A_hub_that_is_switched_off_or_has_another_address_is_not_the_linked_one()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: true);
        await using var _ = kit; await using var __ = db;
        await db.ExecAsync("update instance_settings set value = 'false'::jsonb where key = 'hub.enabled'");
        Assert.Equal("connect.no_hub", (await keys.MakeAsync(["apps.manage"], ct)).Error!.Code);
        await db.ExecAsync("update instance_settings set value = 'true'::jsonb where key = 'hub.enabled'");
        await db.ExecAsync("update instance_settings set value = '\"https://other.example\"'::jsonb where key = 'hub.url'");
        Assert.Equal("connect.no_hub", (await keys.MakeAsync(["apps.manage"], ct)).Error!.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from connected_apps"));
    }

    [Fact]
    public async Task A_right_the_app_does_not_declare_is_refused_and_nothing_is_written()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: true);
        await using var _ = kit; await using var __ = db;
        foreach (var scopes in new[] { new[] { "admin" }, new[] { "apps.manage", "admin" }, Array.Empty<string>() })
        {
            var refused = await keys.MakeAsync(scopes, ct);
            Assert.False(refused.Ok);
        }
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'connect.own_key'"));
    }

    [Fact]
    public async Task Without_a_hub_link_or_without_an_address_of_its_own_the_key_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: false);
        await using (kit) await using (db)
        {
            var none = await keys.MakeAsync(["apps.manage"], ct);
            Assert.False(none.Ok);
            Assert.Equal("connect.no_hub", none.Error!.Code);
            Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from connected_apps"));
        }
        var (db2, kit2, keys2) = await StartAsync(linked: true, address: false);
        await using (kit2) await using (db2)
        {
            Assert.Equal("connect.address", (await keys2.MakeAsync(["apps.manage"], ct)).Error!.Code);
            Assert.Equal(0L, await db2.ScalarAsync<long>("select count(*) from connected_apps"));
        }
    }

    [Fact]
    public async Task A_second_call_replaces_the_first_key_and_the_old_one_stops()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, kit, keys) = await StartAsync(linked: true);
        await using var _ = kit; await using var __ = db;
        var apps = kit.App.Services.GetRequiredService<ConnectedApps>();
        var first = (await keys.MakeAsync(["apps.manage"], ct)).Value.Key;
        var second = (await keys.MakeAsync(["apps.manage", "tools"], ct)).Value.Key;
        Assert.NotEqual(first, second);
        Assert.Null(await apps.CheckAsync(first, "apps.manage", ct, "192.0.2.1"));
        Assert.NotNull(await apps.CheckAsync(second, "apps.manage", ct, "192.0.2.1"));
        Assert.NotNull(await apps.CheckAsync(second, "tools", ct, "192.0.2.1"));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from connected_apps"));            // one own row per hub
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'connect.own_key'"));
    }
}
