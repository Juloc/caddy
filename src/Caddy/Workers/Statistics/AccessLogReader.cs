using System.Diagnostics;
using Base.Web.Settings;
using Caddy.Protection;
using Microsoft.Extensions.Hosting;

namespace Caddy.Statistics;

public sealed record LiveLine(long Seq, DateTimeOffset At, string Client, string Method, string Host, string Path, int Status, int Ms, bool Own, string? Country = null);
public sealed record ReaderMeters(long Lines, long Bytes, long BusyMs, long Cycles, long Offset, long Skipped, long Gaps, long Unparsed, long Rows, bool StatsOn);

/// <summary>
/// The one reader of Caddy's access log (ARCHITECTURE.md, sections 6 and 10; there is never a second one). Every 10 seconds it looks at the file's length; with nothing new it does
/// nothing else (no read, no database call). Otherwise it reads at most 2 MiB (<see cref="MaxBatch"/>) of whole lines, writes level 1 and 2 of the statistics (DuckDB) and the checkpoint in one transaction, and
/// only then hands the same lines to the protection counters and to the live log, which is a ring of the last 200 lines in memory. While a live stream is open (the live channel, <see cref="Caddy.Live.LiveBeat"/>) it wakes every second.
/// </summary>
public sealed class AccessLogReader(StatsStore stats, ProtectionService protection, SettingsStore settings, TimeProvider clock, ILogger<AccessLogReader> log, Caddy.Live.LiveBeat? beat = null, Caddy.Shield.RefusalCounter? refusals = null, HostActivity? hostActivity = null) : BackgroundService
{
    public string File { get; init; } = "/run/caddy/logs/access.json";
    public const int RingSize = 200;
    /// <summary>The passive signal for the target check: per host the requests, the upstream errors and the last good answer of the last 15 minutes, in memory.</summary>
    public HostActivity Activity { get; } = hostActivity ?? new HostActivity(clock);
    /// <summary>Bytes of log per cycle (at most): small batches keep the peak of memory low during a backlog (measured: 8 MiB peaks near 400 MB, 2 MiB near 310 MB).</summary>
    public int MaxBatch { get; init; } = 1 << 20;   // about 1,700 lines of a typical log
    /// <summary>The wait between two cycles while a backlog lasts (never a tight loop).</summary>
    public TimeSpan BacklogPause { get; init; } = TimeSpan.FromMilliseconds(300);

    private TailCheckpoint? _cp; private bool _loaded;
    private long _lines, _bytes, _busyMs, _cycles, _skipped, _gaps, _unparsed, _rows, _seq; private bool _statsOn = true;
    private readonly LinkedList<LiveLine> _ring = new(); private readonly object _ringGate = new();
    /// <summary>Today's numbers per host, in memory: what the live streams send (loaded from the file at the first cycle, raised by every cycle).</summary>
    public TodayCounters Today { get; } = new(clock);
    public long LastSeq => Interlocked.Read(ref _seq);

    public ReaderMeters Meters => new(_lines, _bytes, _busyMs, _cycles, _cp?.Offset ?? 0, _skipped, _gaps, _unparsed, _rows, _statsOn);

    public IReadOnlyList<LiveLine> Since(long seq, int max) { lock (_ringGate) return [.. _ring.Where(l => l.Seq > seq).Take(max)]; }
    public IReadOnlyList<LiveLine> Recent() { lock (_ringGate) return [.. _ring]; }

    /// <summary>The last requests of one host (newest first) from the ring: what the side panel of a route shows.</summary>
    public IReadOnlyList<LiveLine> RecentFor(string host, int max)
    {
        var key = HostActivity.Key(host);
        lock (_ringGate) return [.. _ring.Reverse().Where(l => HostActivity.Key(l.Host) == key).Take(max)];
    }

    /// <summary>Starts today's in-memory numbers from the file (once). A live stream calls it when it opens, so an idle day shows its sums at once.</summary>
    public async Task EnsureTodayAsync(CancellationToken ct)
    {
        await _todayGate.WaitAsync(ct);
        try { await LoadTodayAsync(ct); } finally { _todayGate.Release(); }
    }
    private readonly SemaphoreSlim _todayGate = new(1, 1);   // a load never falls between a cycle's write and its count (that would count the cycle twice)
    private async Task LoadTodayAsync(CancellationToken ct) { if (!Today.Loaded) Today.Load(await stats.HourlyFromAsync(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct)); }

    private async Task<TailCheckpoint?> LoadAsync(CancellationToken ct)
    {
        if (_loaded) return _cp;
        _cp = await stats.CheckpointAsync(ct);
        _loaded = true; return _cp;
    }

