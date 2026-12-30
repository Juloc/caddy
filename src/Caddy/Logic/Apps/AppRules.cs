using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>What the pure rules need to know about a grant (not the key, not the upstream).</summary>
public sealed record GrantRule(Guid Id, bool Enabled, string Mode, IReadOnlyList<Guid> DomainIds, IReadOnlyList<string> Patterns, bool AnyName, int MaxRoutes, int NewNamesPerDay, string Kind = GrantKinds.App);

/// <summary>A host of a route that exists (live, asked or switched off) and who made it: null = the owner, by hand. A wildcard route is written "*.example.com".</summary>
public sealed record WorldRoute(string Host, Guid? MadeBy, string? Upstream = null, bool Gated = false);

/// <summary>A route with a sign-in or an access group (in the tables or in what runs): its host, who made it (null = the owner) and where it leads ("host:port").</summary>
public sealed record GatedRoute(string Host, Guid? MadeBy, string Upstream);

/// <summary>
/// Everything besides the grant that an ask depends on: the domains, every route host, the owner's reserved labels, how many routes the grant holds already
/// (live, asked and removing all count) and the new names of the last day.
/// </summary>
public sealed record AppWorld(IReadOnlyList<DomainData> Domains, IReadOnlyList<WorldRoute> Routes, IReadOnlyList<string> Reserved, int InUse, int NewNamesToday, int NewSingleCertNamesToday, IReadOnlyList<HandRoute>? Hand = null, IReadOnlyList<GatedRoute>? Gated = null, IReadOnlyDictionary<string, AccessChoice>? Choices = null, Caddy.Proxy.TargetReach? Reach = null);

/// <summary>What the administrator chose for an address: with the sign-in, or "Alle" for the app <paramref name="Grant"/>.</summary>
public sealed record AccessChoice(bool Protected, Guid? Grant);

/// <summary>
/// A route the owner made by hand on a host, with what the adoption rules need (ARCHITECTURE.md, section 13): only a proxy route on the path "/" is ever listed. <paramref name="AppliedAsSaved"/>: the live revision has exactly this route
/// (nothing of the owner's draft waits), so adopting it puts nothing live that the owner did not apply. <paramref name="DownSince"/>: since when Caddy's own probe has seen its target not answering, from the probe's memory; null = no such state.
/// </summary>
public sealed record HandRoute(string Host, string Kind, bool Enabled, bool Protected, bool HomeOnly, bool HasAccessGroup, bool HasAbroadPath, string? UpstreamHost, int? UpstreamPort, bool AppliedAsSaved, DateTimeOffset? DownSince, bool UpstreamTls = false);

/// <summary>The decision about taking over a hand route: <see cref="Basis"/> (<c>same_upstream</c>, <c>same_as</c> or <c>stale</c>) when it may be taken, else <see cref="Why"/> (<c>held_by_hand</c> or <c>held_by_app</c>).</summary>
public sealed record Adoption(string? Basis, string? Why)
{
    public bool Ok => Basis is not null;
}

/// <summary>The reason codes of a refused ask: stable, English, never free text (ARCHITECTURE.md, section 11).</summary>
public static class AppReasons
{
    public const string InvalidHost = "invalid_host", GrantDisabled = "grant_disabled", NotInGrant = "not_in_grant", DomainDisabled = "domain_disabled", ModeNotAllowed = "mode_not_allowed",
        NameNotAllowed = "name_not_allowed", NameUnavailable = "name_unavailable", LimitReached = "limit_reached", RemovedByOwner = "removed_by_owner", ApplyFailed = "apply_failed", BlockedByDrift = "blocked_by_drift",
        InvalidRequest = "invalid_request", NoDomain = "no_domain", InvalidApp = "invalid_app", GatedTarget = "gated_target";

    /// <summary>Why a target is not free, as the field <c>why</c> of a <c>gated_target</c> answer: it is where a route with a sign-in leads that the grant does not hold, or the grant holds one and the new route does not ask for the sign-in too.</summary>
    public const string SameTargetAsProtected = "same_target_as_protected", ProtectedRequired = "protected_required";

    /// <summary>Why a name is not free, as the field <c>why</c> of a <c>name_unavailable</c> answer: a route of the owner's own (or a name he keeps), or a route of another app's grant.</summary>
    public const string HeldByHand = "held_by_hand", HeldByApp = "held_by_app";
}

/// <summary>
/// The ask of an app as a pure function: no database, no clock, no network. A grant is the whole of what an app may do; everything outside it is refused with a
/// code. The order of the checks is part of the contract (so a key cannot tell more than the first reason), and is tested as a table (TEST-01).
/// </summary>
public static class AppRules
{
    /// <summary>At most this many certificate orders a day for a grant on domains with single certificates (the same number counts against the certificate authority's limits).</summary>
    public const int SingleCertsPerDay = 5;

