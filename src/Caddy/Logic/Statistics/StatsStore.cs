using System.Data.Common;
using System.Text;
using Base.Data;
using Caddy.Protection;
using DuckDB.NET.Data;
using Npgsql;

namespace Caddy.Statistics;

public sealed record StatsSizes(long Level1, long Level2, long Level3, long Dictionary, int Level1Days)
{
    public long Total => Level1 + Level2 + Level3 + Dictionary;
}

/// <summary>
/// The writer and the maintenance of the three levels, in one DuckDB file (ARCHITECTURE.md, section 6). One transaction per reader cycle: the rows of level 1 (the DuckDB appender),
/// the sums of level 2 and the reader's checkpoint, so a restart never counts a line twice or loses one. Level 1 is kept 7 days at most (fewer when the ceiling asks), level 2 90 days,
/// level 3 forever. There is one writer: every write goes through one gate and one connection (the reader; the maintenance is serialized behind it); queries open their own read connections,
/// which DuckDB serves from a snapshot while the writer works.
/// </summary>
public sealed class StatsStore : IDisposable
{
    public const int Level1Days = 7, Level2Days = 90, TopCount = 20, Buckets = 12;
    /// <summary>What a row of the sum tables takes in the file, measured (docs/STATE.md): used to tell level 1 from the rest, which a column store does not report per table.</summary>
    public const int SumRowBytes = 120;
    private static readonly int[] Bounds = [5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000];
    internal static readonly string[] SumColumns = ["requests", "page_views", "bytes", "s2", "s3", "s4", "s5", .. Enumerable.Range(0, Buckets).Select(i => "l" + i)];

    private readonly NpgsqlDataSource _db; private readonly TimeProvider _clock;
    private readonly string _connectionString, _file;
    private DuckDBConnection? _writer;   // the one writer; open only while there is work (see CloseIfIdle): with no connection DuckDB is not loaded into memory
    private DateTimeOffset _lastUse; private readonly object _schemaGate = new(); private volatile bool _schema;
    /// <summary>How long the write connection stays open after its last use (a backlog is a burst of cycles a second apart).</summary>
    public TimeSpan IdleAfter { get; init; } = TimeSpan.FromSeconds(45);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StatsStore(NpgsqlDataSource db, TimeProvider clock, string file)
    {
        _db = db; _clock = clock; _file = file; _owners = new OwnerAddresses(db, clock);
        if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        _connectionString = "Data Source=" + file;
    }

    /// <summary>A connection to the file. The settings are the instance's, set at every open: the library asks for 80 % of the memory and every core by default; a private proxy needs neither.</summary>
    private DuckDBConnection OpenConnection()
    {
        var c = new DuckDBConnection(_connectionString); c.Open();
        Exec(c, "set memory_limit = '" + MemoryLimit + "'"); Exec(c, "set threads = " + Threads);
        if (!_schema) lock (_schemaGate) { if (!_schema) { CreateSchema(c, _clock.GetUtcNow()); _schema = true; } }
        return c;
    }
    // a ceiling, not a reservation: DuckDB takes only what a cycle needs and the writer closes when idle. 64 MB was too tight: after a fold the upsert of
    // one cycle of 1000 lines needed more, failed every cycle, and the statistics stopped counting (found by dev/measure.sh); 256 MB has room for that.
    public string MemoryLimit { get; init; } = "256MB";
    public int Threads { get; init; } = 1;

    /// <summary>The write connection (call only inside the gate); opened when needed.</summary>
    private DuckDBConnection W { get { _lastUse = _clock.GetUtcNow(); return _writer ??= OpenConnection(); } }

