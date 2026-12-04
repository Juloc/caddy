using System.Text.Json;
using Base.Core;
using Base.Data;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Caddy.Protection;

/// <summary>Every 10 seconds the two logs are read (the length first: nothing new, nothing done), every 30 the rating runs, every minute the block file is kept right, every day the old is deleted.</summary>
public sealed class ProtectionBackground(ProtectionService protection, BlockService blocks, TimeProvider clock, ILogger<ProtectionBackground> log) : BackgroundService
{
    /// <summary>
    /// At the start: the guard opens its event file as the proxy's user and would make it readable for that user only, so the app makes it first (group may read and write),
    /// and the block list is written from the table, so a restart of the app or of the proxy always finds the list that is true now.
    /// </summary>
    private async Task PrepareAsync(CancellationToken stop)
    {
        try
        {
            var dir = Path.GetDirectoryName(protection.EventFile)!;
            if (!Directory.Exists(dir)) return;                       // a stack without the shared folder: the guard is not in use
            if (!File.Exists(protection.EventFile)) File.WriteAllBytes(protection.EventFile, []);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(protection.EventFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            await blocks.SyncFileAsync(stop);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "The shared folder of the guard could not be prepared"); }
    }

    private async Task<bool> Step(string name, Func<Task> run, CancellationToken stop)
    {
        try { await run(); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) { log.LogWarning(e, "The protection step {Step} failed", name); return true; }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await PrepareAsync(stop);
        try { await Task.Delay(TimeSpan.FromSeconds(8), stop); } catch (OperationCanceledException) { return; }
        DateTimeOffset lastEval = default, lastTick = default, lastClean = default;
        while (!stop.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            // each step has its own try: one that keeps failing must never stop the others (the rating, the block file and the clean-up)
            if (!await Step("events", () => protection.IngestEventsAsync(stop), stop)) return;
            if (now - lastEval >= TimeSpan.FromSeconds(30)) { lastEval = now; if (!await Step("rating", () => protection.EvaluateAsync(stop), stop)) return; }
            if (now - lastTick >= TimeSpan.FromMinutes(1)) { lastTick = now; if (!await Step("block file", () => blocks.TickAsync(stop), stop)) return; }
            if (now - lastClean >= TimeSpan.FromDays(1)) { lastClean = now; if (!await Step("clean-up", () => blocks.CleanupAsync(stop), stop)) return; }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