    /// <summary>One cycle. Returns true when more waits in the file (the caller comes back after a second, never in a tight loop).</summary>
    public async Task<bool> CycleAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var cp = await LoadAsync(ct);
        // nothing new: one look at the file's length, no read and no database call
        if (cp is not null && System.IO.File.Exists(File) && new FileInfo(File).Length == cp.Offset && cp.HeadLen > 0 && new FileInfo(File).Length >= cp.HeadLen && !_checkHead) { _cycles++; return false; }
        var r = LogTail.Read(File, cp, null, _batch > 0 ? _batch : MaxBatch);
        _cycles++;
        if (cp is not null && r.Lines.Count == 0 && r.Skipped == 0 && !r.Gap && r.Checkpoint.Offset == cp.Offset && r.Checkpoint.HeadHash.AsSpan().SequenceEqual(cp.HeadHash)) { _checkHead = false; return false; }
        var events = new List<AccessEvent>(r.Lines.Count);
        foreach (var line in r.Lines) if (AccessLine.TryParse(line) is { } e) events.Add(e); else _unparsed++;
        events = await stats.ClassifyAsync(events, ct);
        var s = StatsSettings.Read(await settings.GetInstanceAsync(ct));
        _statsOn = s.Enabled;
        var writeFailed = false;
        if (s.Enabled)
        {
            await _todayGate.WaitAsync(ct);
            try
            {
                await LoadTodayAsync(ct);   // the day so far, once, before this cycle is counted
                try { _rows += await stats.WriteAsync(events, r.Checkpoint, level1: true, ct); }
                catch (DuckDB.NET.Data.DuckDBException e) when (e.Message.Contains("Out of Memory", StringComparison.OrdinalIgnoreCase))
                {
                    // a piece of backlog over many days can exceed the statistics' memory ceiling; the same piece again would fail for ever: take half next round
                    _batch = NextBatch(_batch > 0 ? _batch : MaxBatch, MaxBatch, failed: true);
                    throw;
                }
                catch (Exception e) when (e is DuckDB.NET.Data.DuckDBException or InvalidOperationException or IOException)
                {
                    // any other failure of the write must not stop protection, refusals, activity and the live ring: they get the lines once now, the file gets them when a later cycle writes
                    // (the checkpoint did not move, so the same lines come again; _handedFrom/_handedCount keep them from being handed up twice)
                    log.LogWarning(e, "Writing the statistics failed; the lines still go to protection and the live log, the write is tried again");
                    writeFailed = true;
                }
                if (!writeFailed)
                {
                    if (_batch > 0 && _batch < MaxBatch) _batch = NextBatch(_batch, MaxBatch, failed: false);   // after a success grow back step by step
                    Today.Add(events.Select(e => e with { Host = stats.HostFor(e.Host) }));
                }
            }
            finally { _todayGate.Release(); }
        }
        else await stats.SaveCheckpointAsync(r.Checkpoint, ct);
        if (writeFailed)
        {
            // handed up once, then wait: the checkpoint stays, the next cycle reads the same lines again
            await HandUpAsync(events, cp?.Offset ?? -1, failed: true, ct);
            _busyMs += (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return false;
        }
        _cp = r.Checkpoint; _checkHead = false;
        if (r.Gap) { _gaps++; if (s.Enabled) await stats.SetMetaAsync("gap_at", clock.GetUtcNow().ToString("O"), ct); }
        _skipped += r.Skipped; _lines += events.Count; _bytes += r.Lines.Sum(l => l.Length + 1);
        await HandUpAsync(events, cp?.Offset ?? -1, failed: false, ct);
        _busyMs += (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // a backlog just ended: its lines and events were large short-lived garbage; give the memory back at once instead of keeping it until the next collection
        if (_bigRun && !r.More) { _bigRun = false; GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true); }
        else if (r.Lines.Count > 5000) _bigRun = true;
        return r.More;
    }

    private long? _handedFrom; private int _handedCount;   // after a failed write: the offset the lines started at, and how many of their events were handed up already

    /// <summary>The same lines, after they are safe (or, when the write failed, once anyway): the protection counters (memory), the refusals, the activity and the live ring (memory). Events already handed up for this start (a failed write before) are skipped.</summary>
    private async Task HandUpAsync(List<AccessEvent> all, long start, bool failed, CancellationToken ct)
    {
        var events = _handedFrom == start ? all.Skip(Math.Min(_handedCount, all.Count)).ToList() : all;
        if (failed) { _handedFrom = start; _handedCount = all.Count; } else { _handedFrom = null; _handedCount = 0; }
        if (events.Count > 0)
        {
            var extra = ProtectionSettings.Read(await settings.GetInstanceAsync(ct)).Rules.ScannerExtra;
            protection.Count(events, extra);
            if (refusals is not null) await refusals.CountAsync(events, ct);   // what the block lists and the country rules refused (the marker in the log), per hour
            Activity.Add(events.Select(e => new ActivityEvent(e.Host, e.At, e.Status, e.Location, e.Refused is not null)));
            var fresh = new List<LiveLine>();
            lock (_ringGate)
                foreach (var e in events.TakeLast(RingSize)) { var line = new LiveLine(++_seq, e.At, e.Client, e.Method, e.Host, e.Path, e.Status, e.DurationMs, e.Own, Caddy.Shield.CountryLookup.Of(e.Client)); fresh.Add(line); _ring.AddLast(line); if (_ring.Count > RingSize) _ring.RemoveFirst(); }
            // the live channel (memory only, and nothing at all while nobody watches): the new rows of the live log, and "the numbers of today changed" for the overview
            if (beat is { Watched: true }) { beat.LogRows(fresh); beat.RequestsChanged(); }
        }
    }
    private bool _bigRun;
    private int _batch;   // 0: MaxBatch; smaller after a round failed for memory
    /// <summary>Never below two lines of the longest allowed size: a smaller batch could not hold one whole line and the reader would stall for good.</summary>
    public const int MinBatch = 2 * LogTail.MaxLine;
    /// <summary>The next batch size: half after an out-of-memory failure (never below MinBatch), double after a success (never above max).</summary>
    public static int NextBatch(int current, int max, bool failed) => failed ? Math.Max(MinBatch, current / 2) : Math.Min(max, current * 2);
    private bool _checkHead = true;   // the first cycle after a start compares the file's head too, later cycles only its length

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            var more = false;
            try { more = await CycleAsync(stop); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The access log reader failed"); }
            try { await stats.CloseIfIdleAsync(stop); } catch (OperationCanceledException) { return; } catch (Exception e) { log.LogWarning(e, "Closing the statistics file failed"); }
            try { await Task.Delay(more ? BacklogPause : beat is { Watched: true } ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
