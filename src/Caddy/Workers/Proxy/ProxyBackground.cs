using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// At start, and then once a minute at most while nothing else asks: read the live configuration and bring the record up to date (a revision that was
/// loaded but not sealed becomes applied; a running proxy that was never read is adopted). It never changes the proxy.
/// </summary>
public sealed class ProxyBackground(IProxyGateway gateway, ApplyEngine engine, ILogger<ProxyBackground> log, RevisionStore? revisions = null, ConfigFreshness? freshness = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // the database may still be starting; a few tries, then the apply steps do the same on their own
        for (var attempt = 0; attempt < 5 && !stop.IsCancellationRequested; attempt++)
        {
            try
            {
                var read = await gateway.ReadConfigAsync(stop);
                if (read.Ok && !engine.Applying) await engine.ReconcileAsync(read.Value, stop);   // not while an apply (and its watch) runs: its lock is held
                await CheckFreshnessAsync(stop);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "The first read of the proxy failed (try {Attempt})", attempt + 1);
                await Task.Delay(TimeSpan.FromSeconds(5), stop);
            }
        }
    }

    /// <summary>After an app update the builder may write another document for the same data (a new log, say): found once here, shown on the overview as "apply to take it over" (<see cref="ConfigFreshness"/>). Never changes the proxy.</summary>
    private async Task CheckFreshnessAsync(CancellationToken stop)
    {
        if (revisions is null || freshness is null) return;
        try
        {
            var live = await revisions.LiveAsync(stop);
            if (live.RevisionId is not { } id || live.Adopt || live.Digest is not { } digest) return;
            var behind = ConfigFreshness.Compare(await revisions.DataAsync(id, stop), await revisions.SettingsAsync(id, stop), digest);
            if (behind is { } b) freshness.Set(digest, b);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "Could not tell whether the proxy runs the newest form of the configuration"); }
    }
}
