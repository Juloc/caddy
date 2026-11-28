using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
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
        await stats.DropOldDaysAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var foldDue = forceFold || clock.GetUtcNow().UtcDateTime.Hour >= 3 && await stats.MetaAsync("last_fold", ct) != today.ToString("O");
        await stats.EnforceCeilingAsync(s.CeilingBytes, foldDue, ct);
        if (foldDue) await stats.SetMetaAsync("last_fold", today.ToString("O"), ct);
        await stats.CloseIfIdleAsync(ct);
    }
}

internal static class StatsEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapStats(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stats", async (string? period, string? host, bool? hideOwn, StatsQuery q, HttpContext ctx) =>
            await q.ViewAsync(period ?? "24h", host, ctx.RequestAborted, hideOwn ?? false) is { } v ? Results.Ok(v) : Error.Invalid("stats.period", "Unknown period.").ToHttp()).RequireRole(Roles.Admin);   // the top lists hold client addresses

        app.MapGet("/api/stats/hosts", async (StatsQuery q, HttpContext ctx) => new { items = await q.HostsAsync(ctx.RequestAborted) });

        app.MapGet("/api/stats/reader", async (AccessLogReader reader, StatsStore store, SettingsStore settings, HttpContext ctx) =>
        {
            var s = StatsSettings.Read(await settings.GetInstanceAsync(ctx.RequestAborted));
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            return new { meters = reader.Meters, sizes = await store.SizesForViewAsync(ctx.RequestAborted), writerOpen = store.IsOpen, ceilingMegabytes = s.CeilingMegabytes, enabled = s.Enabled, process = new { cpuMs = (long)proc.TotalProcessorTime.TotalMilliseconds, workingSetBytes = proc.WorkingSet64, managedBytes = GC.GetTotalMemory(false), managedCommittedBytes = GC.GetGCMemoryInfo().TotalCommittedBytes } };
        }).RequireRole(Roles.Admin);

        // runs the hourly size check and the daily fold now and says how long they took (the numbers of the budget in section 6)
        app.MapPost("/api/stats/maintain", async (StatsMaintenance m, HttpContext ctx) =>
        {
            var proc = System.Diagnostics.Process.GetCurrentProcess(); var cpu0 = proc.TotalProcessorTime; var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            await m.RunAsync(ctx.RequestAborted, forceFold: true);
            proc.Refresh();
            return new { ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds, cpuMs = (long)(proc.TotalProcessorTime - cpu0).TotalMilliseconds };
        }).RequireRole(Roles.Admin);

        // the live log: at most 5 streams, 20 lines a second, 10 minutes each; it reads the reader's ring in memory and never asks the database
        app.MapGet("/api/stats/live", async (AccessLogReader reader, HttpContext ctx) =>
        {
            if (!reader.TryWatch()) return Error.Conflict("stats.live_busy", "Too many live views are open.").ToHttp();
            try
            {
                ctx.Response.Headers.ContentType = "text/event-stream"; ctx.Response.Headers.CacheControl = "no-store";
                var stop = ctx.RequestAborted; var clock = (ctx.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System); var until = clock.GetUtcNow().AddMinutes(10);
                var last = 0L;
                foreach (var l in reader.Recent().TakeLast(200)) { await ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(l, Json) + "\n\n", stop); last = l.Seq; }
                await ctx.Response.Body.FlushAsync(stop);
                while (!stop.IsCancellationRequested && clock.GetUtcNow() < until)
                {
                    await Task.Delay(1000, stop);
                    var fresh = reader.Since(last, 20);
                    if (fresh.Count == 0) { await ctx.Response.WriteAsync(": keep\n\n", stop); await ctx.Response.Body.FlushAsync(stop); continue; }
                    foreach (var l in fresh) { await ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(l, Json) + "\n\n", stop); last = l.Seq; }
                    await ctx.Response.Body.FlushAsync(stop);
                }
            }
            catch (OperationCanceledException) { }
            finally { reader.Unwatch(); }
            return Results.Empty;
        }).RequireRole(Roles.Admin);
    }
}
