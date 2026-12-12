using System.Collections.Concurrent;

namespace Caddy.Proxy;

/// <summary>
/// What the probes found, in memory (no table, no migration): per target (<c>host:port</c>) the last result, and the list of probed routes the worker read last. A restart starts empty and the first round fills it within a minute.
/// </summary>
public sealed class TargetProbes
{
    private readonly ConcurrentDictionary<string, ProbeState> _states = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<ProbedRoute> _routes = [];

    /// <summary>The routes the last round looked at (the filter and the overview count over them).</summary>
    public IReadOnlyList<ProbedRoute> Routes => _routes;

    public void SetRoutes(IReadOnlyList<ProbedRoute> routes) => _routes = routes;

    public ProbeState? Get(string target) => _states.TryGetValue(target, out var s) ? s : null;

    /// <summary>Notes one result. Two failures in a row make a target "down" later; a name that does not resolve is neither a failure nor a success (unknown).</summary>
    public void Record(string target, ProbeResult result, int ms, DateTimeOffset now)
    {
        _states.AddOrUpdate(target,
            _ => Next(null, result, ms, now),
            (_, old) => Next(old, result, ms, now));
    }

    private static ProbeState Next(ProbeState? old, ProbeResult result, int ms, DateTimeOffset now) => result switch
    {
        ProbeResult.Ok => new(result, ms, 0, null, now),
        ProbeResult.Failed => new(result, 0, (old is { Last: ProbeResult.Failed } ? old.Fails : 0) + 1, old is { Last: ProbeResult.Failed, FailingSince: { } since } ? since : now, now),
        _ => new(result, 0, 0, null, now),
    };

    /// <summary>Forgets the targets that no route has any more.</summary>
    public void Retain(IReadOnlyCollection<string> targets)
    {
        var keep = new HashSet<string>(targets, StringComparer.Ordinal);
        foreach (var k in _states.Keys) if (!keep.Contains(k)) _states.TryRemove(k, out _);
    }
}

/// <summary>Asks one target whether it takes a connection.</summary>
public interface ITargetProber
{
    Task<(ProbeResult Result, int Ms)> ProbeAsync(string host, int port, CancellationToken ct);
}

/// <summary>A plain TCP connect with a time limit of two seconds; nothing is sent, the connection is closed at once. A name that does not resolve is <see cref="ProbeResult.Unresolved"/>.</summary>
public sealed class TcpTargetProber : ITargetProber
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public async Task<(ProbeResult Result, int Ms)> ProbeAsync(string host, int port, CancellationToken ct)
    {
        // the whole probe, the name lookup too, has two seconds: a resolver that does not answer must not hold the round
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Limit);
        System.Net.IPAddress[] addresses;
        try { addresses = await System.Net.Dns.GetHostAddressesAsync(host, cts.Token); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return (ProbeResult.Unresolved, 0); }
        if (addresses.Length == 0) return (ProbeResult.Unresolved, 0);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(addresses, port, cts.Token);
            return (ProbeResult.Ok, (int)Math.Max(1, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException or IOException && !ct.IsCancellationRequested)
        {
            return (ProbeResult.Failed, 0);
        }
    }
}