    /// <summary>The reason an ask is refused, or null when it is fine. Order: invalid_host, grant_disabled, not_in_grant, domain_disabled, mode_not_allowed, name_not_allowed, limit_reached, name_unavailable.</summary>
    public static string? Check(GrantRule grant, string host, bool wantProtected, AppWorld world, string? upstream = null, string? target = null)
    {
        // 1 the shape of the name: lower case, no port, no wildcard, not the apex, exactly one label before the domain
        if (host != host.ToLowerInvariant() || !ProxyValidator.IsDomainName(host)) return AppReasons.InvalidHost;
        var own = world.Domains.Where(d => grant.DomainIds.Contains(d.Id)).ToList();
        if (own.Any(d => d.Name == host)) return AppReasons.InvalidHost;
        var domain = DomainOf(own, host);
        if (domain is not null && host[..^(domain.Name.Length + 1)].Contains('.')) return AppReasons.InvalidHost;
        // 2 the grant's own switch
        if (!grant.Enabled) return AppReasons.GrantDisabled;
        // 3 and 4 the domain
        if (domain is null) return AppReasons.NotInGrant;
        if (!domain.Enabled) return AppReasons.DomainDisabled;
        // 5 public or protected: one of the two (an installer takes both: the choice is made per route)
        if (grant.Kind != GrantKinds.Installer && wantProtected != (grant.Mode == "protected")) return AppReasons.ModeNotAllowed;
        // 6 the name fits a pattern (or the owner ticked "any free name")
        var label = host[..^(domain.Name.Length + 1)];
        if (!Matches(grant.Patterns, grant.AnyName, label)) return AppReasons.NameNotAllowed;
        // 7 the maximum, the new names of a day and the certificate orders of a day, for a name the grant does not hold yet (a name it holds is not new). Before the next check,
        //   so that a key at its limit cannot be used to find out which names are taken.
        var held = world.Routes.Any(r => r.Host == host && r.MadeBy == grant.Id);
        if (!held)
        {
            // a move (an installer's new host for an upstream it holds a route for already) is free: one route more for the moment, no new-name slot (ARCHITECTURE.md, section 13)
            var move = IsMove(grant, upstream, world.Routes);
            if (world.InUse >= grant.MaxRoutes + (move ? 1 : 0) || !move && world.NewNamesToday >= grant.NewNamesPerDay) return AppReasons.LimitReached;
            if (domain.CertPlan == "single" && world.NewSingleCertNamesToday >= SingleCertsPerDay) return AppReasons.LimitReached;
        }
        // 8 taken (by the owner, by another app, covered by a wildcard route of the owner, the name of any domain of the installation) or reserved: one answer for all of it,
        //   so a key cannot map the owner's names
        if (world.Reserved.Contains(label, StringComparer.Ordinal) || world.Domains.Any(d => d.Name == host)) return AppReasons.NameUnavailable;
        foreach (var r in world.Routes)
            if (r.MadeBy != grant.Id && (r.Host == host || WildcardCovers(r.Host, host))) return AppReasons.NameUnavailable;
        // 9 where the route leads is where a route with a sign-in leads (after the name, so the answer tells nothing about taken names)
        return GatedWhy(grant, host, wantProtected, world, target) is null ? null : AppReasons.GatedTarget;
    }

    /// <summary>
    /// The <c>why</c> of a <c>gated_target</c>, or null when the target is fine. <paramref name="target"/> is "host:port" (host without case); what reaches the same is told by <see cref="AppWorld.Reach"/> (none: every name on the same port may). A route that leads where a gated route (sign-in or access group, live or saved) of another holder leads is refused;
    /// when the grant holds that gated route itself, the new route has to ask for the sign-in as well. A route the grant holds on this very host that already leads there with the same protection is no change.
    /// What is judged is the sign-in the route gets (<see cref="Access"/>), which is not the asked one where the administrator chose it.
    /// </summary>
    public static string? GatedWhy(GrantRule grant, string host, bool wantProtected, AppWorld world, string? target)
    {
        if (target is null || world.Gated is not { Count: > 0 } gated) return null;
        wantProtected = Access(grant, host, wantProtected, world, target);
        // an app with a fixed target (many sites under names of their own): a sign-in the administrator chose for one of them does not stop it adding open ones. What the app asked itself, and an installer, stay as they are
        if (grant.Kind == GrantKinds.App)
            gated = [.. gated.Where(g => g.MadeBy != grant.Id || world.Choices?.GetValueOrDefault(g.Host) is not { Protected: true })];
        if (world.Routes.Any(r => r.Host == host && r.MadeBy == grant.Id && r.Gated == wantProtected && string.Equals(r.Upstream, target, StringComparison.OrdinalIgnoreCase))) return null;
        var reach = world.Reach ?? Caddy.Proxy.TargetReach.Unknown;
        var same = gated.Where(g => reach.MayBeSame(g.Upstream, target)).ToList();
        if (same.Any(g => g.MadeBy != grant.Id)) return AppReasons.SameTargetAsProtected;
        return same.Count > 0 && !wantProtected ? AppReasons.ProtectedRequired : null;
    }

