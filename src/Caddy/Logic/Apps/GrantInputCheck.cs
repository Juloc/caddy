using Base.Core;
using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>The limits a new grant gets when the owner leaves them empty. Migration 031 raised the installer grants that still had the old low values to these.</summary>
public sealed record GrantDefaults(int MaxRoutes, int NewNamesPerDay, int ChangesPerDay)
{
    public static readonly GrantDefaults App = new(20, 20, 100), Installer = new(100, 30, 100);
}

/// <summary>What the services of the grants check before the store is asked (moved as it was from the 0.x endpoints).</summary>
internal static class GrantChecks
{
    public static (GrantInput?, Error?) Check(GrantRequest b, IReadOnlyList<DomainData> domains, bool creating)
    {
        var v = new Validator();
        var name = creating ? v.Text("name", b.Name, 40).ToLowerInvariant() : "";
        if (creating && v.Ok && !System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,39}$")) v.Fail("name", Validator.NotValid);
        var label = v.Text("label", b.Label, 100);
        // an installer (the Docker app) has no target and no access of its own: each route it asks for says where it leads and who may reach it (ARCHITECTURE.md, section 13)
        var kind = creating ? v.OneOf("kind", string.IsNullOrEmpty(b.Kind) ? GrantKinds.App : b.Kind, [GrantKinds.App, GrantKinds.Installer]) : GrantKinds.App;
        var installer = creating && kind == GrantKinds.Installer;
        var app = creating && !installer;
        var host = app ? v.Text("upstreamHost", b.UpstreamHost, ProxyValidator.MaxHost).ToLowerInvariant() : "";
        if (app && v.Ok && !ProxyValidator.IsUpstreamHost(host)) v.Fail("upstreamHost", Validator.NotValid);
        var port = app ? v.Int("upstreamPort", b.UpstreamPort, 1, 65535) : 0;
        var mode = installer ? "any" : creating ? v.OneOf("mode", b.Mode, ["public", "protected"]) : "";
        var ids = (b.DomainIds ?? []).Distinct().ToList();
        if (ids.Count == 0) v.Fail("domainIds", Validator.Required);
        else if (ids.Any(i => domains.All(d => d.Id != i))) v.Fail("domainIds", Validator.NotValid);
        var patterns = (b.Patterns ?? []).Select(p => p?.Trim().ToLowerInvariant() ?? "").Distinct().ToList();   // a null in the list is a pattern that is not valid, not a crash
        if (patterns.Count > 50) v.Fail("patterns", Validator.TooLong);
        else if (patterns.Any(p => !AppRules.IsValidPattern(p))) v.Fail("patterns", Validator.NotValid);   // a bare '*' is the separate tick
        var anyName = b.AnyName ?? false;
        if (patterns.Count == 0 && !anyName) v.Fail("patterns", Validator.Required);
        // an installer holds one route per store app (and more later): its defaults are wider than an app's (ARCHITECTURE.md, section 13)
        var d = installer ? GrantDefaults.Installer : GrantDefaults.App;
        var max = v.Int("maxRoutes", b.MaxRoutes ?? d.MaxRoutes, 1, 1000);
        var perDay = v.Int("newNamesPerDay", b.NewNamesPerDay ?? d.NewNamesPerDay, 1, 1000);
        var changes = v.Int("changesPerDay", b.ChangesPerDay ?? d.ChangesPerDay, 1, 5000);
        return v.Error is { } e ? (null, e) : (new GrantInput(name, label, installer ? null : host, installer ? null : port, app && (b.UpstreamTls ?? false), mode, ids, patterns, anyName, max, perDay, changes, kind), null);
    }
}
