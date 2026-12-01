using Base.Core;
using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>What the services of the grants check before the store is asked (moved as it was from the 0.x endpoints).</summary>
internal static class GrantChecks
{
    public static (GrantInput?, Error?) Check(GrantRequest b, IReadOnlyList<DomainData> domains, bool creating)
    {
        var v = new Validator();
        var name = creating ? v.Text("name", b.Name, 40).ToLowerInvariant() : "";
        if (creating && v.Ok && !System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,39}$")) v.Fail("name", Validator.NotValid);
        var label = v.Text("label", b.Label, 100);
        var host = creating ? v.Text("upstreamHost", b.UpstreamHost, ProxyValidator.MaxHost).ToLowerInvariant() : "";
        if (creating && v.Ok && !ProxyValidator.IsUpstreamHost(host)) v.Fail("upstreamHost", Validator.NotValid);
        var port = creating ? v.Int("upstreamPort", b.UpstreamPort, 1, 65535) : 0;
        var mode = creating ? v.OneOf("mode", b.Mode, ["public", "protected"]) : "";
        var ids = (b.DomainIds ?? []).Distinct().ToList();
        if (ids.Count == 0) v.Fail("domainIds", Validator.Required);
        else if (ids.Any(i => domains.All(d => d.Id != i))) v.Fail("domainIds", Validator.NotValid);
        var patterns = (b.Patterns ?? []).Select(p => p?.Trim().ToLowerInvariant() ?? "").Distinct().ToList();   // a null in the list is a pattern that is not valid, not a crash
        if (patterns.Count > 50) v.Fail("patterns", Validator.TooLong);
        else if (patterns.Any(p => !AppRules.IsValidPattern(p))) v.Fail("patterns", Validator.NotValid);   // a bare '*' is the separate tick
        var anyName = b.AnyName ?? false;
        if (patterns.Count == 0 && !anyName) v.Fail("patterns", Validator.Required);
        var max = v.Int("maxRoutes", b.MaxRoutes ?? 20, 1, 1000);
        var perDay = v.Int("newNamesPerDay", b.NewNamesPerDay ?? 20, 1, 1000);
        var changes = v.Int("changesPerDay", b.ChangesPerDay ?? 100, 1, 5000);
        return v.Error is { } e ? (null, e) : (new GrantInput(name, label, host, port, creating && (b.UpstreamTls ?? false), mode, ids, patterns, anyName, max, perDay, changes), null);
    }
}
