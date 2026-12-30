using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Caddy.Apps;
using Caddy.Dns;
using Caddy.Gate;
using Caddy.Notify;
using Caddy.Protection;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Caddy;

/// <summary>
/// The app's definition (what it is, its menu, its roles with their permissions, its settings and doors) and the four calls of the base, on 1.0 (docs/DESIGN-1.0.md). The background services and the stores are
/// registered as in 0.x; every endpoint of 0.x is a service now (Service/), every screen a page (Pages/).
/// </summary>
public static class CaddyHost
{
    public const string AppIdValue = "caddy";

    /// <summary>The migration set's name stays "app": the checksums of the applied scripts belong to it (DATA-02, DATA-04).</summary>
    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(CaddyHost).Assembly, "app");

    /// <summary>
    /// The one person of Caddy is the owner, an administrator (SCOPE.md, decisions of 2026-11-24); <c>admin</c> holds every permission, so the permissions below name what a service or page needs and no other role exists. They are the keys of
    /// docs/DECISIONS.md (1.0 pilot): reads of the installation's data (<c>proxy.read</c>), its changes (<c>proxy.write</c>), the apply that changes the proxy (<c>proxy.apply</c>), the DNS (<c>dns.read</c>, <c>dns.write</c>), protection and the lists
    /// (<c>protection.*</c>, <c>shield.*</c>), the statistics (<c>stats.*</c>) and the apps of the family (<c>apps.manage</c>).
    /// </summary>
    public static BaseAppOptions Options => new(AppIdValue, "Caddy", typeof(CaddyHost).Assembly)
    {
        Description = new Localized("Manages a Caddy reverse proxy: domains, routes and certificates.", "Verwaltet einen Caddy-Reverse-Proxy: Domains, Routen und Zertifikate."),
        Icon = "shield",
        AccentColor = "#89cff0",                          // the same colour as --accent-color in Assets/app.css (COLOR-01)
        Embeddable = true,                                // only the connected, switched-on hub may show Caddy in its desk window (base decisions 464 and 467); without a linked hub nothing changes
        // the hub's AI app may call the tools ([Tool] services, docs/ROUTE-TOOLS.md) as one person, once an administrator has connected it; the scope is the only wiring
        Connect = new ConnectOptions { Scopes = [ConnectScope.Tools] },
        Start = "/overview",                              // the overview is the start page; "/" leads to it (Pages/StartPage.cs)
        Roles = [new AppRole(Roles.Admin, new Localized("Administrator", "Administration"))],
        Migrations = [Migrations],
        Settings = [.. ProxySettingRules.All, .. ProtectionSettings.Rules_, .. Caddy.Statistics.StatsSettings.Rules, .. AppStore.Rules, .. Caddy.Shield.ShieldSettings.Rules],
        // the menu shows only what exists: the pages of the pilot come one after the other
        Places =
        [
            new("/overview", "nav.overview", "home", "proxy.read"),
            new("/routes", "nav.routes", "list", "proxy.read"),
            new("/domains", "nav.domains", "globe", "proxy.read", Also: ["/certificates"]),
            new("/protection", "nav.protection", "shield", "protection.read"),
            // the phone's pill shows the first four places and "More" with the rest (base decision 477): Overview, Routes, Domains, Protection; More: Statistics, Apps, Providers
            new("/statistics", "nav.stats", "activity", "stats.read"),
            new("/apps", "nav.apps", "grid", "apps.manage"),
            new("/providers", "nav.providers", "key", "dns.read"),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
        ],
        // the gate and the door of the apps are own doors: the proxy proves itself with the gate secret, an app with its key; the session cookie never counts there (SEC-07)
        Doors = [GateEndpoints.Door, AppEndpoints.Door, Caddy.Tls.TlsAskEndpoints.Door, Caddy.Acme.AcmeDnsEndpoints.Door],
        // warnings (a target that does not answer, a certificate in trouble) go through the base's outbox to the hub (CONTRACT-04) and the base's bell and push (SHELL-05): Logic/Notify/NotifyRound.cs
        SendsHubMessages = true,
        // the widget "Proxy status" for the desk and a phone's home (SHELL-04): a part of the app at /widgets/status (Pages/Widgets/StatusWidget.cs)
        Widgets = [new("status", new Localized("Proxy status", "Proxy-Status"), [WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large], Pages.StatusWidget.Address, "proxy.read")],
        // "Afterwards you go on to {host}" under the sign-in card of a visit the gate sent away: the host is what this server checked, found by the nonce (Gate/GateVisits.cs), never read from the address
        SignInHost = Caddy.Gate.GateVisits.HostFor,
    };

    /// <summary>Makes the app (the four calls of the base, and what is Caddy's own).</summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null, Action<IServiceCollection>? replace = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        builder.AddBase(options is null ? Options : options(Options));
        AddCaddy(builder);
        replace?.Invoke(builder.Services);   // tests put their fakes (the proxy, the secret files, the wait of an apply) in place of the real ones: what is added last wins
        var app = builder.Build();
        // a never-block entry that lies inside a listed range must reach the proxy soon: the applier looks again
        app.Services.GetRequiredService<BlockService>().Changed += app.Services.GetRequiredService<Caddy.Shield.ShieldApplier>().Poke;
        // the address of the one that is connected, noted before the base's forwarded-headers step may rewrite it: the door of the apps limits and audits by it (a header can be sent by any container on the shared network)
        app.Use((ctx, next) => { ctx.Items[AppDoor.PeerKey] = ctx.Connection.RemoteIpAddress; return next(); });
        app.UseBase();
        app.MapBase();
        app.MapGate();
        app.MapAppDoor();
        Caddy.Tls.TlsAskEndpoints.MapTlsAsk(app);
        Caddy.Acme.AcmeDnsEndpoints.MapAcmeDns(app);
        Caddy.Live.CaddyLive.MapCaddyLive(app);   // the live streams of the overview and the live log, on the base's live channel (Live/CaddyLive.cs)
        // a committed write says "look again" to the live view of the proxy (it is rebuilt then, not per tick); an Execute service that writes through its own store says it with c.Wrote() (ProxyTouch)
        var live = app.Services.GetRequiredService<ProxyLive>();
        app.Services.GetRequiredService<WriteNotifier>().Subscribe(_ => live.Touch());
        // and the live channel hears the same news (nothing happens while no overview is open): the head and the tiles of the overview look again, the feed of changes looks at the history, the protection's numbers raise the tiles
        var beat = app.Services.GetRequiredService<Caddy.Live.LiveBeat>();
        var feed = app.Services.GetRequiredService<Caddy.Live.OverviewFeed>();
        var menu = app.Services.GetRequiredService<Caddy.Live.MenuCounts>();
        live.Touched += () => { beat.HeadChanged(); beat.TilesChanged(); feed.Touched(); menu.Poke(); };
        app.Services.GetRequiredService<ProtectionService>().LiveChanged += () => { beat.TilesChanged(); menu.Poke(); };
        app.Services.GetRequiredService<BlockService>().Changed += menu.Poke;
        // a job that was changed, resumed or deleted by a write service: the runner looks for the next due job again (the stores of 0.x poked it themselves)
        var ddns = app.Services.GetRequiredService<DdnsRunner>();
        app.Services.GetRequiredService<WriteNotifier>().Subscribe(_ => ddns.Poke());
        // the addresses an administrator is seen at are never blocked (review of milestone 4, point 2): noted after the answer to every request of a signed-in person (the base's hook; it never slows or fails a request)
        var owners = app.Services.GetRequiredService<OwnerAddresses>();
        app.Services.GetRequiredService<PersonRequestNotifier>().Subscribe(owners.SeenAsync);
        return app;
    }

    /// <summary>The stores, the background services and the outside doors of Caddy, registered as before 1.0.</summary>
    private static void AddCaddy(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddSingleton<ProxyStore>();
        services.AddSingleton<ProviderChecks>();
        services.AddSingleton<ProviderCallLog>();
        // TryAdd: a test that registered its own provider client (and address finder) before the app's registrations keeps it; a real start has none
        services.TryAddSingleton<IDnsClient>(sp => new LoggedDnsClient(new DnsClientRouter(), sp.GetRequiredService<ProviderCallLog>()));
        services.AddSingleton<DnsService>();
        // the challenge records of every provider but Netcup are set by the app for the proxy (ARCHITECTURE.md, section 5): the door, its token (new at every start, written for the proxy) and the one service behind it
        services.AddSingleton<AcmeDnsToken>();
        services.AddSingleton(sp => new AcmeDnsService(sp.GetRequiredService<ISnapshotSource>(), sp.GetRequiredService<DnsService>().AccountAsync, sp.GetRequiredService<IDnsClient>(), sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<AcmeDnsTokenWriter>();
        services.AddSingleton<SignIns>();
        services.AddSingleton<OwnerAddresses>();
        services.AddSingleton<BlockService>();
        services.AddSingleton(sp => { var p = ActivatorUtilities.CreateInstance<ProtectionService>(sp); sp.GetRequiredService<BlockService>().Changed += p.MarkLiveDirty; return p; });
        services.AddSingleton<ConfigFreshness>();
        services.AddSingleton<ProxyLogBook>();
        services.AddSingleton<ICertificateEvents>(sp => sp.GetRequiredService<ProxyLogBook>());   // the proxy's own log: the last certificate attempt per name, for the pages that list certificates
        services.AddHostedService<ProxyLogReader>();
        services.AddSingleton<ProxyStatusService>();
        services.AddSingleton<ProxyLive>();
        services.AddSingleton<Caddy.Live.LiveBeat>(sp => new Caddy.Live.LiveBeat(sp.GetRequiredService<LiveHub>(), sp.GetRequiredService<TextCatalog>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<Caddy.Live.OverviewFeed>();
        services.AddSingleton<Caddy.Live.MenuCounts>();
        services.AddSingleton<Base.Ui.IMenuBadges>(sp => sp.GetRequiredService<Caddy.Live.MenuCounts>());
        services.AddHostedService<Caddy.Live.MenuCountsBackground>();
        services.AddHostedService<ProtectionBackground>();
        // the statistics: one DuckDB file in the data folder of the app (BASE_DATA), next to the key file
        services.AddSingleton(sp => new Caddy.Statistics.StatsStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<TimeProvider>(), Path.Combine(builder.Configuration["BASE_DATA"] ?? "data", "stats.duckdb")));
        services.AddSingleton<Caddy.Statistics.StatsQuery>();
        services.AddSingleton<Caddy.Shield.RefusalCounter>();
        services.AddSingleton<Caddy.Statistics.HostActivity>();
        services.AddSingleton<Caddy.Statistics.AccessLogReader>();
        services.AddHostedService(sp => sp.GetRequiredService<Caddy.Statistics.AccessLogReader>());   // the one reader of the access log
        services.AddSingleton<Caddy.Statistics.StatsMaintenance>();
        services.AddHostedService(sp => sp.GetRequiredService<Caddy.Statistics.StatsMaintenance>());
        services.TryAddSingleton<IAddressFinder, AddressFinder>();
        services.AddSingleton<DdnsStore>();
        services.AddSingleton<DdnsRunner>();
        services.AddHostedService<DdnsBackground>();
        services.AddSingleton<DnsListBackground>(sp => ActivatorUtilities.CreateInstance<DnsListBackground>(sp));
        services.AddHostedService(sp => sp.GetRequiredService<DnsListBackground>());
        services.AddSingleton<GateService>();
        services.AddSingleton<ISettingsReader, SettingsReader>();
        services.AddSingleton<CustomRouteChecker>();
        services.AddSingleton<ICertificateProbe, TlsCertificateProbe>();
        services.AddSingleton<CertificateService>();
        services.AddHostedService<CertificateBackground>();
        services.AddSingleton<RevisionStore>();
        services.AddSingleton<IRevisionStore>(sp => sp.GetRequiredService<RevisionStore>());
        services.AddSingleton<ISnapshotSource, SnapshotSource>();
        services.AddSingleton<GatewaySource>();
        services.AddSingleton<DockerGateways>();   // reads /proc/net/route once, at start
        services.AddSingleton<IProxySettingsSource, ProxySettingsSource>();
        // what route targets reach (Docker's names and addresses), asked when a question needs it
        services.TryAddSingleton<ITargetResolver, DnsTargetResolver>();
        services.AddSingleton<TargetReaches>();
        // block lists and countries (milestone 8): the data, the fetching, and the one worker that applies new data from the live snapshot
        services.AddSingleton(_ => new Caddy.Shield.ShieldFetcher());
        services.AddSingleton<Caddy.Shield.ShieldService>();
        services.AddSingleton<Caddy.Shield.ShieldApplier>();
        services.AddHostedService(sp => sp.GetRequiredService<Caddy.Shield.ShieldApplier>());
        services.AddHostedService<Caddy.Shield.ShieldBackground>();
        services.AddSingleton<ISecretFiles, SecretFiles>();
        services.AddSingleton<IApplyLock, PgApplyLock>();
        services.AddSingleton<IProxyGateway, ProxyGateway>();
        services.AddSingleton<ApplyEngine>();
        services.AddSingleton<ApplyRunner>();
        services.AddHostedService<ProxyBackground>();
        // the target check: a plain TCP connect to the upstream of every enabled proxy route once a minute, the results in memory
        services.AddSingleton<TargetProbes>();
        services.AddSingleton<TargetView>();
        services.TryAddSingleton<ITargetProber, TcpTargetProber>();
        services.AddSingleton<NotifyRound>();
        services.AddHostedService<NotifyBackground>();
        services.AddSingleton<TargetProbeBackground>();
        services.AddHostedService(sp => sp.GetRequiredService<TargetProbeBackground>());
        // the apps of the family (milestone 7): the grants, the door with its limits, and the one worker that applies what the apps asked
        services.AddSingleton<AppStore>();
        services.AddSingleton<AppLimiter>();
        services.AddSingleton<AppDoor>();
        services.AddSingleton<AppService>();
        services.AddSingleton<AppApplier>();
        services.AddHostedService(sp => sp.GetRequiredService<AppApplier>());
        // the first setup from JulOS (section 16): the entry of install.json, the setup door, and what it asks of the network and the apply
        services.AddSingleton<SetupStore>();
        services.AddSingleton(sp => new SetupSeed(builder.Configuration["BASE_DATA"] ?? "data", sp.GetRequiredService<AppStore>(), sp.GetRequiredService<SetupStore>(), sp.GetRequiredService<ILogger<SetupSeed>>()));
        services.TryAddSingleton<ISetupNetwork, SetupNetwork>();
        services.TryAddSingleton<ISetupApply>(sp => sp.GetRequiredService<ApplyRunner>());
        services.AddSingleton<SetupService>();
        services.AddSingleton<MaintenanceExpiry>();   // the wait page's mark ends after at most 30 minutes (section 15)
        services.AddHostedService(sp => sp.GetRequiredService<MaintenanceExpiry>());
    }

    /// <summary>
    /// The order of the start as before: the old statistics move from PostgreSQL into the DuckDB file BEFORE migration 017 drops their tables (a failure stops the start, the container restarts and tries again, it never loses them), then the migrations, then the server.
    /// </summary>
    public static async Task StartAsync(WebApplication app)
    {
        await Caddy.Statistics.StatsMover.MoveWithRetryAsync(app.Services, app.Logger);
        // the base reads install.json at its start and refuses a file with a member it does not know: the entry for the first setup is taken out before (section 16)
        var seed = app.Services.GetRequiredService<SetupSeed>();
        seed.Take();
        await app.StartBaseAsync();
        await seed.CreateAsync();
        // the variables of the first start go into their settings once (README, Install)
        await FirstStartSettings.ApplyAsync(name => app.Configuration[name], app.Services.GetRequiredService<Npgsql.NpgsqlDataSource>(), app.Logger, proxy: app.Services.GetRequiredService<ProxyStore>());
        await app.Services.GetRequiredService<SetupService>().ResumeAsync();
        try { await app.Services.GetRequiredService<Caddy.Live.OverviewFeed>().LookAsync(); }   // the feed of the overview remembers the history it starts with
        catch (Exception e) { app.Logger.LogWarning(e, "The overview's feed could not read the history at the start"); }
        await app.StartAsync();
    }
}
