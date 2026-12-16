using System.Globalization;

namespace Caddy.Apps;

/// <summary>What the body of <c>PUT /routes/{host}/maintenance</c> carries. <c>label</c> is accepted and written to the audit only (the page never shows a name); <c>until</c> is an ISO time.</summary>
public sealed record MaintenanceBody(bool? On, string? Label = null, string? Until = null, string? Details = null);

/// <summary>The rules of the wait page's mark as pure functions (ARCHITECTURE.md, section 15): no database, no clock of its own.</summary>
public static class MaintenanceRules
{
    public const int MaxLabel = 60, MaxDetails = 300;
    public static readonly TimeSpan DefaultFor = TimeSpan.FromMinutes(15), MaxFor = TimeSpan.FromMinutes(30);

    /// <summary>The label for the audit line: no control characters, at most 60 characters (never cut inside a surrogate pair); null when nothing is left.</summary>
    public static string? Label(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var clean = new string([.. label.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        if (clean.Length > MaxLabel) clean = char.IsHighSurrogate(clean[MaxLabel - 1]) ? clean[..(MaxLabel - 1)] : clean[..MaxLabel];
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>The end of the mark: none given is 15 minutes, later than 30 minutes is 30 minutes, a time that is not a time or not ahead is null (400 invalid_request).</summary>
    public static DateTimeOffset? Until(string? raw, DateTimeOffset now)
    {
        if (raw is null) return now + DefaultFor;
        if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) || at <= now) return null;
        return at > now + MaxFor ? now + MaxFor : at;
    }

    /// <summary>
    /// The address the page links as "Details": https, no user name, the usual port, and a host that one of the <paramref name="served"/> names stands for (an exact name, or a wildcard route that covers it).
    /// Returns the address in its written-out form, or null when it is not acceptable. Missing is ok (<paramref name="given"/> false).
    /// </summary>
    public static string? Details(string? raw, IEnumerable<string> served, out bool given)
    {
        given = raw is not null;
        if (raw is null) return null;
        if (raw.Length is 0 or > MaxDetails || raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.Host.Length == 0) return null;
        var host = uri.Host.ToLowerInvariant();
        return served.Any(s => s == host || AppRules.WildcardCovers(s, host)) ? uri.AbsoluteUri : null;
    }
}
