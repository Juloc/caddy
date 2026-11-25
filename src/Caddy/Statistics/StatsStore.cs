using System.Text;
using Base.Data;
using Caddy.Protection;
using Npgsql;
using NpgsqlTypes;

namespace Caddy.Statistics;

public sealed record StatsSizes(long Level1, long Level2, long Level3, long Dictionary, int Level1Days)
{
    public long Total => Level1 + Level2 + Level3 + Dictionary;
}

/// <summary>
/// The writer and the maintenance of the three levels (ARCHITECTURE.md, section 6). One transaction per reader cycle: the rows of level 1 (one binary COPY), the sums of level 2,
/// the new dictionary entries and the reader's checkpoint, so a restart never counts a line twice or loses one. Level 1 is kept 7 days at most (fewer when the ceiling asks),
/// level 2 90 days, level 3 forever; a day of level 1 is dropped as a partition, which is no row work.
/// </summary>
public sealed class StatsStore(NpgsqlDataSource db, TimeProvider clock)
{
    public const int Level1Days = 7, Level2Days = 90, MaxDictionary = 50_000, TopCount = 20, Buckets = 12;
    public const short KindHost = 1, KindPath = 2, KindClient = 3, KindMethod = 4;
    private static readonly int[] Bounds = [5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000];

    public static int Bucket(int ms) { for (var i = 0; i < Bounds.Length; i++) if (ms <= Bounds[i]) return i; return Bounds.Length; }

    public static short UaClass(string ua)
    {
        if (ua.Length == 0) return 0;
        var l = ua.ToLowerInvariant();
        if (l.Contains("bot") || l.Contains("crawler") || l.Contains("spider") || l.Contains("slurp")) return 2;
        if (l.StartsWith("curl") || l.StartsWith("wget") || l.StartsWith("python") || l.StartsWith("go-http") || l.StartsWith("okhttp") || l.StartsWith("libwww") || l.StartsWith("httpie")) return 3;
        return l.Contains("mozilla/") ? (short)1 : (short)0;
    }

    // ---------- the dictionary: texts are stored once, a small cache keeps the busiest
    private readonly Dictionary<(short, string), int> _dict = [];

