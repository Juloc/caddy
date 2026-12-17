using System.Net;
using System.Text.RegularExpressions;
using Base.Core;

namespace Caddy.Proxy;

/// <summary>
/// The checks of section 2, step 1: one set of rules for the forms (field by field, FORM-02) and for the apply (the whole snapshot at once).
/// Pure: no database, no network. Codes are stable; every code has a German and an English text in the browser (I18N-02).
/// </summary>
public static partial class ProxyValidator
{
    public const int MaxHost = 253, MaxRedirect = 2000, MaxAnswerBody = 4096, MaxCustom = 16384;

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\z")] private static partial Regex DnsLabelRx();
    [GeneratedRegex("^[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?\\z")] private static partial Regex UpstreamLabelRx();
    [GeneratedRegex(@"^/[A-Za-z0-9._~%@:+,;=!$&'()/-]*\z")] private static partial Regex PrefixRx();
    [GeneratedRegex(@"^https?://[A-Za-z0-9.-]+(:[0-9]{1,5})?(/[^\s{}]*)?\z")] private static partial Regex AbsoluteUrlRx();

    public static bool IsDomainName(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > MaxHost) return false;
        var labels = s.Split('.');
        return labels.Length >= 2 && labels.All(l => DnsLabelRx().IsMatch(l));
    }

    /// <summary>
    /// A name under <c>.local</c> (mDNS: a home network's own names such as <c>julos.local</c>). No public authority issues a certificate for it, so the internal issuer serves it, and it is not "a domain" for the first setup (ARCHITECTURE.md, section 16).
    /// </summary>
    public static bool IsLocalName(string? name) => name is not null && name.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    /// <summary>'' (the domain itself), 'app', '*', '*.os': a wildcard is a whole leading label only.</summary>
    public static bool IsRouteLabel(string? s)
    {
        if (s is null) return false;
        if (s.Length == 0) return true;
        if (s.Length > 200) return false;
        var labels = s.Split('.');
        return labels.Select((l, i) => i == 0 && l == "*" || DnsLabelRx().IsMatch(l)).All(x => x);
    }

    public static bool IsPathPrefix(string? s) =>
        s is { Length: >= 1 and <= 200 } && PrefixRx().IsMatch(s) && !s.Contains("..") && !s.Contains("//") && (s == "/" || !s.EndsWith('/'));

    /// <summary>The longest path a route may name as reachable from abroad.</summary>
    public const int MaxAbroadPath = 200;

    /// <summary>
    /// The one path of a route that is reachable from abroad (a signed webhook): an exact path, so it starts with "/" and holds no wildcard, no query, no "..", no space and nothing the proxy would read as a placeholder or a percent escape
    /// (the same characters a path prefix may hold, minus "%"), at most <see cref="MaxAbroadPath"/> characters.
    /// </summary>
    public static bool IsAbroadPath(string? s) =>
        s is { Length: >= 2 and <= MaxAbroadPath } && PrefixRx().IsMatch(s) && !s.Contains('%') && !s.Contains("..") && !s.Contains("//");

    /// <summary>A host name, an IPv4 or an IPv6 address. No path, no port, nothing that could be a unix socket (a route to the admin socket would publish the admin API).</summary>
    public static bool IsUpstreamHost(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > MaxHost) return false;
        if (IPAddress.TryParse(s, out _)) return true;
        return s.Split('.').All(l => UpstreamLabelRx().IsMatch(l));
    }

    /// <summary>A local path ('/x') or an http(s) address. The only braces allowed are the token {uri}, which stands for the request's own path and query.</summary>
    public static bool IsRedirectTarget(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > MaxRedirect || s.Any(char.IsControl) || s.Any(char.IsWhiteSpace)) return false;
        var plain = s.Replace("{uri}", "", StringComparison.Ordinal);
        if (plain.Contains('{') || plain.Contains('}') || plain.Contains('\\')) return false;
        if (s.StartsWith('/')) return !s.StartsWith("//");
        return AbsoluteUrlRx().IsMatch(plain);
    }

    public static string HostOf(DomainData d, RouteData r) => r.Label.Length == 0 ? d.Name : $"{r.Label}.{d.Name}";

    public static bool IsWildcardLabel(string label) => label == "*" || label.StartsWith("*.", StringComparison.Ordinal);

    /// <summary>Does the plan's wildcard certificate cover this name? One label only: a nested name is not covered.</summary>
    public static bool CoveredByPlan(DomainData d, string host)
    {
        if (d.CertPlan != "wildcard") return false;
        if (host == d.Name) return d.CoverApex;
        var suffix = "." + d.Name;
        if (!host.EndsWith(suffix, StringComparison.Ordinal)) return false;
        var front = host[..^suffix.Length];
        if (front == "*" || !front.Contains('.') && !front.Contains('*')) return true;
        // "a.X" with X an extra wildcard of the domain: covered by *.X.name (one normal label in front of X; ARCHITECTURE.md, section 2)
        var dot = front.IndexOf('.');
        return dot > 0 && front.IndexOf('.', dot + 1) < 0 && front[..dot] != "*" && d.Extra.Contains(front[(dot + 1)..], StringComparer.Ordinal);
    }

    /// <summary>
    /// Where the certificate of a route comes from: an error code, or the name of its own certificate, or neither (covered by the plan).
    /// </summary>
    public static (string? ErrorCode, string? OwnName) ResolveCertificate(DomainData d, RouteData r)
    {
        var host = HostOf(d, r);
        var wildcardName = IsWildcardLabel(r.Label);
        var covered = CoveredByPlan(d, host);
        switch (r.CertSource)
        {
            case "wildcard":
                if (d.CertPlan != "wildcard") return ("cert.no_wildcard", null);
                return covered ? (null, null) : ("cert.not_covered", null);
            case "own":
                return wildcardName && d.Challenge != "dns" ? ("cert.wildcard_needs_dns", null) : (null, host);
            default:
                if (covered) return (null, null);
                if (d.CertPlan == "wildcard" && host != d.Name) return ("cert.not_covered", null);   // a nested name: it needs its own certificate, chosen on purpose
                return wildcardName && d.Challenge != "dns" ? ("cert.wildcard_needs_dns", null) : (null, host);
        }
    }

    [GeneratedRegex("^[0-9]{1,20}\\z")] private static partial Regex DigitsRx();
    [GeneratedRegex(@"^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,24}\z")] private static partial Regex EmailRx();
    [GeneratedRegex(@"^/[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*\z")] private static partial Regex PathRx();

    /// <summary>Values that Caddy would expand as placeholders must never be free text: the customer number (the DNS module runs the replacer over it) is digits only.</summary>
    public static bool IsCustomerNumber(string? s) => s is not null && DigitsRx().IsMatch(s);
    /// <summary>A strict e-mail address without braces or spaces (it goes into the certificate authority's account and Caddy's document).</summary>
    public static bool IsEmail(string? s) => s is { Length: <= 120 } && EmailRx().IsMatch(s) && !s.Contains("..");
    /// <summary>An absolute path of plain names: no '..', no placeholder, no odd character.</summary>
    public static bool IsPlainPath(string? s) => s is { Length: <= 200 } && PathRx().IsMatch(s) && !s.Contains("..");
    /// <summary>The provider's address: empty (the module's own) or an http(s) address without credentials, braces or a fragment. Plain http is only for the internal issuer (the builder checks).</summary>
    public static bool IsProviderEndpoint(string? s) =>
        s is not null && (s.Length == 0 || s.Length <= 200 && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && string.IsNullOrEmpty(u.UserInfo) && string.IsNullOrEmpty(u.Fragment) && !s.Any(c => c is '{' or '}' || char.IsControl(c) || char.IsWhiteSpace(c)));

    public static void CheckProvider(ProviderData p, Validator v, string prefix = "")
    {
        if (p.Kind == "netcup" ? !IsCustomerNumber(p.CustomerNumber) : !string.IsNullOrEmpty(p.CustomerNumber)) v.Fail(prefix + "customerNumber", Validator.NotValid);   // only netcup has a customer number; the token kinds have none
        if (!IsProviderEndpoint(p.Endpoint)) v.Fail(prefix + "endpoint", Validator.NotValid);
    }

    public const int MaxExtraWildcards = 10;

    /// <summary>One lower-case DNS label: letters, digits, hyphen, not at the ends, 1 to 63 characters (no underscore, no dot, no star).</summary>
    public static bool IsExtraWildcardLabel(string? s) => s is not null && DnsLabelRx().IsMatch(s);

    public static void CheckDomain(DomainData d, IReadOnlyList<ProviderData> providers, Validator v, string prefix = "")
    {
        CheckExtraWildcards(d, v, prefix);
        if (!IsDomainName(d.Name)) v.Fail(prefix + "name", "domain.name_invalid");
        if (d.CertPlan is not ("wildcard" or "single")) v.Fail(prefix + "certPlan", Validator.NotValid);
        if (d.Challenge is not ("http" or "dns")) v.Fail(prefix + "challenge", Validator.NotValid);
        if (d.CertPlan == "wildcard" && d.Challenge != "dns") v.Fail(prefix + "challenge", "domain.wildcard_needs_dns");
        if (d.Challenge == "dns" || d.CertPlan == "wildcard")
        {
            if (d.DnsProviderId is not { } pid) v.Fail(prefix + "dnsProviderId", Validator.Required);
            else if (providers.FirstOrDefault(p => p.Id == pid) is not { } p) v.Fail(prefix + "dnsProviderId", Validator.NotValid);
            else if (!p.HasSecret) v.Fail(prefix + "dnsProviderId", "provider.secret_missing");
        }
    }

    /// <summary>Extra wildcards only for the wildcard plan proven by DNS; each one a label, no duplicates, at most <see cref="MaxExtraWildcards"/>.</summary>
    private static void CheckExtraWildcards(DomainData d, Validator v, string prefix)
    {
        var extra = d.Extra;
        if (extra.Count == 0) return;
        var field = prefix + "extraWildcards";
        if (d.CertPlan != "wildcard" || d.Challenge != "dns") v.Fail(field, "domain.extra_needs_wildcard");
        else if (extra.Count > MaxExtraWildcards) v.Fail(field, Validator.TooLong);
        else if (extra.Any(x => !IsExtraWildcardLabel(x))) v.Fail(field, "domain.extra_invalid");
        else if (extra.Distinct(StringComparer.Ordinal).Count() != extra.Count) v.Fail(field, "domain.extra_duplicate");
    }

    public static void CheckRoute(RouteData r, DomainData? d, Validator v, string prefix = "")
    {
        if (d is null) { v.Fail(prefix + "domainId", Validator.NotValid); return; }
        if (!IsRouteLabel(r.Label)) v.Fail(prefix + "label", "route.label_invalid");
        else if (HostOf(d, r).Length > MaxHost) v.Fail(prefix + "label", Validator.TooLong);
        if (!IsPathPrefix(r.PathPrefix)) v.Fail(prefix + "pathPrefix", "route.path_invalid");
        if (r.AbroadPath is not null) CheckAbroadPath(r, v, prefix);
        if (r.World && r.HomeOnly) v.Fail(prefix + "world", "route.world_home");   // a home-only route is closed to everyone outside the home network: nothing to open
        if (!RouteKinds.All.Contains(r.Kind)) { v.Fail(prefix + "kind", Validator.NotValid); return; }
        if (r.CertSource is not ("inherit" or "wildcard" or "own")) v.Fail(prefix + "certSource", Validator.NotValid);
        else if (IsRouteLabel(r.Label) && ResolveCertificate(d, r).ErrorCode is { } cert) v.Fail(prefix + "certSource", cert);

        switch (r.Kind)
        {
            case RouteKinds.Proxy:
                if (string.IsNullOrWhiteSpace(r.UpstreamHost)) v.Fail(prefix + "upstreamHost", Validator.Required);
                else if (!IsUpstreamHost(r.UpstreamHost)) v.Fail(prefix + "upstreamHost", "route.upstream_invalid");
                if (r.UpstreamPort is not { } port) v.Fail(prefix + "upstreamPort", Validator.Required);
                else if (port is < 1 or > 65535) v.Fail(prefix + "upstreamPort", Validator.OutOfRange);
                break;
            case RouteKinds.Redirect:
                if (string.IsNullOrWhiteSpace(r.RedirectTarget)) v.Fail(prefix + "redirectTarget", Validator.Required);
                else if (!IsRedirectTarget(r.RedirectTarget)) v.Fail(prefix + "redirectTarget", "route.redirect_invalid");
                break;
            case RouteKinds.Answer:
                if (r.AnswerStatus is not { } status) v.Fail(prefix + "answerStatus", Validator.Required);
                else if (status is < 100 or > 599) v.Fail(prefix + "answerStatus", Validator.OutOfRange);
                if ((r.AnswerBody ?? "").Length > MaxAnswerBody) v.Fail(prefix + "answerBody", Validator.TooLong);
                else if ((r.AnswerBody ?? "").Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) v.Fail(prefix + "answerBody", Validator.NotValid);
                break;
            case RouteKinds.Custom:
                if (string.IsNullOrWhiteSpace(r.CustomText)) v.Fail(prefix + "customText", Validator.Required);
                else if (r.CustomText.Length > MaxCustom) v.Fail(prefix + "customText", Validator.TooLong);
                if (r.CustomAdapted is null) v.Fail(prefix + "customText", "custom.not_checked");
                break;
        }
    }

    /// <summary>
    /// The path reachable from abroad (section 12): the path rules, not on a home-only route (it is closed to everyone outside the home network, so there is nothing to open), and inside the route's own prefix (a route cannot open a path
    /// that another route serves).
    /// </summary>
    private static void CheckAbroadPath(RouteData r, Validator v, string prefix)
    {
        if (r.AbroadPath!.Length > MaxAbroadPath) v.Fail(prefix + "abroadPath", Validator.TooLong);
        else if (!IsAbroadPath(r.AbroadPath)) v.Fail(prefix + "abroadPath", "route.abroad_invalid");
        else if (r.HomeOnly) v.Fail(prefix + "abroadPath", "route.abroad_home");
        else if (r.PathPrefix != "/" && r.AbroadPath != r.PathPrefix && !r.AbroadPath.StartsWith(r.PathPrefix + "/", StringComparison.Ordinal)) v.Fail(prefix + "abroadPath", "route.abroad_outside");
    }

    /// <summary>The whole snapshot at once: every wrong field of every enabled domain and route, plus the rules that look at several rows.</summary>
    public static Error? Validate(Snapshot s, IReadOnlyCollection<string>? extraHandlers = null)
    {
        var v = new Validator();
        var domains = s.Domains.ToDictionary(d => d.Id);
        foreach (var p in s.Providers) CheckProvider(p, v, $"providers.{p.Id:N}.");
        foreach (var d in s.Domains.Where(d => d.Enabled)) CheckDomain(d, s.Providers, v, $"domains.{d.Id:N}.");
        foreach (var r in s.Routes.Where(r => r.Enabled))
        {
            domains.TryGetValue(r.DomainId, out var d);
            if (d is { Enabled: false }) continue;   // a route of a disabled domain is not built
            CheckRoute(r, d, v, $"routes.{r.Id:N}.");
            // a stored custom route is judged again by today's rules, not by the day it was saved
            if (r.Kind == RouteKinds.Custom && r.CustomAdapted is not null && CustomRoutes.Recheck(r.CustomAdapted, extraHandlers ?? []) is { } stale) v.Fail($"routes.{r.Id:N}.customText", stale.Code);
        }
        // one live route per host and prefix, by the name that results (two domain rows can make the same host, e.g. "a.example.com" and "a" on "example.com")
        foreach (var group in s.Routes.Where(r => r.Enabled && domains.TryGetValue(r.DomainId, out var dd) && dd.Enabled).GroupBy(r => (HostOf(domains[r.DomainId], r), r.PathPrefix)).Where(g => g.Count() > 1))
            foreach (var r in group.Skip(1)) v.Fail($"routes.{r.Id:N}.label", "route.duplicate");
        return v.Error;
    }
}
