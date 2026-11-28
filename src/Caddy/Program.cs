using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Dns;
using Caddy.Gate;
using Caddy.Import;
using Caddy.Protection;
using Caddy.Proxy;

// The health check of the container: dotnet Caddy.dll health
if (await BaseApp.RunCommandAsync(args) is { } exitCode) return exitCode;
// the way out of a lock-out: dotnet Caddy.dll blocks release-all (README)
if (await Caddy.Protection.BlockCommands.RunAsync(args) is { } blockExit) return blockExit;

var builder = WebApplication.CreateSlimBuilder(args);
// The one place where the app says what it is (read by /api/about, the sign-in pages and the people management).
builder.AddBase(new BaseAppOptions("caddy", "Caddy", typeof(Program).Assembly)
{
    Description = new Localized("Manages a Caddy reverse proxy: domains, routes and certificates.", "Verwaltet einen Caddy-Reverse-Proxy: Domains, Routen und Zertifikate."),
    Icon = "shield",
    AccentColor = "#23a6a4",                          // the same colour as --accent-color in wwwroot/app.css (COLOR-01)
    Start = "/",
    ShellPaths = ["/pages/"],                         // the pages of the app belong to the offline shell
    // one person in 1.0: the owner, an administrator (SCOPE.md, decisions of 2026-11-24)
    Roles = [new AppRole("admin", new Localized("Administrator", "Administration"))],
    Migrations = [MigrationSet.FromAssembly(typeof(Program).Assembly, "app")],
    Settings = [.. ProxySettingRules.All, .. ProtectionSettings.Rules_, .. Caddy.Statistics.StatsSettings.Rules, .. AppStore.Rules, .. Caddy.Shield.ShieldSettings.Rules],
    // the gate is the one own door: the proxy proves itself with the gate secret, the session cookie never counts there (SEC-07)
    Doors = [GateEndpoints.Door, AppEndpoints.Door],
});
builder.Services.AddSingleton<ProxyStore>();
builder.Services.AddSingleton<ProviderChecks>();
builder.Services.AddSingleton<ProviderCallLog>();
builder.Services.AddSingleton<IDnsClient>(sp => new LoggedDnsClient(new NetcupClient(), sp.GetRequiredService<ProviderCallLog>()));
builder.Services.AddSingleton<DnsService>();
builder.Services.AddSingleton<OwnerAddresses>();
builder.Services.AddSingleton<BlockService>();
builder.Services.AddSingleton(sp => { var p = ActivatorUtilities.CreateInstance<ProtectionService>(sp); sp.GetRequiredService<BlockService>().Changed += p.MarkLiveDirty; return p; });
builder.Services.AddSingleton<ProxyStatusService>();
builder.Services.AddSingleton<ProxyLive>();
builder.Services.AddHostedService<ProtectionBackground>();
// the statistics: one DuckDB file in the data folder of the app (BASE_DATA), next to the key file
builder.Services.AddSingleton(sp => new Caddy.Statistics.StatsStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<TimeProvider>(), Path.Combine(builder.Configuration["BASE_DATA"] ?? "data", "stats.duckdb")));
builder.Services.AddSingleton<Caddy.Statistics.StatsQuery>();
builder.Services.AddSingleton<Caddy.Statistics.AccessLogReader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Caddy.Statistics.AccessLogReader>());   // the one reader of the access log
builder.Services.AddSingleton<Caddy.Statistics.StatsMaintenance>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Caddy.Statistics.StatsMaintenance>());
builder.Services.AddSingleton<IAddressFinder, AddressFinder>();
builder.Services.AddSingleton<DdnsRunner>();
builder.Services.AddHostedService<DdnsBackground>();
builder.Services.AddSingleton<GateService>();
builder.Services.AddSingleton<ISettingsReader, SettingsReader>();
builder.Services.AddSingleton<ImportService>();
builder.Services.AddSingleton<CustomRouteChecker>();
builder.Services.AddSingleton<ICertificateProbe, TlsCertificateProbe>();
builder.Services.AddSingleton<CertificateService>();
builder.Services.AddHostedService<CertificateBackground>();
builder.Services.AddSingleton<RevisionStore>();
builder.Services.AddSingleton<IRevisionStore>(sp => sp.GetRequiredService<RevisionStore>());
builder.Services.AddSingleton<ISnapshotSource, SnapshotSource>();
builder.Services.AddSingleton<IProxySettingsSource, ProxySettingsSource>();
// block lists and countries (milestone 8): the data, the fetching, and the one worker that applies new data from the live snapshot
builder.Services.AddSingleton(_ => new Caddy.Shield.ShieldFetcher());
builder.Services.AddSingleton<Caddy.Shield.ShieldService>();
builder.Services.AddSingleton<Caddy.Shield.ShieldApplier>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Caddy.Shield.ShieldApplier>());
builder.Services.AddHostedService<Caddy.Shield.ShieldBackground>();
builder.Services.AddSingleton<ISecretFiles, SecretFiles>();
builder.Services.AddSingleton<IApplyLock, PgApplyLock>();
builder.Services.AddSingleton<IProxyGateway, ProxyGateway>();
builder.Services.AddSingleton<ApplyEngine>();
builder.Services.AddHostedService<ProxyBackground>();
// the apps of the family (milestone 7): the grants, the door with its limits, and the one worker that applies what the apps asked
builder.Services.AddSingleton<AppStore>();
builder.Services.AddSingleton<AppLimiter>();
builder.Services.AddSingleton<AppDoor>();
builder.Services.AddSingleton<AppService>();
builder.Services.AddSingleton<AppApplier>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AppApplier>());

