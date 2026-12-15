using Base.Core;
using Caddy.Proxy;
using Npgsql;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Apps;

public sealed record CertificateAnswer(string State, DateTimeOffset? NotAfter);
/// <summary>The answer of the door for one host (ARCHITECTURE.md, section 11): <c>reason</c> only with a refusal (or with "asked" while the apply is blocked), <c>why</c> only with <c>name_unavailable</c> (<c>held_by_hand</c> or <c>held_by_app</c>), <c>adopted</c> only in the answer to the PUT that took a route of the owner over, <c>certificate</c> once the route is live.</summary>
public sealed record RouteAnswer(string Host, bool Protected, string State, string? Reason, DateTimeOffset? Since, CertificateAnswer? Certificate, string? Reach = null, string? Upstream = null, string? Why = null, bool? Adopted = null);
public sealed record GrantAnswer(string Name, string Label, string Mode, IReadOnlyList<string> Domains, IReadOnlyList<string> Patterns, bool AnyName, int Max, int Used, int NewNamesPerDay, bool Enabled, string Kind = GrantKinds.App);

/// <summary>What the door answers: the status, a body (none for 204 and for errors of the shape of the base) and what is written in the audit.</summary>
public sealed record DoorResult(int Status, object? Body, string? Audit, string? Host = null, int RetryAfter = 0);

/// <summary>
/// What the calls of the door do (ARCHITECTURE.md, section 11): ask, read, list, delete. The rules are <see cref="AppRules"/>; this class is the database around them
/// and the state machine of a host. It never trusts what an app sends beyond the host and the one flag.
/// </summary>
public sealed class AppService(AppStore store, AppLimiter limiter, AppApplier applier, RevisionStore revisions, IProxySettingsSource settings, TimeProvider clock, TargetView? targets = null)
{
    public static bool IsHost(string host) => host == host.ToLowerInvariant() && ProxyValidator.IsDomainName(host);

    private static DoorResult Invalid(string host, bool prot = false) => new(400, new RouteAnswer(host.Length > 253 ? host[..253] : host, prot, AppStates.Refused, AppReasons.InvalidHost, null, null), "invalid", host.Length > 253 ? null : host);

    /// <summary>The state of one host as the app sees it, or null (404): not a host of this app.</summary>
    public async Task<RouteAnswer?> StateOfAsync(GrantRow grant, string host, CancellationToken ct)
    {
        var routes = await store.RoutesOfAsync(grant.Id, ct);
        var route = routes.FirstOrDefault(r => r.Host == host);
        var refused = route is null ? await store.RefusedAsync(grant.Id, host, ct) : null;
        var live = await revisions.LiveDataAsync(ct);
        return await BuildAsync(grant, host, route, refused, live, ct);
    }

    private async Task<RouteAnswer?> BuildAsync(GrantRow grant, string host, AppRouteRow? route, RefusedRow? refused, Snapshot? live, CancellationToken ct)
    {
        RouteData? liveRoute = route is null || live is null ? null : live.Routes.FirstOrDefault(r => r.Id == route.Route.Id);
        var liveId = (await revisions.LiveAsync(ct)).RevisionId;
        var blocked = applier.IsBlocked(liveId);
        var certificate = (CertificateAnswer?)null; var valid = false;
        if (route is not null && liveRoute is { Enabled: true } && grant.View.Enabled && route.Route.Enabled && AppStates.SameAsLive(route.Route, liveRoute))
        {
            var domain = live!.Domains.FirstOrDefault(d => d.Id == route.Route.DomainId);
            var s = await settings.ReadAsync(ct);
            var info = domain is null ? null : await store.CertificateAsync(host, domain.Name, ct);
            var state = CertificateRules.State(info, host, clock.GetUtcNow(), s.WarnDays, s.CriticalDays);
            valid = state is CertificateRules.Ok or CertificateRules.Warning or CertificateRules.Critical;
            certificate = new(valid ? "valid" : state == CertificateRules.Expired ? "expired" : "pending", valid || state == CertificateRules.Expired ? info?.NotAfter : null);
        }
        var of = AppStates.Of(grant.View.Enabled, route, liveRoute, refused, blocked, valid);
        if (of is null) return null;
        return new RouteAnswer(host, route?.Route.Protected ?? false, of.State, of.Reason, route?.UpdatedAt ?? refused?.At, certificate, route is null ? null : route.Route.HomeOnly ? InstallerRules.Home : InstallerRules.Internet,
            route is not null && grant.View.IsInstaller ? $"{route.Route.UpstreamHost}:{route.Route.UpstreamPort}" : null);
    }

