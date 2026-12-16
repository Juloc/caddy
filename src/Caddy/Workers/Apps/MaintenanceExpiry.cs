using Microsoft.Extensions.Hosting;

namespace Caddy.Apps;

/// <summary>
/// The end of the wait page's mark (ARCHITECTURE.md, section 15): a round every minute takes off every mark whose time is over (an app that crashed while it updated never switches it off) and asks the applier to apply at once.
/// The round is a method, so a test runs one itself.
/// </summary>
public sealed class MaintenanceExpiry(AppStore store, AppApplier applier, TimeProvider clock, ILogger<MaintenanceExpiry> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    /// <summary>One round: clears the marks that are over and, when there were any, asks for an urgent apply. Returns how many routes were cleared.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var cleared = await store.ExpireMaintenanceAsync(clock.GetUtcNow(), ct);
        if (cleared > 0) applier.Poke(urgent: true);
        return cleared;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await RunAsync(stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of the wait page expiry failed ({Type}).", e.GetType().Name); }
            try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
