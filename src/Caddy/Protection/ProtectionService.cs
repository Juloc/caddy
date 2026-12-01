using System.Text.Json;
using Base.Core;
using Base.Data;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Caddy.Protection;

public sealed record SuggestionView(string Address, IReadOnlyList<RuleHit> Hits, string? Country = null);
public sealed record EventView(DateTimeOffset At, string Kind, string? Address, string? Host, string? Reason, string? Country = null);
public sealed record LimiterBlock(string Address, DateTimeOffset Until, string? Country = null);
public sealed record RuleActionView(string Rule, string Action, int BlockMinutes);
public sealed record ProtectionStatus(IReadOnlyList<RuleActionView> RuleActions, int ActiveBlocks, int LimitedToday, int LimiterBlocksToday, int ClientsLimitedToday, IReadOnlyList<EventView> Events, IReadOnlyList<SuggestionView> Suggestions, string? FileError, int Overflow, IReadOnlyList<LimiterBlock> LimiterBlocks, bool? GuardLive = null, int BlockedToday = 0);

/// <summary>
/// What the guard logged and what the access log shows (ARCHITECTURE.md, section 10): the events are stored (90 days), the counters of the last 15 minutes live in memory only,
/// the rating runs over them every 30 seconds. Each rule has its own action: "suggest" (its hits are only suggestions) or "block" (a hit of an enabled rule makes a block of the rule's own length).
/// </summary>
/// <summary>The refused requests of a span of days (the owner, 2026-11-29: Schutz gets a span like Statistik): the totals and one point per UTC day, the oldest first.</summary>
public sealed record ProtectionSpanView(string Period, int Blocked, int Limited, IReadOnlyList<ProtectionDay> Days);
public sealed record ProtectionDay(DateOnly Day, int Blocked, int Rate);

public sealed record ProtectionLiveView(ProtectionStatus Status, IReadOnlyList<BlockView> LastBlocks, int[] LimitedHours, int[] RateHours, int[] BlockedHours);

public sealed class ProtectionService(NpgsqlDataSource db, BlockService blocks, TimeProvider clock, ILogger<ProtectionService> log)
{
    /// <summary>At most this many automatic blocks are made in one run of the rating.</summary>
    public const int MaxNewPerRun = 20;
    public string EventFile { get; init; } = "/run/caddy/guard/events.json";
    /// <summary>Lines of the guard's event file that could not be stored (counted, never fatal).</summary>
    public long SkippedEvents { get; private set; }
    private readonly ClientCounters _counters = new();
    private readonly object _gate = new();
    private IReadOnlyList<SuggestionView> _suggestions = [];
    /// <summary>The suggestions of the last rating (memory only): the page of the suggestions reads them with its own services.</summary>
    public IReadOnlyList<SuggestionView> Suggestions => _suggestions;

    // ---------- the live view: kept in memory, rebuilt (a few queries) only when something changed, never per tick of a stream
    private ProtectionLiveView? _live; private volatile bool _liveDirty = true; private DateOnly _liveDay;
    private readonly SemaphoreSlim _liveGate = new(1, 1);
    /// <summary>Raised when the live view is marked dirty (events, blocks, suggestions): the live channel tells the overview to look again.</summary>
    public event Action? LiveChanged;

    public void MarkLiveDirty() { _liveDirty = true; LiveChanged?.Invoke(); }