    private async Task ResolveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IEnumerable<(short Kind, string Value)> needed, CancellationToken ct)
    {
        var missing = needed.Where(n => !_dict.ContainsKey(n)).Distinct().ToList();
        if (missing.Count == 0) return;
        if (_dict.Count + missing.Count > MaxDictionary) _dict.Clear();
        await using var cmd = conn.Cmd(tx, "insert into stat_dict (kind, value) select * from unnest($1::smallint[], $2::text[]) on conflict (kind, value) do update set value = excluded.value returning kind, value, id",
            missing.Select(m => m.Kind).ToArray(), missing.Select(m => m.Value).ToArray());
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) _dict[(rd.GetInt16(0), rd.GetString(1))] = rd.GetInt32(2);
    }

    public void ForgetCache() => _dict.Clear();

    // ---------- hosts: only names of this app's data become rows, everything else is one "other" (a client chooses its Host header)
    public const string OtherHost = "other";
    private HashSet<string> _domains = []; private DateTimeOffset _domainsAt;

    private async Task<HashSet<string>> DomainsAsync(CancellationToken ct)
    {
        if (clock.GetUtcNow() - _domainsAt < TimeSpan.FromMinutes(1) && _domains.Count > 0) return _domains;
        _domains = [.. (await db.QueryAsync("select lower(name) from domains", r => r.GetString(0), ct))];
        _domainsAt = clock.GetUtcNow();
        return _domains;
    }

    private static bool Owned(string host, HashSet<string> domains)
    {
        if (domains.Contains(host)) return true;
        for (var dot = host.IndexOf('.'); dot >= 0; dot = host.IndexOf('.', dot + 1)) if (domains.Contains(host[(dot + 1)..])) return true;
        return false;
    }

    // ---------- partitions
    private static string PartitionName(DateOnly day) => "stat_request_" + day.ToString("yyyyMMdd");
    private readonly HashSet<DateOnly> _partitions = [];

    private async Task EnsurePartitionAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, DateOnly day, CancellationToken ct)
    {
        if (_partitions.Contains(day)) return;
        var from = day.ToString("yyyy-MM-dd") + " 00:00:00+00"; var to = day.AddDays(1).ToString("yyyy-MM-dd") + " 00:00:00+00";
        await conn.ExecAsync(tx, $"create table if not exists {PartitionName(day)} partition of stat_request for values from ('{from}') to ('{to}')", ct);   // the name and the bounds are made here from a date, never from input
        _partitions.Add(day);
    }

    private static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime);

    // ---------- the writer
    private sealed class Agg
    {
        public int Requests, Pages; public long Bytes; public readonly int[] S = new int[4]; public readonly int[] L = new int[Buckets];
    }

    private static readonly string UpsertSql = BuildUpsert("stat_hourly", "hour");
    internal static string BuildUpsert(string table, string keyColumn)
    {
        var cols = new[] { "requests", "page_views", "bytes", "s2", "s3", "s4", "s5" }.Concat(Enumerable.Range(0, Buckets).Select(i => "l" + i)).ToArray();
        var sb = new StringBuilder($"insert into {table} ({keyColumn}, host, {string.Join(", ", cols)}) values ($1, $2, {string.Join(", ", cols.Select((_, i) => "$" + (i + 3)))}) on conflict ({keyColumn}, host) do update set ");
        sb.Append(string.Join(", ", cols.Select(c => $"{c} = {table}.{c} + excluded.{c}")));
        return sb.ToString();
    }

    /// <summary>Writes one cycle: returns how many single requests went into level 1.</summary>
    public async Task<int> WriteAsync(IReadOnlyList<AccessEvent> events, TailCheckpoint checkpoint, bool level1, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var today = Today(now);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var rows = 0;
        if (events.Count > 0)
        {
            var domains = await DomainsAsync(ct);
            events = [.. events.Select(e => Owned(e.Host, domains) ? e : e with { Host = OtherHost })];
            await ResolveAsync(conn, tx, events.SelectMany(e => new (short, string)[] { (KindHost, e.Host), (KindPath, e.Path), (KindClient, e.Client), (KindMethod, e.Method) }), ct);
            var days = events.Select(e => Today(e.At)).Distinct().Where(d => level1 && d >= today.AddDays(-Level1Days + 1) && d <= today.AddDays(1)).ToList();
            foreach (var d in days) await EnsurePartitionAsync(conn, tx, d, ct);
            if (days.Count > 0)
            {
                var keep = days.ToHashSet();
                await using var copy = await conn.BeginBinaryImportAsync("copy stat_request (at, host, status, method, bytes, dur, path, client, uaclass, page) from stdin (format binary)", ct);
                foreach (var e in events.Where(e => keep.Contains(Today(e.At))))
                {
                    await copy.StartRowAsync(ct);
                    await copy.WriteAsync(e.At, NpgsqlDbType.TimestampTz, ct);
                    await copy.WriteAsync(_dict[(KindHost, e.Host)], NpgsqlDbType.Integer, ct);
                    await copy.WriteAsync((short)e.Status, NpgsqlDbType.Smallint, ct);
                    await copy.WriteAsync((short)_dict[(KindMethod, e.Method)], NpgsqlDbType.Smallint, ct);
                    await copy.WriteAsync(e.Bytes, NpgsqlDbType.Bigint, ct);
                    await copy.WriteAsync(e.DurationMs, NpgsqlDbType.Integer, ct);
                    await copy.WriteAsync(_dict[(KindPath, e.Path)], NpgsqlDbType.Integer, ct);
                    await copy.WriteAsync(_dict[(KindClient, e.Client)], NpgsqlDbType.Integer, ct);
                    await copy.WriteAsync(UaClass(e.UserAgent), NpgsqlDbType.Smallint, ct);
                    await copy.WriteAsync(e.IsPageView, NpgsqlDbType.Boolean, ct);
                    rows++;
                }
                await copy.CompleteAsync(ct);
            }
            // level 2: sums per host and hour, upserted in the same transaction
            var sums = new Dictionary<(DateTimeOffset Hour, int Host), Agg>();
            foreach (var e in events)
            {
                var hour = new DateTimeOffset(e.At.UtcDateTime.Year, e.At.UtcDateTime.Month, e.At.UtcDateTime.Day, e.At.UtcDateTime.Hour, 0, 0, TimeSpan.Zero);
                var key = (hour, _dict[(KindHost, e.Host)]);
                if (!sums.TryGetValue(key, out var a)) sums[key] = a = new Agg();
                a.Requests++; if (e.IsPageView) a.Pages++; a.Bytes += e.Bytes;
                if (e.Status is >= 200 and < 600) a.S[e.Status / 100 - 2]++;
                a.L[Bucket(e.DurationMs)]++;
            }
            foreach (var ((hour, host), a) in sums)
                await conn.ExecAsync(tx, UpsertSql, ct, [hour, host, a.Requests, a.Pages, a.Bytes, a.S[0], a.S[1], a.S[2], a.S[3], .. a.L.Cast<object>()]);
        }
        await conn.ExecAsync(tx, "insert into log_checkpoints (source, head_hash, head_len, byte_offset, updated_at) values ('access', $1, $2, $3, now()) on conflict (source) do update set head_hash = excluded.head_hash, head_len = excluded.head_len, byte_offset = excluded.byte_offset, updated_at = now()",
            ct, checkpoint.HeadHash, checkpoint.HeadLen, checkpoint.Offset);
        await tx.CommitAsync(ct);
        return rows;
    }

    // ---------- the maintenance (hourly size check, daily fold)
    public async Task<StatsSizes> SizesAsync(CancellationToken ct)
    {
        var l1 = await db.ScalarAsync<long>("select coalesce(sum(pg_total_relation_size(inhrelid)), 0)::bigint from pg_inherits where inhparent = 'stat_request'::regclass", ct);
        var days = await db.ScalarAsync<long>("select count(*) from pg_inherits where inhparent = 'stat_request'::regclass", ct);
        var l2 = await db.ScalarAsync<long>("select pg_total_relation_size('stat_hourly')", ct);
        var l3 = await db.ScalarAsync<long>("select pg_total_relation_size('stat_daily') + pg_total_relation_size('stat_daily_top')", ct);
        var d = await db.ScalarAsync<long>("select pg_total_relation_size('stat_dict')", ct);
        return new StatsSizes(l1, l2, l3, d, (int)days);
    }

    private async Task<List<(DateOnly Day, string Name)>> PartitionsAsync(CancellationToken ct) =>
        [.. (await db.QueryAsync("select inhrelid::regclass::text from pg_inherits where inhparent = 'stat_request'::regclass", r => r.GetString(0), ct))
            .Select(n => DateOnly.TryParseExact(n[^8..], "yyyyMMdd", out var d) ? (d, n) : default).Where(x => x.Item2 is not null).OrderBy(x => x.Item1)];

    /// <summary>Makes today's and tomorrow's partition; drops the days older than the window.</summary>
    public async Task<int> PartitionsMaintainAsync(CancellationToken ct)
    {
        var today = Today(clock.GetUtcNow());
        await using var conn = await db.OpenConnectionAsync(ct);
        foreach (var d in new[] { today, today.AddDays(1) }) await EnsurePartitionAsync(conn, null, d, ct);
        var dropped = 0;
        foreach (var (day, name) in await PartitionsAsync(ct))
            if (day < today.AddDays(-Level1Days + 1)) { await db.ExecAsync($"drop table if exists {name}", ct); _partitions.Remove(day); dropped++; }
        if (dropped > 0) await CleanDictionaryAsync(ct);
        return dropped;
    }

    /// <summary>
    /// The ceiling (setting <c>stats.maxMegabytes</c>). Level 1 may use 70 % of it; when over, the oldest days go until it is at 60 % (never today's day). Level 2 is folded into
    /// level 3 after 90 days, after 30 when all levels together are still over the ceiling ("condensed early"). Returns how many day partitions were dropped.
    /// </summary>
    public async Task<(int Dropped, bool CondensedEarly)> EnforceCeilingAsync(long ceilingBytes, bool foldDue, CancellationToken ct)
    {
        var sizes = await SizesAsync(ct); var dropped = 0;
        if (sizes.Level1 > ceilingBytes * 0.7)
        {
            var today = Today(clock.GetUtcNow());
            foreach (var (day, name) in await PartitionsAsync(ct))
            {
                if (sizes.Level1 <= ceilingBytes * 0.6 || day >= today) break;
                var size = await db.ScalarAsync<long>($"select pg_total_relation_size('{name}'::regclass)", ct);
                await db.ExecAsync($"drop table if exists {name}", ct); _partitions.Remove(day);
                sizes = sizes with { Level1 = sizes.Level1 - size }; dropped++;
            }
            if (dropped > 0) await CleanDictionaryAsync(ct);
        }
        var early = sizes.Total > ceilingBytes;
        if (early || foldDue) await FoldAsync(early ? 30 : Level2Days, ct);
        await db.ExecAsync("insert into stat_meta (key, value) values ('condensed_early', $1) on conflict (key) do update set value = excluded.value", ct, early ? "1" : "0");
        return (dropped, early);
    }

    /// <summary>Hour sums older than <paramref name="keepDays"/> become day sums (one insert-select and one delete in one transaction), and the top lists of finished days are made while their requests still exist.</summary>
    public async Task<int> FoldAsync(int keepDays, CancellationToken ct)
    {
        var today = Today(clock.GetUtcNow());
        await MakeTopListsAsync(today, ct);
        var cut = new DateTimeOffset(today.AddDays(-keepDays).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var cols = new[] { "requests", "page_views", "bytes", "s2", "s3", "s4", "s5" }.Concat(Enumerable.Range(0, Buckets).Select(i => "l" + i)).ToArray();
        var n = 0;
        await db.InTransactionAsync(async (conn, tx) =>
        {
            n = await conn.ExecAsync(tx, $"insert into stat_daily (day, host, {string.Join(", ", cols)}) select (hour at time zone 'UTC')::date, host, {string.Join(", ", cols.Select(c => $"sum({c})"))} from stat_hourly where hour < $1 group by 1, 2 " +
                $"on conflict (day, host) do update set {string.Join(", ", cols.Select(c => $"{c} = stat_daily.{c} + excluded.{c}"))}", ct, cut);
            await conn.ExecAsync(tx, "delete from stat_hourly where hour < $1", ct, cut);
        }, ct);
        // client addresses in the top lists are personal data: 90 days
        var purged = await db.ExecAsync("delete from stat_daily_top where kind = 3 and day < $1", ct, today.AddDays(-Level2Days));
        if (purged > 0) await CleanDictionaryAsync(ct);
        return n;
    }

    /// <summary>The 20 busiest paths, the 20 slowest requests and the 20 loudest clients of each finished day that level 1 still holds and that has no list yet.</summary>
    public async Task MakeTopListsAsync(DateOnly today, CancellationToken ct)
    {
        foreach (var (day, name) in await PartitionsAsync(ct))
        {
            if (day >= today || await db.ScalarAsync<bool>("select exists (select 1 from stat_daily_top where day = $1)", ct, day)) continue;
            await db.ExecAsync($"insert into stat_daily_top (day, kind, rank, key, requests, bytes, millis) select $1, 1, (row_number() over (order by c desc))::smallint, path, c::int, b, 0 from (select path, count(*) c, sum(bytes) b from {name} group by path order by c desc limit {TopCount}) t", ct, day);
            await db.ExecAsync($"insert into stat_daily_top (day, kind, rank, key, requests, bytes, millis) select $1, 2, (row_number() over (order by dur desc))::smallint, path, 1, bytes, dur from (select path, bytes, dur from {name} order by dur desc limit {TopCount}) t", ct, day);
            await db.ExecAsync($"insert into stat_daily_top (day, kind, rank, key, requests, bytes, millis) select $1, 3, (row_number() over (order by c desc))::smallint, client, c::int, b, 0 from (select client, count(*) c, sum(bytes) b from {name} group by client order by c desc limit {TopCount}) t", ct, day);
        }
    }

    /// <summary>Paths and client addresses that no row uses any more go (client addresses must not outlive their rows).</summary>
    public async Task CleanDictionaryAsync(CancellationToken ct)
    {
        await db.ExecAsync("delete from stat_dict d where d.kind in (2, 3) and not exists (select 1 from stat_request r where r.client = d.id or r.path = d.id) and not exists (select 1 from stat_daily_top t where t.key = d.id)", ct);
        ForgetCache();
    }

    public async Task SetMetaAsync(string key, string value, CancellationToken ct) =>
        await db.ExecAsync("insert into stat_meta (key, value) values ($1, $2) on conflict (key) do update set value = excluded.value", ct, key, value);
    public async Task<string?> MetaAsync(string key, CancellationToken ct) => await db.ScalarAsync<string>("select value from stat_meta where key = $1", ct, key);
}
