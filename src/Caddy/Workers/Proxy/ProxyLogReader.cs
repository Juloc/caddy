using System.Diagnostics;
using Base.Web;
using Caddy.Live;
using Caddy.Protection;
using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// The reader of the proxy's own log (<c>proxy.json</c>, <see cref="ConfigBuilder.ProxyLog"/>), the small sister of the access log's reader (there is exactly one of each). It keeps NOTHING on disk and in the database: at the start it reads at most the last
/// <see cref="StartBytes"/> of the file, then follows it with the same bounded reader (<see cref="LogTail"/>: whole lines only, a rolled file is known by its head and read from its start, a line longer than 64 KiB is cut). What it reads goes to the
/// <see cref="ProxyLogBook"/> (a ring of 500 lines and the last certificate attempt per name) and, while somebody watches, to the live log of the log page. With nothing new a cycle is one look at the file's length.
/// </summary>
public sealed class ProxyLogReader(ProxyLogBook book, LiveHub hub, TimeProvider clock, ILogger<ProxyLogReader> log) : BackgroundService
{
    public string File { get; init; } = ConfigBuilder.ProxyLogPath(new ProxySettings().LogFile);
    /// <summary>How much of the end of the file a start reads (what the page can show at once, and the certificate attempts of the last days).</summary>
    public int StartBytes { get; init; } = 2 << 20;
    /// <summary>Bytes of log per cycle at most.</summary>
    public int MaxBatch { get; init; } = 1 << 20;
    public const int MaxRowsPerCycle = 100;

    private TailCheckpoint? _cp;
    private long _lines, _cycles;
    private int _quiet;

    public long Lines => Interlocked.Read(ref _lines);
    public long Cycles => Interlocked.Read(ref _cycles);

    public static string Topic(string chip) => "proxylog:" + chip;

    /// <summary>Whether somebody watches the log page now (any chip): the reader then looks every second instead of every ten.</summary>
    public bool Watched => ChipNames.Any(c => hub.Subscribers(Topic(c)) > 0);
    public static readonly string[] ChipNames = ["all", "errors", "certs", "config"];

    /// <summary>One cycle. Returns true when more waits in the file (the caller comes back at once, never in a tight loop).</summary>
    public bool Cycle()
    {
        _cycles++;
        // nothing new: one look at the length, no read. Every sixth quiet cycle the head is compared too (a rolled file that happens to be as long as the old offset is still found)
        if (_cp is not null && System.IO.File.Exists(File) && new FileInfo(File).Length == _cp.Offset && _cp.HeadLen > 0 && ++_quiet % 6 != 0) return false;
        _quiet = 0;
        var r = LogTail.Read(File, _cp, _cp is null ? StartBytes : null, _cp is null ? Math.Max(StartBytes, MaxBatch) : MaxBatch);
        var first = _cp is null;
        _cp = r.Checkpoint;
        if (r.Lines.Count == 0) return r.More;
        var now = clock.GetUtcNow();
        var fresh = new List<ProxyLogEntry>(Math.Min(r.Lines.Count, MaxRowsPerCycle));
        foreach (var line in r.Lines) { var e = book.Add(line, now); if (!first) fresh.Add(e); }
        Interlocked.Add(ref _lines, r.Lines.Count);
        if (!first) Publish(fresh.Count > MaxRowsPerCycle ? fresh.Skip(fresh.Count - MaxRowsPerCycle) : fresh);
        return r.More;
    }

    /// <summary>The new lines go to the topic of each chip that has a watcher: the line as one event of the live log, with its moment (the person's zone is the page's).</summary>
    private void Publish(IEnumerable<ProxyLogEntry> entries)
    {
        foreach (var chip in ChipNames)
        {
            var topic = Topic(chip);
            if (hub.Subscribers(topic) == 0) continue;
            ProxyLogParser.TryChip(chip, out var kind);
            foreach (var e in entries) if (ProxyLogParser.Matches(e.Kind, kind)) hub.PublishLog(topic, e.Text, e.At, e.Level);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(3), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            var more = false;
            var started = Stopwatch.GetTimestamp();
            try { more = Cycle(); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The proxy log reader failed"); }
            try { await Task.Delay(more ? TimeSpan.FromMilliseconds(200) : Watched ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
