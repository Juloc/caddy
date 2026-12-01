namespace Caddy.Proxy;

public sealed record ProxyLiveView(ProxyStatus Status, int Routes, int Domains, bool Applying, int AppRoutes = 0);

/// <summary>
/// The proxy's status for the live streams, kept in memory. It is rebuilt (the queries of <see cref="ProxyStatusService"/> and one look at the proxy) only when something says it changed:
/// an apply started or ended (the engine's own counter), a person changed something through the API (<see cref="Touch"/>, called after every successful write), or, as the net under what
/// nobody tells us (a hand edit at the proxy, a DDNS job that began to fail), once in five minutes while a stream is open. Never per tick.
/// </summary>
public sealed class ProxyLive(ProxyStatusService status, ApplyEngine engine, TimeProvider clock)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private ProxyLiveView? _view; private long _engineSeen = -1; private volatile bool _dirty = true; private DateTimeOffset _at;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised by <see cref="Touch"/>: the live channel tells the overview to look again.</summary>
    public event Action? Touched;

    public void Touch() { _dirty = true; Touched?.Invoke(); }

    /// <summary>The view as it is, when it is still good (nothing touched it, the engine did not move, not too old); null when a look would have to rebuild it. Never builds, never waits: a page that must not wait for the proxy asks this first.</summary>
    public ProxyLiveView? Peek() =>
        _view is not null && !_dirty && engine.Version == _engineSeen && clock.GetUtcNow() - _at <= MaxAge ? _view with { Applying = engine.Applying } : null;

    public async Task<ProxyLiveView> CurrentAsync(CancellationToken ct)
    {
        var stale = _view is null || _dirty || engine.Version != _engineSeen || clock.GetUtcNow() - _at > MaxAge;
        if (!stale) return _view! with { Applying = engine.Applying };
        await _gate.WaitAsync(ct);
        try
        {
            if (_view is null || _dirty || engine.Version != _engineSeen || clock.GetUtcNow() - _at > MaxAge)
            {
                _dirty = false; _engineSeen = engine.Version;
                var s = await status.ComputeAsync(ct);
                _view = new ProxyLiveView(s.Status, s.Routes, s.Domains, engine.Applying, s.AppRoutes); _at = clock.GetUtcNow();
            }
            return _view with { Applying = engine.Applying };
        }
        finally { _gate.Release(); }
    }
}
