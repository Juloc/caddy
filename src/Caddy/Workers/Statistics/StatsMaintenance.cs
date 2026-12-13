using Base.Core;
using Base.Web.Settings;
using Microsoft.Extensions.Hosting;

namespace Caddy.Statistics;

/// <summary>The hourly size check and the daily fold of the statistics (ARCHITECTURE.md, section 6). Nothing here runs per request.</summary>
public sealed class StatsMaintenance(StatsStore stats, SettingsStore settings, TimeProvider clock, ILogger<StatsMaintenance> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await RunAsync(stop); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The statistics maintenance failed"); }
            try { await Task.Delay(TimeSpan.FromHours(1), stop); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task RunAsync(CancellationToken ct, bool forceFold = false)
    {
        var s = StatsSettings.Read(await settings.GetInstanceAsync(ct));
        if (!s.Enabled) return;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await stats.MakeTopListsAsync(today, ct);   // first: both the age limit and the ceiling delete single requests, and a finished day's top lists are made from them
        await stats.DropOldDaysAsync(ct);
        var foldDue = forceFold || clock.GetUtcNow().UtcDateTime.Hour >= 3 && await stats.MetaAsync("last_fold", ct) != today.ToString("O");
        await stats.EnforceCeilingAsync(s.CeilingBytes, foldDue, ct);
        if (foldDue) await stats.SetMetaAsync("last_fold", today.ToString("O"), ct);
        await stats.CloseIfIdleAsync(ct);
    }
}