    public async Task<ProtectionLiveView> LiveAsync(CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (_live is not null && !_liveDirty && day == _liveDay) return _live;
        await _liveGate.WaitAsync(ct);
        try
        {
            if (_live is not null && !_liveDirty && day == _liveDay) return _live;
            _liveDirty = false; _liveDay = day;
            var status = await StatusAsync(ct);
            var hours = new int[24];
            foreach (var (h, n) in await db.QueryAsync("select extract(hour from at)::int, count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked') group by 1", r => (r.GetInt32(0), r.GetInt32(1)), ct, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))) hours[h] = n;
            // the explained chart of the page: requests refused over the rate limit (429) and requests refused because the address is blocked (403: the block list and the limiter's own escalation), per hour
            var rate = new int[24]; var blocked = new int[24];
            foreach (var (h, isRate, n) in await db.QueryAsync("select extract(hour from at)::int, kind = 'rate_limit', count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked', 'list_block') group by 1, 2", r => (r.GetInt32(0), r.GetBoolean(1), r.GetInt32(2)), ct, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))) { if (isRate) rate[h] += n; else blocked[h] += n; }
            return _live = new ProtectionLiveView(status, await blocks.RecentActiveAsync(3, ct), hours, rate, blocked);
        }
        finally { _liveGate.Release(); }
    }

    private async Task<TailCheckpoint?> CheckpointAsync(string source, CancellationToken ct) =>
        await db.FirstAsync("select head_hash, head_len, byte_offset from log_checkpoints where source = $1", r => new TailCheckpoint(r.GetFieldValue<byte[]>(0), r.GetInt32(1), r.GetInt64(2)), ct, source);

    private Task SaveAsync(string source, TailCheckpoint c, CancellationToken ct) =>
        db.ExecAsync("insert into log_checkpoints (source, head_hash, head_len, byte_offset, updated_at) values ($1, $2, $3, $4, now()) on conflict (source) do update set head_hash = excluded.head_hash, head_len = excluded.head_len, byte_offset = excluded.byte_offset, updated_at = now()",
            ct, source, c.HeadHash, c.HeadLen, c.Offset);

    private TailCheckpoint? _eventsCp; private bool _eventsCpLoaded, _eventsCheckHead = true;   // the first run after a start compares the file's head too

    /// <summary>Reads what the guard module wrote since the last time and stores it as events. The file is emptied when it is read to its end and has grown large.</summary>
    public async Task<int> IngestEventsAsync(CancellationToken ct)
    {
        // the checkpoint is read once and then kept in memory; nothing new (the file's length is the checkpoint's) means no read and no database call,
        // so an idle proxy costs one look at a file length every 10 seconds
        if (!_eventsCpLoaded) { _eventsCp = await CheckpointAsync("guard-events", ct); _eventsCpLoaded = true; }
        var cp = _eventsCp;
        if (cp is not null && File.Exists(EventFile) && new FileInfo(EventFile).Length == cp.Offset && cp.HeadLen > 0 && !_eventsCheckHead) return 0;
        _eventsCheckHead = false;
        var total = 0;
        for (var round = 0; round < 3; round++)
        {
            var r = LogTail.Read(EventFile, cp);
            foreach (var line in r.Lines)
            {
                // one bad line is counted and skipped: it must never stop the others, and the checkpoint below moves in any case
                try
                {
                    using var doc = JsonDocument.Parse(line); var e = doc.RootElement;
                    var ip = AddressRules.Normalize(e.TryGetProperty("client_ip", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null);
                    var at = e.TryGetProperty("ts", out var t) && t.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(t.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when) ? when : clock.GetUtcNow();
                    string? S(string n) => e.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                    int? retry = e.TryGetProperty("retry_after", out var ra) && ra.ValueKind == JsonValueKind.Number && ra.TryGetInt32(out var rs) ? Math.Clamp(rs, 0, 31_536_000) : null;
                    await db.ExecAsync("insert into security_events (at, kind, address, host, endpoint, reason, retry_after) values ($1, $2, $3::inet, $4, $5, $6, $7)", ct, at, KindOf(S("kind"), S("reason")), ip?.ToString(), Clip(S("host"), 253), Clip(S("endpoint"), 300), Clip(S("reason"), 200), retry);
                    total++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { SkippedEvents++; }
            }
            if (cp is null || r.Lines.Count > 0 || r.Skipped > 0 || r.Gap || r.Checkpoint.Offset != cp.Offset || !r.Checkpoint.HeadHash.AsSpan().SequenceEqual(cp.HeadHash)) await SaveAsync("guard-events", r.Checkpoint, ct);
            cp = _eventsCp = r.Checkpoint;
            if (r.Lines.Count > 0) MarkLiveDirty();
            if (!r.More) break;
        }
        if (cp is { } done && File.Exists(EventFile) && new FileInfo(EventFile).Length is > 4 << 20 && new FileInfo(EventFile).Length == done.Offset)
        {
            try { File.WriteAllBytes(EventFile, []); await db.ExecAsync("delete from log_checkpoints where source = 'guard-events'", ct); _eventsCp = null; } catch (IOException) { }
        }
        return total;
    }

    /// <summary>The module says "blocked" both for its own escalation (a client that kept hitting the limit) and for a request answered from the block list; they are told apart by the reason.</summary>
    private static string KindOf(string? kind, string? reason)
    {
        kind ??= "?";
        if (kind == "blocked" && !(reason ?? "").StartsWith("temporarily blocked", StringComparison.Ordinal)) kind = "list_block";
        return kind.Length <= 30 ? kind : kind[..30];
    }

    private static string? Clip(string? s, int n) => s is null ? null : SafeText.Clean(s, n);

    /// <summary>
    /// Adds what the one reader of the access log read to the counters (memory only). The reader belongs to statistics (<c>AccessLogReader</c>): there is never a second reader
    /// of this file. No request body is in the log, and the cookie is already removed by the log's own filter.
    /// </summary>
    public void Count(IReadOnlyList<Caddy.Statistics.AccessEvent> events, IReadOnlyList<string>? scannerExtra)
    {
        lock (_gate)
        {
            _counters.ScannerExtra = scannerExtra;
            foreach (var e in events) _counters.Add(new LogEvent(e.At, e.Client, e.Host, e.RawPath, e.Status, e.UserAgent));
        }
    }

    /// <summary>The rating over the counters. Returns the hits of clients that are still active, not allow-listed, not trusted and not blocked; with the switch on it also makes the blocks.</summary>
    public async Task<IReadOnlyList<SuggestionView>> EvaluateAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // nobody active in the counters (an idle proxy): nothing to rate, so no database call (the scanner list is set by Count with every batch)
        bool anyone; lock (_gate) anyone = _counters.Snapshot(now).Any(w => ProtectionRules.IsActive(w, now));
        if (!anyone)
        {
            if (_suggestions.Count > 0) MarkLiveDirty();
            return _suggestions = [];
        }
        var s = await blocks.SettingsAsync(ct);
        IReadOnlyList<ClientWindow> windows;
        lock (_gate) { _counters.ScannerExtra = s.Rules.ScannerExtra; windows = _counters.Snapshot(now); }
        var (active, _) = await blocks.ListAsync(new PageRequest(1, null), ct);
        var blocked = active.Select(b => b.Address).ToHashSet();
        var trusted = (await blocks.TrustedAsync(ct)).Select(t => t.Address).ToHashSet();
        var ownerKeys = await blocks.OwnerKeysAsync(ct);
        var result = new List<SuggestionView>(); var made = 0;
        foreach (var w in windows.Where(w => ProtectionRules.IsActive(w, now)))
        {
            var ip = AddressRules.Normalize(w.Address ?? w.Client);   // for an IPv6 /64 the exact address last seen in it
            if (ip is null || blocked.Contains(ip.ToString()) || trusted.Contains(ip.ToString()) || AddressRules.InNetworks(ip, s.Allowlist) || s.TrustedProxies is { Count: > 0 } tp && AddressRules.InNetworks(ip, tp) || ownerKeys.Contains(AddressRules.PrefixKey(ip)) || !AddressRules.IsBlockable(ip)) continue;
            var hits = ProtectionRules.Evaluate(w, s.Rules, now);
            if (hits.Count == 0) continue;
            var blocking = hits.FirstOrDefault(h => s.ActionOf(h.Rule).Block);
            if (blocking is not null)   // a rule that blocks decides; the hit is made into a block, so the page lists it as a block, not as a suggestion
            {
                if (made < MaxNewPerRun && await blocks.AutoBlockAsync(blocking with { Client = ip.ToString() }, s.ActionOf(blocking.Rule).Minutes, ct, sync: false) is not null) { made++; log.LogInformation("Automatic block by rule {Rule}", blocking.Rule); }
                continue;
            }
            result.Add(new SuggestionView(ip.ToString(), hits, Caddy.Shield.CountryLookup.Of(ip)));
        }
        if (made > 0) await blocks.SyncFileAsync(ct);   // the file is written once per run, not once per block
        if (JsonSerializer.Serialize(result) != JsonSerializer.Serialize(_suggestions)) MarkLiveDirty();
        _suggestions = result;
        return result;
    }

    /// <summary>The spans the page offers besides today: the events are kept 90 days (<see cref="BlockService.CleanupAsync"/>), so no span is longer.</summary>
    public static readonly IReadOnlyDictionary<string, int> SpanDays = new Dictionary<string, int> { ["7d"] = 7, ["30d"] = 30, ["90d"] = 90 };

    /// <summary>Refused requests per UTC day over the last days (today included): over the rate limit (429), and blocked (403: the block list and the limiter's own escalation), counted like today's numbers.</summary>
    public async Task<ProtectionSpanView?> SpanAsync(string period, CancellationToken ct)
    {
        if (!SpanDays.TryGetValue(period, out var days)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = today.AddDays(1 - days);
        var rate = new int[days]; var blocked = new int[days];
        foreach (var (day, isRate, n) in await db.QueryAsync("select (at at time zone 'UTC')::date, kind = 'rate_limit', count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked', 'list_block') group by 1, 2",
            r => (r.GetFieldValue<DateOnly>(0), r.GetBoolean(1), r.GetInt32(2)), ct, new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)))
        {
            var i = day.DayNumber - first.DayNumber;
            if (i < 0 || i >= days) continue;   // an event stamped in the future (a wrong clock in the proxy) is not drawn
            if (isRate) rate[i] += n; else blocked[i] += n;
        }
        return new ProtectionSpanView(period, blocked.Sum(), rate.Sum(), [.. Enumerable.Range(0, days).Select(i => new ProtectionDay(first.AddDays(i), blocked[i], rate[i]))]);
    }

    public async Task<ProtectionStatus> StatusAsync(CancellationToken ct)
    {
        var s = await blocks.SettingsAsync(ct);
        var activeCount = (int)await blocks.ActiveTotalAsync(ct);
        var from = clock.GetUtcNow().UtcDateTime.Date;
        var counts = await db.FirstAsync("select count(*) filter (where kind = 'rate_limit')::int, count(*) filter (where kind = 'blocked')::int, count(distinct address)::int, count(*) filter (where kind in ('blocked', 'list_block'))::int from security_events where at >= $1", r => (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)).ToTuple(), ct, new DateTimeOffset(from, TimeSpan.Zero));
        var events = await db.QueryAsync("select at, kind, address::text, host, reason from security_events order by at desc limit 15", r => new EventView(r.Time(0), r.GetString(1), r.IsDBNull(2) ? null : Strip(r.GetString(2)), r.TextOrNull(3), r.TextOrNull(4), r.IsDBNull(2) ? null : Caddy.Shield.CountryLookup.Of(r.GetString(2))), ct);
        // the addresses the limiter itself blocks now: its own events say for how long (the guard's escalation lives in the proxy's memory and ends by itself or with a reload)
        var now = clock.GetUtcNow();
        var limiter = await db.QueryAsync("select address::text, max(at + make_interval(secs => retry_after)) from security_events where kind = 'blocked' and retry_after is not null and address is not null and at + make_interval(secs => retry_after) > $1 group by address order by 2 desc limit 50",
            r => new LimiterBlock(Strip(r.GetString(0)), r.Time(1), Caddy.Shield.CountryLookup.Of(r.GetString(0))), ct, now);
        return new ProtectionStatus([.. ProtectionSettings.RuleNames.Select(r => new RuleActionView(r, s.ActionOf(r).Block ? ProtectionSettings.ActBlock : ProtectionSettings.ActSuggest, s.ActionOf(r).Minutes))], activeCount, counts!.Item1, counts.Item2, counts.Item3, events, _suggestions, blocks.FileError, _counters.Overflow, limiter, null, counts.Item4);
    }

    private static string Strip(string inet) => inet.Contains('/') ? inet[..inet.IndexOf('/')] : inet;
}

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
