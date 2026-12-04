using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// At start, and then once a minute at most while nothing else asks: read the live configuration and bring the record up to date (a revision that was
/// loaded but not sealed becomes applied; a running proxy that was never read is adopted). It never changes the proxy.
/// </summary>
public sealed class ProxyBackground(IProxyGateway gateway, ApplyEngine engine, ILogger<ProxyBackground> log) : BackgroundService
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
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "The first read of the proxy failed (try {Attempt})", attempt + 1);
                await Task.Delay(TimeSpan.FromSeconds(5), stop);
            }
        }
    }
}
