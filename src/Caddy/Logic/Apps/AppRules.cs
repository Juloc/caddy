using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>What the pure rules need to know about a grant (not the key, not the upstream).</summary>
public sealed record GrantRule(Guid Id, bool Enabled, string Mode, IReadOnlyList<Guid> DomainIds, IReadOnlyList<string> Patterns, bool AnyName, int MaxRoutes, int NewNamesPerDay, string Kind = GrantKinds.App);

/// <summary>A host of a route that exists (live, asked or switched off) and who made it: null = the owner, by hand. A wildcard route is written "*.example.com".</summary>
public sealed record WorldRoute(string Host, Guid? MadeBy);

/// <summary>
/// Everything besides the grant that an ask depends on: the domains, every route host, the owner's reserved labels, how many routes the grant holds already
/// (live, asked and removing all count) and the new names of the last day.
/// </summary>
public sealed record AppWorld(IReadOnlyList<DomainData> Domains, IReadOnlyList<WorldRoute> Routes, IReadOnlyList<string> Reserved, int InUse, int NewNamesToday, int NewSingleCertNamesToday);

/// <summary>The reason codes of a refused ask: stable, English, never free text (ARCHITECTURE.md, section 11).</summary>
public static class AppReasons
{
    public const string InvalidHost = "invalid_host", GrantDisabled = "grant_disabled", NotInGrant = "not_in_grant", DomainDisabled = "domain_disabled", ModeNotAllowed = "mode_not_allowed",
        NameNotAllowed = "name_not_allowed", NameUnavailable = "name_unavailable", LimitReached = "limit_reached", RemovedByOwner = "removed_by_owner", ApplyFailed = "apply_failed", BlockedByDrift = "blocked_by_drift",
        InvalidRequest = "invalid_request", NoDomain = "no_domain", InvalidApp = "invalid_app";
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
    public static string? Check(GrantRule grant, string host, bool wantProtected, AppWorld world)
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
            if (world.InUse >= grant.MaxRoutes || world.NewNamesToday >= grant.NewNamesPerDay) return AppReasons.LimitReached;
            if (domain.CertPlan == "single" && world.NewSingleCertNamesToday >= SingleCertsPerDay) return AppReasons.LimitReached;
        }
        // 8 taken (by the owner, by another app, covered by a wildcard route of the owner, the name of any domain of the installation) or reserved: one answer for all of it,
        //   so a key cannot map the owner's names
        if (world.Reserved.Contains(label, StringComparer.Ordinal) || world.Domains.Any(d => d.Name == host)) return AppReasons.NameUnavailable;
        foreach (var r in world.Routes)
            if (r.MadeBy != grant.Id && (r.Host == host || WildcardCovers(r.Host, host))) return AppReasons.NameUnavailable;
        return null;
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
