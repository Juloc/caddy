using Base.Core;
using Base.Service;
using Caddy.Proxy;

namespace Caddy.Services;

/// <summary>
/// The locked hosts (setting <c>proxy.lockedHosts</c>, the ways the owner reaches the server) are the owner's in DNS too: a tool never stages, applies, undoes or keeps by a job a record whose name is a locked host or a wildcard covering one
/// (RouteToolRules.Refused does the same for routes). A call of the page (the owner's own session, <see cref="Via.Browser"/>) is not refused; a call that came through the tool door (a token or the hub) is.
/// </summary>
internal static class LockedDns
{
    public const string Code = "dns.locked_host";

    /// <summary>The host a record of the zone answers for: the name and the domain, "@" or nothing being the domain itself.</summary>
    public static string Host(string domain, string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant().TrimEnd('.');
        return n is "" or "@" ? LockedRoutes.Normal(domain) : n + "." + LockedRoutes.Normal(domain);
    }

    public static Error Refusal() => Error.Conflict(Code, "This name is a locked host: only the owner changes its DNS records, in the page.");

    public static async ValueTask<Error?> RefusedAsync(IProxySettingsSource settings, Caller caller, string domain, IEnumerable<string?> names, CancellationToken ct)
    {
        if (caller.Via == Via.Browser) return null;
        var s = await settings.ReadAsync(ct);
        return names.Any(n => LockedRoutes.IsLocked(s, Host(domain, n))) ? Refusal() : null;
    }
}
