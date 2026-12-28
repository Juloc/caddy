using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Caddy.Statistics;

namespace Caddy.Services;

// The statistics live in a DuckDB file, not in PostgreSQL, so these are Execute services by nature (no request connection is held). The live streams of 0.x (/api/stats/live, /api/live/*) come back with the pages that show them, on the base's live channel.

/// <summary>The statistics view; the top lists hold client addresses, so the administrator.</summary>
[Tool(Main = true)]
public sealed class ReadStats(StatsQuery query) : Service<StatsIn, StatsView>
{
    public override ServiceInfo Info => new(Op.Read, "stats.read", Area.Admin) { GoesOut = false, ForeignText = true };
    protected override async ValueTask<Result<StatsView>> Run(Call<StatsIn> c) =>
        await query.ViewAsync(c.In.Period ?? "24h", c.In.Host, c.Ct, c.In.HideOwn ?? false, c.In.HideBlocked ?? false) is { } v ? v : Error.Invalid("stats.period", "Unknown period.");
}

public sealed record StatsHosts(IReadOnlyList<string> Items);

[Tool]
public sealed class ReadStatsHosts(StatsQuery query) : Service<None, StatsHosts>
{
    public override ServiceInfo Info => new(Op.Read, "stats.read") { ForeignText = true };
    protected override async ValueTask<Result<StatsHosts>> Run(Call<None> c) => new StatsHosts(await query.HostsAsync(c.Ct));
}

public sealed record HostRequests(IReadOnlyDictionary<string, HostCount> ByHost);

/// <summary>The requests of the last 24 hours of every host, for the columns of the list of routes.</summary>
[NoTool("a column of the list of routes; the numbers per host are in read_stats")]
public sealed class ReadHostRequests(StatsQuery query) : Service<None, HostRequests>
{
    public override ServiceInfo Info => new(Op.Read, "stats.read", Area.Admin) { GoesOut = false, ForeignText = true };
    protected override async ValueTask<Result<HostRequests>> Run(Call<None> c) => new HostRequests(await query.HostRequestsAsync(c.Ct));
}

public sealed record ReaderProcess(long CpuMs, long WorkingSetBytes, long ManagedBytes, long ManagedCommittedBytes);
public sealed record ReaderStatus(ReaderMeters Meters, StatsSizes Sizes, bool WriterOpen, long CeilingMegabytes, bool Enabled, ReaderProcess Process);

[ServiceEndpoint("GET", "/api/stats/reader")]
[Tool]
public sealed class ReadReaderStatus(AccessLogReader reader, StatsStore store, SettingsStore settings) : Service<None, ReaderStatus>
{
    public override ServiceInfo Info => new(Op.Read, "stats.read", Area.Admin) { ForeignText = true };
    protected override async ValueTask<Result<ReaderStatus>> Run(Call<None> c)
    {
        var s = StatsSettings.Read(await settings.GetInstanceAsync(c.Ct));
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        return new ReaderStatus(reader.Meters, await store.SizesForViewAsync(c.Ct), store.IsOpen, s.CeilingMegabytes, s.Enabled,
            new ReaderProcess((long)proc.TotalProcessorTime.TotalMilliseconds, proc.WorkingSet64, GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes));
    }
}

public sealed record MaintainResult(long Ms, long CpuMs);

/// <summary>Runs the hourly size check and the daily fold now and says how long they took (the numbers of the budget in section 6).</summary>
[ServiceEndpoint("POST", "/api/stats/maintain")]
[Tool]
public sealed class MaintainStats(StatsMaintenance maintenance) : Service<None, MaintainResult>
{
    public override ServiceInfo Info => new(Op.Execute, "stats.write", Area.Admin) { GoesOut = false };
    protected override async ValueTask<Result<MaintainResult>> Run(Call<None> c)
    {
        var proc = System.Diagnostics.Process.GetCurrentProcess(); var cpu0 = proc.TotalProcessorTime; var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        await maintenance.RunAsync(c.Ct, forceFold: true);
        proc.Refresh();
        return new MaintainResult((long)System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds, (long)(proc.TotalProcessorTime - cpu0).TotalMilliseconds);
    }
}

// ---------- the services of the statistics page (1.0 pilot, group C)

/// <summary>What the line under the statistics says: how much the reader has counted, how much room the file takes, and whether counting is on. Without the process numbers of <see cref="ReadReaderStatus"/> (reading those costs more than the rest of the part).</summary>
public sealed record ReaderLine(ReaderMeters Meters, StatsSizes Sizes, long CeilingMegabytes, bool Enabled);

[NoTool("a raw log line with client addresses; a page's own view")]
public sealed class ReadReaderLine(AccessLogReader reader, StatsStore store, SettingRules rules) : Service<None, ReaderLine>
{
    public override ServiceInfo Info => new(Op.Read, "stats.read", Area.Admin);

    protected override async ValueTask<Result<ReaderLine>> Run(Call<None> c)
    {
        var s = StatsSettings.Read(await c.Sql.InstanceAsync(rules, c.Ct));
        await c.Sql.ReleaseAsync();                    // the file of the statistics is read next, not the database
        return new ReaderLine(reader.Meters, await store.SizesForViewAsync(c.Ct), s.CeilingMegabytes, s.Enabled);
    }
}

/// <summary>How many of the newest lines of the access log the live log shows when the page is opened.</summary>
/// <param name="HideOwn">Leave out the requests that came from the owner's own addresses.</param>
public sealed record LiveLogIn(bool HideOwn);

public sealed record LiveLogRows(IReadOnlyList<LiveLine> Lines);

/// <summary>The newest lines of the access log, from the reader's ring in memory (the first rows of the live log; the stream brings the rest). No file, no database.</summary>
[NoTool("the live log shows client addresses and streams; a page's own view")]
public sealed class ReadLiveLog(AccessLogReader reader) : Service<LiveLogIn, LiveLogRows>
{
    public const int Rows = 20;

    public override ServiceInfo Info => new(Op.Execute, "stats.read", Area.Admin);   // client addresses

    protected override ValueTask<Result<LiveLogRows>> Run(Call<LiveLogIn> c) =>
        ValueTask.FromResult<Result<LiveLogRows>>(new LiveLogRows([.. reader.Recent().Where(l => !c.In.HideOwn || !l.Own).TakeLast(Rows)]));
}