    /// <summary>Closes the write connection after <see cref="IdleAfter"/> without use. With the last connection closed DuckDB lets go of its memory and its file.</summary>
    public async Task CloseIfIdleAsync(CancellationToken ct = default)
    {
        if (_writer is null) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_writer is not null && _clock.GetUtcNow() - _lastUse >= IdleAfter) { _writer.Dispose(); _writer = null; GiveMemoryBack(); }
        }
        finally { _gate.Release(); }
    }
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "malloc_trim")] private static extern int MallocTrim(nint pad);
    /// <summary>With the connection closed DuckDB's allocator has freed its memory, but glibc keeps the pages in its arenas: ask it to return them (Linux only; a failure is nothing).</summary>
    private static void GiveMemoryBack()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        if (OperatingSystem.IsLinux()) try { MallocTrim(0); } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }
    public bool IsOpen => _writer is not null;

    public string File => _file;
    public void Dispose() { _writer?.Dispose(); _gate.Dispose(); }

    private static string SumDefs => string.Join(", ", SumColumns.Select(c => c + " bigint not null default 0"));

    private static void CreateSchema(DuckDBConnection _writer, DateTimeOffset now)
    {
        // own: the request came from one of the owner's addresses when it was read (OwnTraffic); the sums and the top lists keep it apart, so "hide my requests" works on every level
        Exec(_writer, "create table if not exists requests (ts timestamp not null, host varchar not null, status smallint not null, method varchar not null, bytes bigint not null, dur integer not null, path varchar not null, client varchar not null, uaclass smallint not null, page boolean not null, own boolean default false, refused varchar default '')");
        Exec(_writer, $"create table if not exists hourly (hour timestamp not null, host varchar not null, own boolean not null default false, blocked boolean not null default false, {SumDefs}, primary key (hour, host, own, blocked))");
        Exec(_writer, $"create table if not exists daily (day date not null, host varchar not null, own boolean not null default false, blocked boolean not null default false, {SumDefs}, primary key (day, host, own, blocked))");
        // no_own: the list was made without the owner's requests (every finished day gets both lists); host: the host of a path or of a slow request ('' for clients and for lists made before the host was kept)
        Exec(_writer, "create table if not exists daily_top (day date not null, kind smallint not null, no_own boolean not null default false, no_blocked boolean not null default false, rank smallint not null, key varchar not null, host varchar not null default '', requests bigint not null, bytes bigint not null, millis integer not null, primary key (day, kind, no_own, no_blocked, rank))");
        Exec(_writer, "create table if not exists meta (key varchar primary key, value varchar not null)");
        Exec(_writer, "create table if not exists checkpoint (source varchar primary key, head_hash varchar not null, head_len integer not null, byte_offset bigint not null)");
        Upgrade(_writer, now);
        UpgradeBlocked(_writer, now);
    }

    /// <summary>
    /// The change of the file's shape of milestone 8, once, in one transaction (a column of a primary key cannot be added in place, so the sum tables are made again and filled from the old ones):
    /// requests get <c>own</c>; hourly and daily get <c>own</c> in their key; daily_top gets <c>host</c> and <c>no_own</c> in its key. What was counted before counts as "not own" (it was not told apart then; the
    /// meta key <c>own_since</c> says when the telling apart began), and an old top list counts for both lists (they cannot be told apart either). A file that has the shape already is left alone.
    /// </summary>
    private static void Upgrade(DuckDBConnection c, DateTimeOffset now)
    {
        if (Scalar<long>(c, "select count(*) from information_schema.columns where table_name = 'hourly' and column_name = 'own'") > 0) return;
        var cols = string.Join(", ", SumColumns);
        using var tx = c.BeginTransaction();
        var had = Scalar<long>(c, "select count(*) from hourly") + Scalar<long>(c, "select count(*) from daily") > 0;
        Exec(c, "alter table requests add column if not exists own boolean default false");
        foreach (var (table, key, type) in new[] { ("hourly", "hour", "timestamp"), ("daily", "day", "date") })
        {
            Exec(c, $"create table {table}_v2 ({key} {type} not null, host varchar not null, own boolean not null default false, {SumDefs}, primary key ({key}, host, own))");
            Exec(c, $"insert into {table}_v2 ({key}, host, own, {cols}) select {key}, host, false, {cols} from {table}");
            Exec(c, $"drop table {table}");
            Exec(c, $"alter table {table}_v2 rename to {table}");
        }
        Exec(c, "create table daily_top_v2 (day date not null, kind smallint not null, no_own boolean not null default false, rank smallint not null, key varchar not null, host varchar not null default '', requests bigint not null, bytes bigint not null, millis integer not null, primary key (day, kind, no_own, rank))");
        Exec(c, "insert into daily_top_v2 select day, kind, f.v, rank, key, '', requests, bytes, millis from daily_top, (values (false), (true)) f(v)");
        Exec(c, "drop table daily_top");
        Exec(c, "alter table daily_top_v2 rename to daily_top");
        if (had) Exec(c, "insert or replace into meta (key, value) values ('own_since', ?)", now.UtcDateTime.ToString("O"));
        tx.Commit();
    }

    /// <summary>
    /// The change of the file's shape of 1.0 (what was refused, and by which rule), once, in one transaction, after the one above: requests get <c>refused</c> (the marker of the proxy, '' for none); hourly and daily get
    /// <c>blocked</c> in their key (the sums of the requests that carry a marker are kept apart, like the owner's); daily_top gets <c>no_blocked</c> in its key. What was counted before counts as "not blocked" (nothing was marked then;
    /// the meta key <c>blocked_since</c> says when the telling apart began), and an old top list counts for both lists. A file that has the shape already is left alone.
    /// </summary>
    private static void UpgradeBlocked(DuckDBConnection c, DateTimeOffset now)
    {
        if (Scalar<long>(c, "select count(*) from information_schema.columns where table_name = 'hourly' and column_name = 'blocked'") > 0) return;
        var cols = string.Join(", ", SumColumns);
        using var tx = c.BeginTransaction();
        var had = Scalar<long>(c, "select count(*) from hourly") + Scalar<long>(c, "select count(*) from daily") > 0;
        Exec(c, "alter table requests add column if not exists refused varchar default ''");
        foreach (var (table, key, type) in new[] { ("hourly", "hour", "timestamp"), ("daily", "day", "date") })
        {
            Exec(c, $"create table {table}_v3 ({key} {type} not null, host varchar not null, own boolean not null default false, blocked boolean not null default false, {SumDefs}, primary key ({key}, host, own, blocked))");
            Exec(c, $"insert into {table}_v3 ({key}, host, own, blocked, {cols}) select {key}, host, own, false, {cols} from {table}");
            Exec(c, $"drop table {table}");
            Exec(c, $"alter table {table}_v3 rename to {table}");
        }
        Exec(c, "create table daily_top_v3 (day date not null, kind smallint not null, no_own boolean not null default false, no_blocked boolean not null default false, rank smallint not null, key varchar not null, host varchar not null default '', requests bigint not null, bytes bigint not null, millis integer not null, primary key (day, kind, no_own, no_blocked, rank))");
        Exec(c, "insert into daily_top_v3 select day, kind, no_own, f.v, rank, key, host, requests, bytes, millis from daily_top, (values (false), (true)) f(v)");
        Exec(c, "drop table daily_top");
        Exec(c, "alter table daily_top_v3 rename to daily_top");
        if (had) Exec(c, "insert or replace into meta (key, value) values ('blocked_since', ?)", now.UtcDateTime.ToString("O"));
        tx.Commit();
    }

    // ---------- plain helpers (DuckDB.NET answers synchronously)
    internal static int Exec(DuckDBConnection c, string sql, params object[] args)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.Add(new DuckDBParameter(a));
        return cmd.ExecuteNonQuery();
    }

    internal static List<T> Query<T>(DuckDBConnection c, string sql, Func<DbDataReader, T> map, params object[] args)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.Add(new DuckDBParameter(a));
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    internal static T? Scalar<T>(DuckDBConnection c, string sql, params object[] args)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.Add(new DuckDBParameter(a));
        var o = cmd.ExecuteScalar();
        if (o is null or DBNull) return default;
        if (o is System.Numerics.BigInteger big) o = (long)big;   // sum() of integers is a 128-bit number
        return (T)Convert.ChangeType(o, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs a read on a connection of its own, off the caller's thread.</summary>
    public Task<T> ReadAsync<T>(Func<DuckDBConnection, T> read) => Task.Run(() =>
    {
        using var c = OpenConnection(); return read(c);
    });

    internal static DateTime Ts(DateTimeOffset t) => DateTime.SpecifyKind(t.UtcDateTime, DateTimeKind.Unspecified);
    internal static DateTimeOffset At(object o) => o switch { DateTime d => new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)), DateOnly d => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), DateTimeOffset d => d, _ => throw new InvalidCastException(o.GetType().Name) };
    internal static DateTime DayStart(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    public static int Bucket(int ms) { for (var i = 0; i < Bounds.Length; i++) if (ms <= Bounds[i]) return i; return Bounds.Length; }

    public static short UaClass(string ua)
    {
        if (ua.Length == 0) return 0;
        var l = ua.ToLowerInvariant();
        if (l.Contains("bot") || l.Contains("crawler") || l.Contains("spider") || l.Contains("slurp")) return 2;
        if (l.StartsWith("curl") || l.StartsWith("wget") || l.StartsWith("python") || l.StartsWith("go-http") || l.StartsWith("okhttp") || l.StartsWith("libwww") || l.StartsWith("httpie")) return 3;
        return l.Contains("mozilla/") ? (short)1 : (short)0;
    }

    // ---------- hosts: only the real hosts of this app's routes become rows, everything else is one "other" (a client chooses its Host header)
    public const string OtherHost = "other";
    private OwnedHosts _owned = new([], []); private DateTimeOffset _ownedAt;

    /// <summary>The hosts of the routes (label and domain), written out; a wildcard route ("*" or "*.os") owns exactly one more label in front of its rest. Anything else is "other": a made-up host under an owned domain is not a row.</summary>
    internal sealed class OwnedHosts(HashSet<string> exact, HashSet<string> wildRests)
    {
        public int Count => exact.Count + wildRests.Count;
        public bool Has(string host)
        {
            if (exact.Contains(host)) return true;
            var dot = host.IndexOf('.');
            return dot > 0 && wildRests.Contains(host[(dot + 1)..]);
        }
        public static OwnedHosts Of(IEnumerable<(string Label, string Domain)> routes)
        {
            HashSet<string> exact = [], wild = [];
            foreach (var (label, domain) in routes)
            {
                if (label.Length == 0) exact.Add(domain);
                else if (label == "*") wild.Add(domain);
                else if (label.StartsWith("*.", StringComparison.Ordinal)) wild.Add(label[2..] + "." + domain);
                else exact.Add(label + "." + domain);
            }
            return new OwnedHosts(exact, wild);
        }
    }

    private async Task<OwnedHosts> DomainsAsync(CancellationToken ct)
    {
        if (_clock.GetUtcNow() - _ownedAt < TimeSpan.FromMinutes(1) && _owned.Count > 0) return _owned;
        _owned = OwnedHosts.Of(await _db.QueryAsync("select lower(r.label), lower(d.name) from routes r join domains d on d.id = r.domain_id", r => (r.GetString(0), r.GetString(1)), ct));
        _ownedAt = _clock.GetUtcNow();
        return _owned;
    }

    // ---------- own traffic: which clients are the owner's (the addresses an administrator was seen at, the DDNS addresses, and the addresses of signed-in devices)
    private readonly OwnerAddresses _owners;
    private HashSet<string> _ownKeys = []; private DateTimeOffset _ownAt;

    /// <summary>The keys (IPv4 as it is, IPv6 as its /64) of the owner's addresses: the protection's own addresses (<see cref="OwnerAddresses"/>) and the addresses the live sessions were made at. Kept for a minute.</summary>
    internal async Task<HashSet<string>> OwnKeysAsync(CancellationToken ct)
    {
        if (_clock.GetUtcNow() - _ownAt < TimeSpan.FromMinutes(1)) return _ownKeys;
        var keys = await _owners.KeysAsync(ct);
        foreach (var ip in await _db.QueryAsync("select ip from sessions where ip is not null", r => r.GetString(0), ct))
            if (AddressRules.Normalize(ip) is { } a) keys.Add(AddressRules.PrefixKey(a));
        _ownKeys = keys; _ownAt = _clock.GetUtcNow();
        return keys;
    }

    /// <summary>Marks the events that come from the owner's addresses (<see cref="AccessEvent.Own"/>); the reader calls it before it writes and feeds the live ring. A failure to ask the database marks nothing.</summary>
    public async Task<List<AccessEvent>> ClassifyAsync(List<AccessEvent> events, CancellationToken ct)
    {
        if (events.Count == 0) return events;
        HashSet<string> keys;
        try { keys = await OwnKeysAsync(ct); } catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { return events; }
        if (keys.Count == 0) return events;
        for (var i = 0; i < events.Count; i++)
            if (!events[i].Own && System.Net.IPAddress.TryParse(events[i].Client, out var ip) && keys.Contains(AddressRules.PrefixKey(ip))) events[i] = events[i] with { Own = true };
        return events;
    }

    /// <summary>The host as the file keeps it: a host of one of the routes, or "other" (by the routes the last write knew).</summary>
    public string HostFor(string host) => _owned.Has(host) ? host : OtherHost;

    private static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime);

    // ---------- the checkpoint (in the same file, so it moves with the rows)
    public async Task<TailCheckpoint?> CheckpointAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return Query(W, "select head_hash, head_len, byte_offset from checkpoint where source = 'access'", r => new TailCheckpoint(Convert.FromHexString(r.GetString(0)), r.GetInt32(1), r.GetInt64(2))).FirstOrDefault();
        }
        finally { _gate.Release(); }
    }

    private static void PutCheckpoint(DuckDBConnection c, TailCheckpoint cp) =>
        Exec(c, "insert or replace into checkpoint (source, head_hash, head_len, byte_offset) values ('access', ?, ?, ?)", Convert.ToHexString(cp.HeadHash), cp.HeadLen, cp.Offset);

    /// <summary>Statistics are off: the position still moves, so switching them on later does not read the past.</summary>
    public async Task SaveCheckpointAsync(TailCheckpoint cp, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { PutCheckpoint(W, cp); } finally { _gate.Release(); }
    }

    // ---------- the writer
    private sealed class Agg { public long Requests, Pages, Bytes; public readonly long[] S = new long[4]; public readonly long[] L = new long[Buckets]; }

    internal static string BuildUpsert(string table, string keyColumn)
    {
        var sb = new StringBuilder($"insert into {table} ({keyColumn}, host, own, blocked, {string.Join(", ", SumColumns)}) values (?, ?, ?, ?, {string.Join(", ", SumColumns.Select(_ => "?"))}) on conflict ({keyColumn}, host, own, blocked) do update set ");
        sb.Append(string.Join(", ", SumColumns.Select(c => $"{c} = {table}.{c} + excluded.{c}")));
        return sb.ToString();
    }
    private static readonly string UpsertSql = BuildUpsert("hourly", "hour");

    /// <summary>Writes one cycle in one transaction: returns how many single requests went into level 1.</summary>
    public async Task<int> WriteAsync(IReadOnlyList<AccessEvent> events, TailCheckpoint checkpoint, bool level1, CancellationToken ct)
    {
        var now = _clock.GetUtcNow(); var today = Today(now);
        var domains = events.Count > 0 ? await DomainsAsync(ct) : new OwnedHosts([], []);
        await _gate.WaitAsync(ct);
        try
        {
            var rows = 0;
            using var tx = W.BeginTransaction();
            if (events.Count > 0)
            {
                events = [.. events.Select(e => domains.Has(e.Host) ? e : e with { Host = OtherHost })];
                if (level1)
                {
                    var from = today.AddDays(-Level1Days + 1); var to = today.AddDays(1);
                    using var app = W.CreateAppender("requests");
                    foreach (var e in events)
                    {
                        var d = Today(e.At);
                        if (d < from || d > to) continue;
                        var row = app.CreateRow();
                        row.AppendValue(Ts(e.At)).AppendValue(e.Host).AppendValue((short)e.Status).AppendValue(e.Method).AppendValue(e.Bytes).AppendValue(e.DurationMs)
                           .AppendValue(e.Path).AppendValue(e.Client).AppendValue(UaClass(e.UserAgent)).AppendValue(e.IsPageView).AppendValue(e.Own).AppendValue(e.Refused ?? "").EndRow();
                        rows++;
                    }
                    app.Close();
                }
                // level 2: sums per host and hour (and per own / not own), upserted in the same transaction
                var sums = new Dictionary<(DateTime Hour, string Host, bool Own, bool Blocked), Agg>();
                foreach (var e in events)
                {
                    var u = e.At.UtcDateTime; var hour = new DateTime(u.Year, u.Month, u.Day, u.Hour, 0, 0, DateTimeKind.Unspecified);
                    if (!sums.TryGetValue((hour, e.Host, e.Own, e.Refused is not null), out var a)) sums[(hour, e.Host, e.Own, e.Refused is not null)] = a = new Agg();
                    a.Requests++; if (e.IsPageView) a.Pages++; a.Bytes += e.Bytes;
                    if (e.Status is >= 200 and < 600) a.S[e.Status / 100 - 2]++;
                    a.L[Bucket(e.DurationMs)]++;
                }
                foreach (var ((hour, host, own, blocked), a) in sums)
                    Exec(W, UpsertSql, [hour, host, own, blocked, a.Requests, a.Pages, a.Bytes, a.S[0], a.S[1], a.S[2], a.S[3], .. a.L.Cast<object>()]);
            }
            PutCheckpoint(W, checkpoint);
            tx.Commit();
            return rows;
        }
        catch (DuckDBException)
        {
            // a failed write leaves the connection with whatever it held: close it, so the next cycle starts clean and the memory goes back
            _writer?.Dispose(); _writer = null; GiveMemoryBack();
            throw;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Today's hour sums per host, to start the in-memory counters of the live streams from the file.</summary>
    public Task<List<(DateTimeOffset Hour, string Host, long[] Values)>> HourlyFromAsync(DateOnly day, CancellationToken ct = default) => ReadAsync(c =>
        Query(c, $"select hour, host, {string.Join(", ", SumColumns.Select(x => $"sum({x})::bigint"))} from hourly where hour >= ? group by hour, host", r => (At(r.GetValue(0)), r.GetString(1), Enumerable.Range(2, SumColumns.Length).Select(i => Convert.ToInt64(r.GetValue(i))).ToArray()), DayStart(day)));

    // ---------- the maintenance (hourly size check, daily fold)
    public async Task<StatsSizes> SizesAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return SizesCore(); } finally { _gate.Release(); }
    }

    private StatsSizes SizesCore() => SizesOn(W);

    /// <summary>The sizes for a page (Einstellungen, the reader line): on the write connection when it is open anyway, else on a short connection of its own,
    /// so looking at the numbers does not keep the writer (and DuckDB's memory) open for another <see cref="IdleAfter"/>.</summary>
    public async Task<StatsSizes> SizesForViewAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_writer is not null) return SizesOn(_writer);
            StatsSizes sizes;
            using (var c = OpenConnection()) sizes = SizesOn(c);
            if (OperatingSystem.IsLinux()) try { MallocTrim(0); } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            return sizes;
        }
        finally { _gate.Release(); }
    }

    private StatsSizes SizesOn(DuckDBConnection c)
    {
        // the file's blocks plus what still waits in the write-ahead log (it is folded into the file at 16 MB or at a checkpoint)
        var used = Scalar<long>(c, "select used_blocks * block_size from pragma_database_size()") + (System.IO.File.Exists(_file + ".wal") ? new FileInfo(_file + ".wal").Length : 0);
        var l2 = Scalar<long>(c, "select count(*) from hourly") * SumRowBytes;
        var l3 = (Scalar<long>(c, "select count(*) from daily") + Scalar<long>(c, "select count(*) from daily_top")) * SumRowBytes;
        var days = Scalar<int>(c, "select count(distinct cast(ts as date)) from requests");
        return new StatsSizes(Math.Max(0, used - l2 - l3), l2, l3, 0, days);
    }

    /// <summary>Drops the days of level 1 that are older than the window (a whole day is one range of the time-ordered rows: whole row groups go, then the file's blocks are freed). Returns how many days went.</summary>
    public async Task<int> DropOldDaysAsync(CancellationToken ct)
    {
        var cut = DayStart(Today(_clock.GetUtcNow()).AddDays(-Level1Days + 1));
        await _gate.WaitAsync(ct);
        try
        {
            var days = Scalar<int>(W, "select count(distinct cast(ts as date)) from requests where ts < ?", cut);
            if (days > 0) { Exec(W, "delete from requests where ts < ?", cut); Exec(W, "checkpoint"); }
            return days;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The ceiling (setting <c>stats.maxMegabytes</c>). Level 1 may use 70 % of it; when over, the oldest days go until it is at 60 % (never today's day). Level 2 is folded into
    /// level 3 after 90 days, after 30 when all levels together are still over the ceiling ("condensed early"). Returns how many days of level 1 were dropped.
    /// </summary>
    public async Task<(int Dropped, bool CondensedEarly)> EnforceCeilingAsync(long ceilingBytes, bool foldDue, CancellationToken ct)
    {
        var sizes = await SizesAsync(ct); var dropped = 0;
        if (sizes.Level1 > ceilingBytes * 0.7)
        {
            await _gate.WaitAsync(ct);
            try
            {
                var today = DayStart(Today(_clock.GetUtcNow()));
                var perDay = Query(W, "select cast(ts as date), count(*) from requests where ts < ? group by 1 order by 1", r => (Day: At(r.GetValue(0)).UtcDateTime, Rows: r.GetInt64(1)), today);
                var total = Scalar<long>(W, "select count(*) from requests");
                var level1 = (double)sizes.Level1;
                foreach (var (day, rows) in perDay)
                {
                    if (level1 <= ceilingBytes * 0.6) break;
                    Exec(W, "delete from requests where ts >= ? and ts < ?", day, day.AddDays(1));
                    level1 -= sizes.Level1 * (rows / (double)Math.Max(1, total)); dropped++;   // the day's share of the rows is its share of the bytes
                }
                if (dropped > 0) { Exec(W, "checkpoint"); sizes = SizesCore(); }
            }
            finally { _gate.Release(); }
        }
        var early = sizes.Total > ceilingBytes;
        if (early || foldDue) await FoldAsync(early ? 30 : Level2Days, ct);
        await SetMetaAsync("condensed_early", early ? "1" : "0", ct);
        return (dropped, early);
    }

    /// <summary>Hour sums older than <paramref name="keepDays"/> become day sums (one insert-select and one delete in one transaction), and the top lists of finished days are made while their requests still exist.</summary>
    public async Task<int> FoldAsync(int keepDays, CancellationToken ct)
    {
        var today = Today(_clock.GetUtcNow());
        await MakeTopListsAsync(today, ct);
        var cut = DayStart(today.AddDays(-keepDays));
        await _gate.WaitAsync(ct);
        try
        {
            int n;
            using (var tx = W.BeginTransaction())
            {
                n = Exec(W, $"insert into daily (day, host, own, blocked, {string.Join(", ", SumColumns)}) select cast(date_trunc('day', hour) as date), host, own, blocked, {string.Join(", ", SumColumns.Select(c => $"sum({c})::bigint"))} from hourly where hour < ? group by 1, 2, 3, 4 " +
                    $"on conflict (day, host, own, blocked) do update set {string.Join(", ", SumColumns.Select(c => $"{c} = daily.{c} + excluded.{c}"))}", cut);
                Exec(W, "delete from hourly where hour < ?", cut);
                tx.Commit();
            }
            // client addresses in the top lists are personal data: 90 days
            Exec(W, "delete from daily_top where kind = 3 and day < cast(? as date)", DayStart(today.AddDays(-Level2Days)));
            return n;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The 20 busiest paths (with their host), the 20 slowest requests and the 20 loudest clients of each finished day that level 1 still holds and that has no list yet: twice, once over every request and once
    /// without the owner's (<c>no_own</c>), so the page can leave the owner out after level 1 is gone.
    /// </summary>
    public async Task MakeTopListsAsync(DateOnly today, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var days = Query(W, "select distinct cast(ts as date) from requests where ts < ? order by 1", r => At(r.GetValue(0)).UtcDateTime, DayStart(today));
            foreach (var day in days)
            {
                if (Scalar<long>(W, "select count(*) from daily_top where day = cast(? as date)", day) > 0) continue;
                using var tx = W.BeginTransaction();
                var lo = day; var hi = day.AddDays(1);
                // four lists a day: with everything, without the owner's requests, without the blocked ones, without both (the page can leave out either after level 1 is gone)
                foreach (var (noOwn, noBlocked) in new[] { (false, false), (true, false), (false, true), (true, true) })
                {
                    var f = (noOwn ? " and not coalesce(own, false)" : "") + (noBlocked ? " and coalesce(refused, '') = ''" : "");
                    Exec(W, $"insert into daily_top select cast(? as date), 1, ?, ?, (row_number() over (order by c desc, host, path))::smallint, path, host, c, b, 0 from (select host, path, count(*)::bigint c, sum(bytes)::bigint b from requests where ts >= ? and ts < ?{f} group by host, path order by c desc, host, path limit {TopCount}) t", day, noOwn, noBlocked, lo, hi);
                    Exec(W, $"insert into daily_top select cast(? as date), 2, ?, ?, (row_number() over (order by dur desc, host, path))::smallint, path, host, 1, bytes, dur from (select host, path, bytes, dur from requests where ts >= ? and ts < ?{f} order by dur desc, host, path limit {TopCount}) t", day, noOwn, noBlocked, lo, hi);
                    Exec(W, $"insert into daily_top select cast(? as date), 3, ?, ?, (row_number() over (order by c desc, client))::smallint, client, '', c, b, 0 from (select client, count(*)::bigint c, sum(bytes)::bigint b from requests where ts >= ? and ts < ?{f} group by client order by c desc, client limit {TopCount}) t", day, noOwn, noBlocked, lo, hi);
                }
                tx.Commit();
            }
        }
        finally { _gate.Release(); }
    }

    public async Task SetMetaAsync(string key, string value, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { Exec(W, "insert or replace into meta (key, value) values (?, ?)", key, value); } finally { _gate.Release(); }
    }

    /// <summary>Runs <paramref name="body"/> in one transaction on the writer (the one-time move from PostgreSQL).</summary>
    internal async Task InTransactionAsync(Func<DuckDBConnection, Task> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { using var tx = W.BeginTransaction(); await body(W); tx.Commit(); } finally { _gate.Release(); }
    }

    public Task<string?> MetaAsync(string key, CancellationToken ct) => ReadAsync(c => Scalar<string>(c, "select value from meta where key = ?", key));
}