    /// <summary>
    /// Whether the route on this host gets the sign-in: what is asked, unless the administrator chose for the address (<see cref="AppWorld.Choices"/>). "Anmeldung nötig" counts for every app. "Alle" only keeps a route open that the
    /// same app still holds with the same target: a new route (another app, or after a delete) and a route with a new target are as asked, and so is one asked "protected" that has the sign-in while a gated route of its own leads there (else it would be refused as needing the sign-in it asks for).
    /// A move (<see cref="IsMove"/>) of a route behind the chosen sign-in takes it to the new host. <see cref="AppStore.PutRouteAsync"/> applies the same rule under the grant's lock.
    /// </summary>
    public static bool Access(GrantRule grant, string host, bool asked, AppWorld world, string? upstream)
    {
        if (world.Choices is not { Count: > 0 } choices) return asked;
        var held = world.Routes.FirstOrDefault(r => r.Host == host && r.MadeBy == grant.Id);
        bool Same(string? other) => string.Equals(other, upstream, StringComparison.OrdinalIgnoreCase);
        if (held is null && IsMove(grant, upstream, world.Routes) && world.Routes.Any(r => r.MadeBy == grant.Id && Same(r.Upstream) && choices.TryGetValue(r.Host, out var old) && old.Protected)) return true;
        if (!choices.TryGetValue(host, out var chosen)) return asked;
        if (chosen.Protected) return true;
        if (!asked || chosen.Grant != grant.Id || held is null) return asked;
        // an app's own target is the grant's; only an installer says where each route leads
        if (grant.Kind == GrantKinds.Installer && !Same(held.Upstream)) return true;
        return held.Gated && world.Gated?.Any(g => g.MadeBy == grant.Id && Same(g.Upstream)) == true;
    }

    /// <summary>
    /// Is a PUT for a new host a move of an address (ARCHITECTURE.md, section 13)? Only for an installer's ask: the same grant holds <b>exactly one</b> route with that upstream (host without case, and port). With two it holds the old and the new one already:
    /// no further exception, one move at a time. Pure: the same rule is applied again under the grant's lock in <see cref="AppStore.PutRouteAsync"/>.
    /// </summary>
    public static bool IsMove(GrantRule grant, string? upstream, IEnumerable<WorldRoute> routes) =>
        grant.Kind == GrantKinds.Installer && upstream is not null && routes.Count(r => r.MadeBy == grant.Id && string.Equals(r.Upstream, upstream, StringComparison.OrdinalIgnoreCase)) == 1;

    /// <summary>A hand route whose target Caddy's probe has not seen answer for this long may be taken over (decision, DECISIONS.md: a day is a deliberate outage, not a restart or a short fault).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    /// <summary>The <c>why</c> of a <c>name_unavailable</c>: <c>held_by_app</c> when a route on exactly this host belongs to another grant, else <c>held_by_hand</c> (the owner's route, his wildcard, a reserved label, a domain's own name).</summary>
    public static string WhyHeld(GrantRule grant, string host, AppWorld world) =>
        world.Routes.Any(r => r.Host == host && r.MadeBy is { } g && g != grant.Id) ? AppReasons.HeldByApp : AppReasons.HeldByHand;

