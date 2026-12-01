using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace Caddy.Gate;

/// <summary>
/// The host a visitor was sent away from, kept in memory for the few minutes the sign-in takes, so the sign-in card can say "Afterwards you go on to {host}" (<c>BaseAppOptions.SignInHost</c>).
/// The host is what THIS server saw and checked when the proxy asked about the visit (<see cref="GateService.CheckAsync"/>: a protected, switched-on route of this installation), stored under the nonce the server made for that
/// visit. The sign-in page's address (<c>next=/gate/&lt;packed&gt;</c>) is only a key to look it up: nothing of the address is ever written into the page, so an address someone made up shows no line (the nonce is unknown to the memory).
/// Bounded: at most <see cref="Capacity"/> visits, each kept <see cref="Lifetime"/>; when it is full nothing more is remembered (no line, nothing else changes).
/// </summary>
public static class GateVisits
{
    internal const int Capacity = 2000;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, (string Host, long Until)> Seen = new(StringComparer.Ordinal);

    private static long Now => Environment.TickCount64;

    /// <summary>Remember the host of a visit under its nonce (called with the checked host of the protected route).</summary>
    internal static void Remember(string nonce, string host)
    {
        if (Seen.Count >= Capacity) Purge();
        if (Seen.Count >= Capacity) return;
        Seen[nonce] = (host, Now + (long)Lifetime.TotalMilliseconds);
    }

    private static void Purge()
    {
        var now = Now;
        foreach (var (k, v) in Seen) if (v.Until <= now) Seen.TryRemove(k, out _);
    }

    internal static int Count => Seen.Count;

    internal static void Clear() => Seen.Clear();

    /// <summary>The host of the visit the sign-in page belongs to, or null: the nonce of <c>next=/gate/&lt;packed&gt;</c> is looked up in memory, and what comes back is the host the server stored, never a part of the address.</summary>
    public static string? HostFor(HttpRequest request)
    {
        var next = request.Query["next"].ToString();
        const string prefix = "/gate/";
        if (next.Length is 0 or > 6000 || !next.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var segment = next[prefix.Length..];
        var cut = segment.IndexOfAny(['?', '#', '/']);
        if (cut >= 0) segment = segment[..cut];
        if (GateRules.Unpack(segment) is not { } ask) return null;
        return Seen.TryGetValue(ask.Nonce, out var v) && v.Until > Now ? v.Host : null;
    }
}
