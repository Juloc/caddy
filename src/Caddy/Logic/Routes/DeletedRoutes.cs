using System.Collections.Concurrent;

namespace Caddy.Proxy;

/// <summary>
/// The routes the owner deleted a moment ago, kept in memory for "Rückgängig" (the toast after a delete): ten minutes, at most fifty, a route the owner made by hand only (a route an app made leaves its trace for the app instead).
/// Nothing is applied by a delete, so putting the row back is the whole undo.
/// </summary>
public sealed class DeletedRoutes(TimeProvider clock)
{
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);
    public const int Max = 50;
    private readonly ConcurrentDictionary<Guid, (RouteData Route, DateTimeOffset At)> _kept = new();

    public void Remember(RouteData route)
    {
        var now = clock.GetUtcNow();
        foreach (var (id, e) in _kept) if (now - e.At > Keep) _kept.TryRemove(id, out _);
        while (_kept.Count >= Max && _kept.OrderBy(p => p.Value.At).Select(p => p.Key).FirstOrDefault() is var oldest && oldest != Guid.Empty) _kept.TryRemove(oldest, out _);
        _kept[route.Id] = (route, now);
    }

    /// <summary>The kept route, once: null when it is unknown or too old.</summary>
    public RouteData? Take(Guid id) => _kept.TryRemove(id, out var e) && clock.GetUtcNow() - e.At <= Keep ? e.Route : null;
}
