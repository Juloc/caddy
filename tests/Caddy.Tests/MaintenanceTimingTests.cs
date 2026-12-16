using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>
/// How long a PUT of the wait page waits until the proxy runs it (ARCHITECTURE.md, section 15), with the real worker loop (real time) and a fake proxy: the time the worker adds to the apply itself.
/// A fake apply takes no time, so these are the worker's own delays; the apply's own duration against a real proxy comes on top (measured by hand, see the section).
/// </summary>
public sealed class MaintenanceTimingTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    public MaintenanceTimingTests(TestDb t) { _t = t; }

    private sealed class FakeSettings : IProxySettingsSource
    {
        public Task<ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(new ProxySettings(AppUrl: "https://caddy.example.com"));
    }

    private sealed record Rig(AppService Service, AppPrincipal Who, FakeGateway Gateway, FakeLock Lock, AppApplier Applier, ApplyEngine Engine, CancellationTokenSource Stop);

    private async Task<Rig> Start()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        var proxy = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        var revisions = new RevisionStore(_t.Db);
        var store = new AppStore(_t.Db, new SettingsStore(_t.Db), TimeProvider.System);
        var limiter = new AppLimiter(TimeProvider.System);
        var door = new AppDoor(store, limiter, TimeProvider.System);
        var gateway = new FakeGateway(); var gate = new FakeLock(); var data = new FakeData(); var settings = new FakeSettings();
        var engine = new ApplyEngine(gateway, gate, new SnapshotSource(proxy), settings, data, revisions) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        var applier = new AppApplier(store, engine, revisions, null, TimeProvider.System, NullLogger<AppApplier>.Instance);
        var service = new AppService(store, limiter, applier, revisions, settings, TimeProvider.System);
        var domain = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, domain);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, enabled) values ($1, $2, 'todo', 'proxy', 'todo', 8080, true)", default, Ids.New(), domain);
        var made = await store.CreateAsync(new GrantInput("docker", "Docker", null, null, false, "any", [domain], [], true, 20, 20, 100, GrantKinds.Installer));
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7"); ctx.Request.Headers.Authorization = "Bearer " + made.Value.Key; ctx.Request.Path = "/api/apps/v1/grant";
        Assert.True(await door.CheckAsync(ctx));
        Assert.True((await engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default)).Ok);   // the live revision
        var stop = new CancellationTokenSource();
        await applier.StartAsync(stop.Token);
        return new(service, (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!, gateway, gate, applier, engine, stop);
    }

    private static async Task<double> UntilLive(Rig r, Func<string, bool> live, Stopwatch since)
    {
        while (since.Elapsed < TimeSpan.FromSeconds(60) && !live(r.Gateway.Running ?? "")) await Task.Delay(20);
        Assert.True(live(r.Gateway.Running ?? ""), "the proxy never ran it");
        return since.Elapsed.TotalSeconds;
    }

    private static void Say(string what, double seconds) =>
        File.AppendAllText(Environment.GetEnvironmentVariable("MAINTENANCE_TIMING_FILE") ?? Path.Combine(Path.GetTempPath(), "maintenance-timing.txt"), $"{what}: {seconds:F2} s\n");

    [Fact]
    public async Task The_page_is_live_within_a_few_seconds_also_right_after_another_apply_and_while_one_is_running()
    {
        var r = await Start();
        try
        {
            await Task.Delay(500);   // the worker's first round, at its start, has run
            // an apply by an app a moment ago (the one-minute gap would hold back a plain ask)
            await r.Service.PutInstallerAsync(r.Who, "new.example.com", new InstallerBody("new:80", "internet", null), default);
            var asked = Stopwatch.StartNew();
            var plain = await UntilLive(r, j => j.Contains("new.example.com"), asked);
            Say("a plain ask (route change) in the same moment, for comparison", plain);

            // 1. normal case, right after that apply: the mark skips the coalescing and the one-minute gap
            var one = Stopwatch.StartNew();
            Assert.Equal(200, (await r.Service.MaintenanceAsync(r.Who, "todo.example.com", new(true), default)).Status);
            var normal = await UntilLive(r, j => j.Contains("\"errors\""), one);
            Say("mark on, normal case, right after another apply", normal);
            Assert.True(normal < 3, $"{normal:F2} s");

            // 2. an apply is running (the lock is held for 4 s): the worker finds it busy and asks again in two seconds
            IAsyncDisposable? busy = null;
            for (var i = 0; i < 100 && busy is null; i++) { busy = await r.Lock.TryAcquireAsync(default); if (busy is null) await Task.Delay(50); }   // the apply of the mark ends (seals) a moment after the proxy runs it
            Assert.NotNull(busy);
            var two = Stopwatch.StartNew();
            Assert.Equal(200, (await r.Service.MaintenanceAsync(r.Who, "todo.example.com", new(false), default)).Status);
            await Task.Delay(4000); await busy!.DisposeAsync();
            var held = await UntilLive(r, j => !j.Contains("\"errors\""), two);
            Say("mark off, an apply running for 4 s (lock held)", held);
            Assert.True(held < 4 + 2 + 3, $"{held:F2} s");
        }
        finally { await r.Stop.CancelAsync(); await r.Applier.StopAsync(default); }
    }
}
