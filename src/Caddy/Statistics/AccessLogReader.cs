using System.Diagnostics;
using Base.Web.Settings;
using Caddy.Protection;
using Microsoft.Extensions.Hosting;

namespace Caddy.Statistics;

public sealed record LiveLine(long Seq, DateTimeOffset At, string Client, string Method, string Host, string Path, int Status, int Ms, bool Own, string? Country = null);
public sealed record ReaderMeters(long Lines, long Bytes, long BusyMs, long Cycles, long Offset, long Skipped, long Gaps, long Unparsed, long Rows, bool StatsOn);

/// <summary>
/// The one reader of Caddy's access log (ARCHITECTURE.md, sections 6 and 10; there is never a second one). Every 10 seconds it looks at the file's length; with nothing new it does
/// nothing else (no read, no database call). Otherwise it reads at most 8 MiB of whole lines, writes level 1 and 2 of the statistics (DuckDB) and the checkpoint in one transaction, and
/// only then hands the same lines to the protection counters and to the live log, which is a ring of the last 200 lines in memory. While a live stream is open it wakes every second.
/// </summary>
public sealed class AccessLogReader(StatsStore stats, ProtectionService protection, SettingsStore settings, TimeProvider clock, ILogger<AccessLogReader> log) : BackgroundService
{
    public string File { get; init; } = "/run/caddy/logs/access.json";
    public const int RingSize = 200;
    /// <summary>Bytes of log per cycle (at most): small batches keep the peak of memory low during a backlog (measured: 8 MiB peaks near 400 MB, 2 MiB near 310 MB).</summary>
    public int MaxBatch { get; init; } = 2 << 20;
    /// <summary>The wait between two cycles while a backlog lasts (never a tight loop).</summary>
    public TimeSpan BacklogPause { get; init; } = TimeSpan.FromMilliseconds(300);

    private TailCheckpoint? _cp; private bool _loaded;
    private long _lines, _bytes, _busyMs, _cycles, _skipped, _gaps, _unparsed, _rows, _seq; private bool _statsOn = true;
    private readonly LinkedList<LiveLine> _ring = new(); private readonly object _ringGate = new();
    private int _watchers;
    /// <summary>The most live streams (the live log and the page streams together) that may be open at once.</summary>
    public const int MaxStreams = 10;
    /// <summary>Today's numbers per host, in memory: what the live streams send (loaded from the file at the first cycle, raised by every cycle).</summary>
    public TodayCounters Today { get; } = new(clock);
    public long LastSeq => Interlocked.Read(ref _seq);

    public ReaderMeters Meters => new(_lines, _bytes, _busyMs, _cycles, _cp?.Offset ?? 0, _skipped, _gaps, _unparsed, _rows, _statsOn);

    /// <summary>A live stream registers while it is open (the reader then wakes every second); false when too many are open.</summary>
    public bool TryWatch() { if (Interlocked.Increment(ref _watchers) > MaxStreams) { Interlocked.Decrement(ref _watchers); return false; } return true; }
    public void Unwatch() => Interlocked.Decrement(ref _watchers);

    public IReadOnlyList<LiveLine> Since(long seq, int max) { lock (_ringGate) return [.. _ring.Where(l => l.Seq > seq).Take(max)]; }
    public IReadOnlyList<LiveLine> Recent() { lock (_ringGate) return [.. _ring]; }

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
                    _batch = Math.Max(MinBatch, (_batch > 0 ? _batch : MaxBatch) / 2);
                    throw;
                }
                if (_batch > 0 && _batch < MaxBatch) _batch = Math.Min(MaxBatch, _batch * 2);   // after a success grow back step by step
                Today.Add(events.Select(e => e with { Host = stats.HostFor(e.Host) }));
            }
            finally { _todayGate.Release(); }
        }
        else await stats.SaveCheckpointAsync(r.Checkpoint, ct);
        _cp = r.Checkpoint; _checkHead = false;
        if (r.Gap) { _gaps++; if (s.Enabled) await stats.SetMetaAsync("gap_at", clock.GetUtcNow().ToString("O"), ct); }
        _skipped += r.Skipped; _lines += events.Count; _bytes += r.Lines.Sum(l => l.Length + 1);
        // the same lines, after they are safe: the protection counters (memory) and the live ring (memory)
        if (events.Count > 0)
        {
            var extra = ProtectionSettings.Read(await settings.GetInstanceAsync(ct)).Rules.ScannerExtra;
            protection.Count(events, extra);
            lock (_ringGate)
                foreach (var e in events.TakeLast(RingSize)) { _ring.AddLast(new LiveLine(++_seq, e.At, e.Client, e.Method, e.Host, e.Path, e.Status, e.DurationMs, e.Own, Caddy.Shield.CountryLookup.Of(e.Client))); if (_ring.Count > RingSize) _ring.RemoveFirst(); }
        }
        _busyMs += (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // a backlog just ended: its lines and events were large short-lived garbage; give the memory back at once instead of keeping it until the next collection
        if (_bigRun && !r.More) { _bigRun = false; GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true); }
        else if (r.Lines.Count > 5000) _bigRun = true;
        return r.More;
    }
    private bool _bigRun;
    private int _batch;   // 0: MaxBatch; smaller after a round failed for memory
    public const int MinBatch = 32 << 10;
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
            try { await Task.Delay(more ? BacklogPause : Volatile.Read(ref _watchers) > 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
