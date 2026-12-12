using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// Every minute: a plain TCP connect (two seconds at most, eight at a time, no byte sent) to the upstream of every enabled proxy route, and the results into <see cref="TargetProbes"/> (memory only). The list of what is asked is read from the stored routes
/// every round, so nothing is probed that is not a route (<see cref="TargetProbeRules.Routes"/>).
/// </summary>
public sealed class TargetProbeBackground(ProxyStore store, TargetProbes probes, ITargetProber prober, TimeProvider clock, ILogger<TargetProbeBackground> log, TargetView? view = null, ProxyLive? live = null) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);
    public const int AtOnce = 8;

    /// <summary>One round over the routes of the snapshot (the tests call it with a fake prober).</summary>
    public async Task RoundAsync(Snapshot snapshot, CancellationToken ct)
    {
        var routes = TargetProbeRules.Routes(snapshot);
        var targets = TargetProbeRules.Targets(routes);
        probes.SetRoutes(routes);
        probes.Retain(targets);
        using var gate = new SemaphoreSlim(AtOnce);
        await Task.WhenAll(targets.Select(async target =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var (host, port) = TargetProbeRules.Split(target);
                var (result, ms) = await prober.ProbeAsync(host, port, ct);
                probes.Record(target, result, ms, clock.GetUtcNow());
            }
            finally { gate.Release(); }
        }));
        // the head of the overview shows how many targets do not answer: when that number moved, the live channel tells it to look again
        if (view is not null && live is not null)
        {
            var down = view.DownIds().Count;
            if (down != _lastDown) { _lastDown = down; live.Touch(); }
        }
    }
    private int _lastDown;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await RoundAsync(await store.SnapshotAsync(stop), stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The target check failed"); }
            try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
