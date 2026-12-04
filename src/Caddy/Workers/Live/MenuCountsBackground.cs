using Base.Data;
using Base.Service;
using Base.Ui;
using Caddy.Services;
using Npgsql;

namespace Caddy.Live;

/// <summary>Reads the counts once at the start, then whenever something pokes it or a minute has passed. A failed read keeps the old counts (the next try is a minute away at the most).</summary>
public sealed class MenuCountsBackground(MenuCounts counts, ILogger<MenuCountsBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await counts.RefreshAsync(stop); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The counts of the menu's badges could not be read"); }
            try
            {
                await counts.WaitAsync(TimeSpan.FromMinutes(1), stop);      // a poke or a minute
                await Task.Delay(TimeSpan.FromSeconds(3), stop);            // and never more often than every few seconds, however many pokes there were
            }
            catch (OperationCanceledException) { return; }
        }
    }
}
