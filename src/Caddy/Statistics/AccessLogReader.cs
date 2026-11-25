using System.Diagnostics;
using Base.Data;
using Base.Web.Settings;
using Caddy.Protection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Caddy.Statistics;

public sealed record LiveLine(long Seq, DateTimeOffset At, string Client, string Method, string Host, string Path, int Status, int Ms);
public sealed record ReaderMeters(long Lines, long Bytes, long BusyMs, long Cycles, long Offset, long Skipped, long Gaps, long Unparsed, long Rows, bool StatsOn);

/// <summary>
/// The one reader of Caddy's access log (ARCHITECTURE.md, sections 6 and 10; there is never a second one). Every 10 seconds it looks at the file's length; with nothing new it does
/// nothing else (no read, no database call). Otherwise it reads at most 8 MiB of whole lines, writes level 1 and 2 of the statistics and the checkpoint in one transaction, and
/// only then hands the same lines to the protection counters and to the live log, which is a ring of the last 200 lines in memory. While a live stream is open it wakes every second.
/// </summary>
public sealed class AccessLogReader(NpgsqlDataSource db, StatsStore stats, ProtectionService protection, SettingsStore settings, TimeProvider clock, ILogger<AccessLogReader> log) : BackgroundService
{
    public string File { get; init; } = "/var/log/caddy/access.json";
    public const int RingSize = 200;

    private TailCheckpoint? _cp; private bool _loaded;
    private long _lines, _bytes, _busyMs, _cycles, _skipped, _gaps, _unparsed, _rows, _seq; private bool _statsOn = true;
    private readonly LinkedList<LiveLine> _ring = new(); private readonly object _ringGate = new();
    private int _watchers;

    public ReaderMeters Meters => new(_lines, _bytes, _busyMs, _cycles, _cp?.Offset ?? 0, _skipped, _gaps, _unparsed, _rows, _statsOn);

    /// <summary>A live stream registers while it is open (the reader then wakes every second); false when too many are open.</summary>
    public bool TryWatch() { if (Interlocked.Increment(ref _watchers) > 5) { Interlocked.Decrement(ref _watchers); return false; } return true; }
    public void Unwatch() => Interlocked.Decrement(ref _watchers);

    public IReadOnlyList<LiveLine> Since(long seq, int max) { lock (_ringGate) return [.. _ring.Where(l => l.Seq > seq).Take(max)]; }
    public long LastSeq { get { lock (_ringGate) return _ring.Last?.Value.Seq ?? 0; } }
    public IReadOnlyList<LiveLine> Recent() { lock (_ringGate) return [.. _ring]; }

    private async Task<TailCheckpoint?> LoadAsync(CancellationToken ct)
    {
        if (_loaded) return _cp;
        _cp = await db.FirstAsync("select head_hash, head_len, byte_offset from log_checkpoints where source = 'access'", r => new TailCheckpoint(r.GetFieldValue<byte[]>(0), r.GetInt32(1), r.GetInt64(2)), ct);
        _loaded = true; return _cp;
    }

    /// <summary>One cycle. Returns true when more waits in the file (the caller comes back after a second, never in a tight loop).</summary>
    public async Task<bool> CycleAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var cp = await LoadAsync(ct);
        // nothing new: one look at the file's length, no read and no database call
        if (cp is not null && System.IO.File.Exists(File) && new FileInfo(File).Length == cp.Offset && cp.HeadLen > 0 && new FileInfo(File).Length >= cp.HeadLen && !_checkHead) { _cycles++; return false; }
        var r = LogTail.Read(File, cp);
        _cycles++;
        if (cp is not null && r.Lines.Count == 0 && r.Skipped == 0 && !r.Gap && r.Checkpoint.Offset == cp.Offset && r.Checkpoint.HeadHash.AsSpan().SequenceEqual(cp.HeadHash)) { _checkHead = false; return false; }
        var events = new List<AccessEvent>(r.Lines.Count);
        foreach (var line in r.Lines) if (AccessLine.TryParse(line) is { } e) events.Add(e); else _unparsed++;
        var s = StatsSettings.Read(await settings.GetInstanceAsync(ct));
        _statsOn = s.Enabled;
        if (s.Enabled) _rows += await stats.WriteAsync(events, r.Checkpoint, level1: true, ct);
        else await db.ExecAsync("insert into log_checkpoints (source, head_hash, head_len, byte_offset, updated_at) values ('access', $1, $2, $3, now()) on conflict (source) do update set head_hash = excluded.head_hash, head_len = excluded.head_len, byte_offset = excluded.byte_offset, updated_at = now()", ct, r.Checkpoint.HeadHash, r.Checkpoint.HeadLen, r.Checkpoint.Offset);
        _cp = r.Checkpoint; _checkHead = false;
        if (r.Gap) { _gaps++; if (s.Enabled) await stats.SetMetaAsync("gap_at", clock.GetUtcNow().ToString("O"), ct); }
        _skipped += r.Skipped; _lines += events.Count; _bytes += r.Lines.Sum(l => l.Length + 1);
        // the same lines, after they are safe: the protection counters (memory) and the live ring (memory)
        if (events.Count > 0)
        {
            var extra = ProtectionSettings.Read(await settings.GetInstanceAsync(ct)).Rules.ScannerExtra;
            protection.Count(events, extra);
            lock (_ringGate)
                foreach (var e in events.TakeLast(RingSize)) { _ring.AddLast(new LiveLine(++_seq, e.At, e.Client, e.Method, e.Host, e.RawPath, e.Status, e.DurationMs)); if (_ring.Count > RingSize) _ring.RemoveFirst(); }
        }
        _busyMs += (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return r.More;
    }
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
            try { await Task.Delay(more ? TimeSpan.FromSeconds(1) : Volatile.Read(ref _watchers) > 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