    // ---------- PUT

    public Task<DoorResult> PutAsync(AppPrincipal who, string host, bool wantProtected, CancellationToken ct) => PutAsync(who, host, wantProtected, null, ct);

    /// <summary>An installer's ask (ARCHITECTURE.md, section 13): the shape of the body is checked first, then the same rules as for any ask.</summary>
    public async Task<DoorResult> PutInstallerAsync(AppPrincipal who, string host, InstallerBody? body, CancellationToken ct)
    {
        if (InstallerRules.Parse(body, await OwnNamesAsync(ct)) is not { } ask) return new(400, new { state = AppStates.Refused, reason = AppReasons.InvalidRequest }, "invalid");
        return await PutAsync(who, host, ask.Protected, ask, ct);
    }

    /// <summary>The app's own names: its alias on the proxy's network and its host name (the container's own name).</summary>
    private async Task<string[]> OwnNamesAsync(CancellationToken ct) => [(await settings.ReadAsync(ct)).AppUpstream.Split(':')[0].ToLowerInvariant(), System.Net.Dns.GetHostName().ToLowerInvariant()];

    private async Task<DoorResult> PutAsync(AppPrincipal who, string host, bool wantProtected, InstallerAsk? ask, CancellationToken ct)
    {
        if (!IsHost(host)) return Invalid(host, wantProtected);
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        // the owner's route on that host is only looked at when the installer said "adopt" (its label is the first one of the name)
        var world = await store.WorldAsync(grant, await settings.ReadAsync(ct), await revisions.LiveDataAsync(ct), ct, ask is { Adopt: true } ? host.Split('.')[0] : null, DownSince);
        var reason = AppRules.Check(grant.Rule, host, wantProtected, world, ask?.Upstream);
        if (reason == AppReasons.InvalidHost) return Invalid(host, wantProtected);
        var held = world.Routes.Any(r => r.Host == host && r.MadeBy == grant.Id);
        string? why = null;
        AppStore.AdoptPlan? adopt = null;
        if (reason == AppReasons.NameUnavailable)
        {
            why = AppRules.WhyHeld(grant.Rule, host, world);
            if (ask is { Adopt: true })
            {
                var decision = AppRules.Adopt(grant.Rule, host, ask, world, clock.GetUtcNow());
                if (decision.Ok) { adopt = new(decision.Basis!, world.Hand!.First(h => h.Host == host)); reason = null; why = null; }
                else why = decision.Why;
            }
        }
        if (reason is not null)
        {
            // the refusal is the answer to this ask; a route the app holds already stays as it is (a GET still shows its state), and a host it holds nothing for is remembered as refused
            if (!held) await store.RecordRefusedAsync(grant.Id, host, reason, ct);
            return new(200, new RouteAnswer(host, wantProtected, AppStates.Refused, reason, clock.GetUtcNow(), null, Why: why), "refused:" + reason, host);
        }
        var domain = AppRules.DomainOf(world.Domains.Where(d => grant.Rule.DomainIds.Contains(d.Id)), host)!;
        var label = host[..^(domain.Name.Length + 1)];
        var retry = 0;
        var result = await store.PutRouteAsync(grant.View, domain, label, wantProtected, () => limiter.Change(who.KeyId, out retry), who.KeyId, who.Address, ct, ask, adopt);
        switch (result)
        {
            case AppStore.PutResult.GrantDisabled:   // switched off between the rules and the lock
                return new(200, new RouteAnswer(host, wantProtected, AppStates.Refused, AppReasons.GrantDisabled, clock.GetUtcNow(), null), "refused:" + AppReasons.GrantDisabled, host);
            case AppStore.PutResult.LimitReached:
                if (!held) await store.RecordRefusedAsync(grant.Id, host, AppReasons.LimitReached, ct);
                return new(200, new RouteAnswer(host, wantProtected, AppStates.Refused, AppReasons.LimitReached, clock.GetUtcNow(), null), "refused:" + AppReasons.LimitReached, host);
            case AppStore.PutResult.RateLimited: return new(429, null, "rate_limited", host, retry);
            case AppStore.PutResult.Taken:
                await store.RecordRefusedAsync(grant.Id, host, AppReasons.NameUnavailable, ct);
                return new(200, new RouteAnswer(host, wantProtected, AppStates.Refused, AppReasons.NameUnavailable, clock.GetUtcNow(), null, Why: AppReasons.HeldByHand), "refused:" + AppReasons.NameUnavailable, host);
            case AppStore.PutResult.Adopted:
                applier.Poke();
                return new(201, (await StateOfAsync(grant, host, ct)) is { } taken ? taken with { Adopted = true } : null, null, host);   // the audit row ("adopted") was written with the change
            case AppStore.PutResult.Unchanged: return new(200, await StateOfAsync(grant, host, ct), "unchanged", host);
            default:
                applier.Poke();
                return new(result is AppStore.PutResult.Created or AppStore.PutResult.Moved ? 201 : 200, await StateOfAsync(grant, host, ct), null, host);   // the audit row was written with the change
        }
    }