    /// <summary>
    /// May the installer take the hand route on this host over (<c>adopt: true</c>)? Only when <b>exactly one</b> route is on the host and it is the owner's, a proxy route on "/" that is switched on, that the proxy runs exactly as saved,
    /// with no home-only rule, no sign-in group, no path from abroad (a route with more than the PUT can say is the owner's), and the PUT would not drop its sign-in; and then only
    /// (a) when it leads where the PUT says (same host, compared without case, and port): it is adopted as it is, plus the PUT's own fields; or (a') when it leads exactly where the PUT's <c>same_as</c> says (the installer's word that this address reaches the same container; only for the app's plain name): it is replaced by the PUT, so it goes on working when the published port goes away; or (b) when the probe has seen its target not answer for <see cref="StaleAfter"/>: it is replaced by the PUT.
    /// A reserved label and the name of a domain are never taken. Pure: the clock comes in as <paramref name="now"/>.
    /// </summary>
    public static Adoption Adopt(GrantRule grant, string host, InstallerAsk ask, AppWorld world, DateTimeOffset now)
    {
        static Adoption No(string why) => new(null, why);
        var on = world.Routes.Where(r => r.Host == host).ToList();
        if (on.Any(r => r.MadeBy is not null)) return No(AppReasons.HeldByApp);
        var domain = DomainOf(world.Domains.Where(d => grant.DomainIds.Contains(d.Id)), host);
        if (domain is null || world.Domains.Any(d => d.Name == host) || world.Reserved.Contains(host[..^(domain.Name.Length + 1)], StringComparer.Ordinal)) return No(AppReasons.HeldByHand);
        if (on.Count != 1 || world.Hand?.FirstOrDefault(h => h.Host == host) is not { } hand) return No(AppReasons.HeldByHand);
        if (hand.Kind != RouteKinds.Proxy || !hand.Enabled || hand.HomeOnly || hand.HasAccessGroup || hand.HasAbroadPath || !hand.AppliedAsSaved || hand.UpstreamHost is null || hand.UpstreamPort is null) return No(AppReasons.HeldByHand);
        if (hand.Protected && !ask.Protected) return No(AppReasons.HeldByHand);
        if (hand.UpstreamPort == ask.UpstreamPort && string.Equals(hand.UpstreamHost, ask.UpstreamHost, StringComparison.OrdinalIgnoreCase)) return new("same_upstream", null);
        // (a') the installer says that the owner's address (the Docker host and a published port) reaches the same container: only for the app's plain name, and not for a route that speaks tls to its target (the PUT cannot say that)
        var label = host[..^(domain.Name.Length + 1)];
        if (ask.SameAsHost is not null && InstallerRules.IsPlainName(label) && !hand.UpstreamTls && hand.UpstreamPort == ask.SameAsPort
            && (ask.SameAsHost.Length == 0 ? InstallerRules.IsLanHost(hand.UpstreamHost) : string.Equals(hand.UpstreamHost, ask.SameAsHost, StringComparison.OrdinalIgnoreCase))) return new("same_as", null);
        if (hand.DownSince is { } since && now - since >= StaleAfter) return new("stale", null);
        return No(AppReasons.HeldByHand);
    }

    /// <summary>The longest of the grant's domains that the host ends with (<c>a.pages.example.com</c> belongs to <c>pages.example.com</c> before <c>example.com</c>).</summary>
    public static DomainData? DomainOf(IEnumerable<DomainData> domains, string host) =>
        domains.Where(d => host.EndsWith("." + d.Name, StringComparison.Ordinal)).OrderByDescending(d => d.Name.Length).FirstOrDefault();

    /// <summary>Does the owner's wildcard route (<c>*.example.com</c>, <c>*.os.example.com</c>) cover this name? One label only.</summary>
    public static bool WildcardCovers(string routeHost, string host)
    {
        if (!routeHost.StartsWith("*.", StringComparison.Ordinal)) return false;
        var rest = routeHost[1..];   // ".example.com"
        return host.EndsWith(rest, StringComparison.Ordinal) && host.Length > rest.Length && !host[..^rest.Length].Contains('.');
    }

    /// <summary>
    /// Does the label fit one of the patterns? A pattern is an exact label or a label with a single <c>*</c>, which stands for one or more characters of a label (never a dot, never nothing):
    /// <c>site-*</c> matches <c>site-a</c>, not <c>site-</c>. A bare <c>*</c> in the list never matches: "any free name" is the owner's separate, knowing tick (<paramref name="anyName"/>).
    /// </summary>
    public static bool Matches(IReadOnlyList<string> patterns, bool anyName, string label)
    {
        if (label.Length == 0 || label.Contains('.') || label.Contains('*')) return false;
        if (anyName) return true;
        foreach (var p in patterns)
        {
            var star = p.IndexOf('*');
            if (star < 0) { if (p == label) return true; continue; }
            if (p == "*" || p.IndexOf('*', star + 1) >= 0) continue;
            var (head, tail) = (p[..star], p[(star + 1)..]);
            if (label.Length > head.Length + tail.Length && label.StartsWith(head, StringComparison.Ordinal) && label.EndsWith(tail, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>A pattern the owner may write: an exact label or a label with one <c>*</c>; no dot, no bare <c>*</c> (that is the separate tick), a valid label once the star is a letter.</summary>
    public static bool IsValidPattern(string? p) =>
        p is { Length: > 0 and <= 63 } && p != "*" && p == p.ToLowerInvariant() && p.Count(c => c == '*') <= 1 && !p.Contains('.') && ProxyValidator.IsDomainName(p.Replace('*', 'x') + ".invalid");
}
