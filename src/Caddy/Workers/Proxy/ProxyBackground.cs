using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// Once, at start: read the live configuration and bring the record up to date (a revision that was loaded but not sealed becomes applied; a running proxy
/// that was never read is adopted), under the apply lock, and again until the proxy answers. Later applies reconcile at their own start. Only a cut-off watch
/// makes it load (it goes back to the earlier revision); otherwise it never changes the proxy.
/// </summary>
public sealed class ProxyBackground(ApplyEngine engine, ILogger<ProxyBackground> log, RevisionStore? revisions = null, ConfigFreshness? freshness = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // the database or the proxy may still be starting: tried again every few seconds until the proxy answers (every apply reconciles on its own as well)
        for (var attempt = 1; !stop.IsCancellationRequested; attempt++)
        {
            try
            {
                if (await engine.ReconcileAtStartAsync(stop)) { await CheckFreshnessAsync(stop); return; }
                log.LogWarning("The proxy does not answer yet (try {Attempt})", attempt);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "The first read of the proxy failed (try {Attempt})", attempt);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stop);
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