var app = builder.Build();
// a never-block entry that lies inside a listed range must reach the proxy soon: the applier looks again
app.Services.GetRequiredService<BlockService>().Changed += app.Services.GetRequiredService<Caddy.Shield.ShieldApplier>().Poke;
// the old statistics move from PostgreSQL into the DuckDB file BEFORE migration 017 drops their tables; a failure stops the start (the container restarts and tries again), never loses them
await Caddy.Statistics.StatsMover.MoveWithRetryAsync(app.Services, app.Logger);
await app.StartBaseAsync();
// the address of the one that is connected, noted before the base's forwarded-headers step may rewrite it: the door of the apps limits and audits by it (a header can be sent by any container on the shared network)
app.Use((ctx, next) => { ctx.Items[AppDoor.PeerKey] = ctx.Connection.RemoteIpAddress; return next(); });
app.UseBase();
// the addresses an administrator is seen at are never blocked (review of milestone 4, point 2): noted from a request that already passed the session guard ("base.identity" is the key the base keeps the person under)
app.Use(async (ctx, next) =>
{
    if (ctx.Items["base.identity"] is Base.Accounts.SessionIdentity who && who.Has(Roles.Admin))
        try { await ctx.RequestServices.GetRequiredService<OwnerAddresses>().SeenAsync(ctx.Connection.RemoteIpAddress, ctx.RequestAborted); } catch (Exception) { /* never fails a request */ }
    await next();
});
// a successful write through the API says "look again" to the live view of the proxy (it is rebuilt then, not per tick)
app.Use(async (ctx, next) =>
{
    await next();
    if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Response.StatusCode < 300 && ctx.Request.Path.StartsWithSegments("/api")) ctx.RequestServices.GetRequiredService<ProxyLive>().Touch();
});
app.MapBase();
app.MapProxyData();
app.MapProxyApply();
app.MapImport();
app.MapGate();
app.MapAppDoor();
app.MapAppGrants();
app.MapDns();
app.MapDdns();
app.MapProtection();
Caddy.Shield.ShieldEndpoints.MapShield(app);
Caddy.Statistics.StatsEndpoints.MapStats(app);
Caddy.Live.LiveEndpoints.MapLive(app);
app.Run();
return 0;

public partial class Program;