    /// <summary>Since when the probe has seen the route's target not answer (null: it answers, is not probed, or nothing is known: a restart forgets, and no state is no proof).</summary>
    private DateTimeOffset? DownSince(RouteData route, string host) => targets?.Of(route, host) is { State: TargetState.Down, Since: { } since } ? since : null;

    // ---------- the proposal (installer grants only)

    /// <summary>A free name for a new app (ARCHITECTURE.md, section 13): nothing is reserved, so the name can be gone when the installer comes back; the PUT says so then (name_unavailable).</summary>
    public async Task<DoorResult> ProposalAsync(AppPrincipal who, string app, CancellationToken ct, InstallerBody? asker = null)
    {
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        if (!grant.View.IsInstaller) return new(404, null, "not_found");
        // an installer that names the upstream it will ask for gets the plain name back when the PUT with adopt could take it; without a (valid) upstream the proposal is as it was
        var ask = asker is null || !InstallerRules.IsAppId(app) ? null : InstallerRules.Parse(asker, await OwnNamesAsync(ct));
        var world = await store.WorldAsync(grant, await settings.ReadAsync(ct), await revisions.LiveDataAsync(ct), ct, ask is null ? null : app, DownSince);
        var answer = InstallerRules.Propose(grant.Rule, app, await store.ProposalDomainAsync(ct), world, ask, clock.GetUtcNow());
        return new(200, answer, answer.Host is null ? "proposal:" + answer.Reason : "proposal", answer.Host);
    }

    // ---------- GET

    public async Task<DoorResult> GetAsync(AppPrincipal who, string host, CancellationToken ct)
    {
        if (!IsHost(host)) return Invalid(host);
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        return await StateOfAsync(grant, host, ct) is { } state ? new(200, state, "ok", host) : new(404, null, "not_found", host);
    }

    public async Task<DoorResult> ListAsync(AppPrincipal who, CancellationToken ct)
    {
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        var routes = await store.RoutesOfAsync(grant.Id, ct);
        var refused = await store.RefusedOfAsync(grant.Id, ct);
        var live = await revisions.LiveDataAsync(ct);
        var items = new List<RouteAnswer>();
        foreach (var r in routes) if (await BuildAsync(grant, r.Host, r, null, live, ct) is { } a) items.Add(a);
        foreach (var x in refused) if (routes.All(r => r.Host != x.Host) && await BuildAsync(grant, x.Host, null, x, live, ct) is { } a) items.Add(a);
        return new(200, new { items }, "ok");
    }

    public async Task<DoorResult> GrantAsync(AppPrincipal who, CancellationToken ct)
    {
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        var v = grant.View;
        return new(200, new GrantAnswer(v.Name, v.Label, v.Mode, [.. v.Domains.Select(d => d.Name)], v.Patterns, v.AnyName, v.MaxRoutes, v.RoutesUsed, v.NewNamesPerDay, v.Enabled, v.Kind), "ok");
    }

    // ---------- DELETE

    public async Task<DoorResult> DeleteAsync(AppPrincipal who, string host, CancellationToken ct)
    {
        if (!IsHost(host)) return Invalid(host);
        var grant = await store.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        var route = (await store.RoutesOfAsync(grant.Id, ct)).FirstOrDefault(r => r.Host == host);
        if (route is null) { await store.ForgetRefusedAsync(grant.Id, host, ct); return new(204, null, "gone", host); }   // a refused ask is forgotten; a host that is gone answers 204 as well
        if (!route.RemovalAsked)
        {
            var (today, cap) = await store.ChangesTodayAsync(grant.Id, ct);
            if (today >= cap) return new(429, null, "refused:" + AppReasons.LimitReached, host, 3600);   // the changes of a day are used up (a reload of the proxy each)
            if (!limiter.Change(who.KeyId, out var retry)) return new(429, null, "rate_limited", host, retry);
            await store.MarkRemovalAsync(grant.Id, host, ct);
            applier.Poke();
        }
        return new(202, new RouteAnswer(host, route.Route.Protected, AppStates.Removing, null, clock.GetUtcNow(), null), route.RemovalAsked ? "removing:again" : "removing", host);
    }
}
