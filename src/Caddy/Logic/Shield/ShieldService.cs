using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Shield;

/// <summary>
/// Where a country is looked up: the table of the moment (replaced as a whole), as a static so every answer that shows an address can add the field without a new dependency.
/// The table is loaded on demand and dropped after a while without use (ARCHITECTURE.md, section 12): a lookup on an empty table asks the loader to read the file and answers
/// "no country" this time; the next answer has it.
/// </summary>
public static class CountryLookup
{
    private static volatile CountryTable _table = CountryTable.Empty;
    private static long _lastUse, _lastKick;
    private static int _loading;
    /// <summary>Set by <see cref="ShieldService"/>: reads the file in the data folder into <see cref="Table"/>.</summary>
    public static Func<Task>? Loader { get; set; }
    /// <summary>The clock of the idle drop (CODE-05); the host's TimeProvider by default.</summary>
    public static TimeProvider Clock { get; set; } = TimeProvider.System;
    public static CountryTable Table { get => _table; set { _table = value; Interlocked.Exchange(ref _lastUse, Clock.GetUtcNow().Ticks); } }
    public static string? Of(IPAddress? ip)
    {
        if (ip is null) return null;
        Interlocked.Exchange(ref _lastUse, Clock.GetUtcNow().Ticks);
        var t = _table;
        if (t.IsEmpty) { Kick(); return null; }
        return t.Lookup(ip);
    }
    private static void Kick()
    {
        var now = Clock.GetUtcNow().Ticks;
        if (Loader is not { } load || now - Interlocked.Read(ref _lastKick) < TimeSpan.FromSeconds(30).Ticks || Interlocked.CompareExchange(ref _loading, 1, 0) != 0) return;
        Interlocked.Exchange(ref _lastKick, now);
        _ = Task.Run(async () => { try { await load(); } catch (Exception) { /* a page without flags is the cost */ } finally { Volatile.Write(ref _loading, 0); } });
    }
    /// <summary>Forgets the table when it was last used longer ago than <paramref name="idle"/>. True when it was dropped.</summary>
    public static bool DropIfIdle(TimeSpan idle, DateTimeOffset now)
    {
        if (_table.IsEmpty || now.UtcTicks - Interlocked.Read(ref _lastUse) < idle.Ticks) return false;
        _table = CountryTable.Empty; return true;
    }
    /// <summary>The code of an address as text (an IPv6 /64 "key" or a "/32" suffix is cut off first); null when it is no address or has no country.</summary>
    public static string? Of(string? address)
    {
        if (string.IsNullOrEmpty(address)) return null;
        var cut = address.IndexOf('/'); if (cut >= 0) address = address[..cut];
        return IPAddress.TryParse(address, out var ip) ? Of(ip) : null;
    }
}

/// <summary>The choice the owner made (settings) or the live revision carries; the only input besides the stored data.</summary>
public sealed record ShieldChoice(IReadOnlyList<string> Lists, string Mode, IReadOnlyList<string> Codes, IReadOnlyList<string> Allowlist, IReadOnlyList<string> TrustedProxies);

public sealed record ShieldSource(string Id, string Name, string[] Urls, string Setting, string Home);

public sealed record ShieldListView(string Id, string Name, bool Enabled, string State, string? Error, int Count, int Skipped, DateTimeOffset? FetchedAt, DateTimeOffset? ChangedAt, string? Note, string Home, bool Live);
public sealed record ShieldCountryView(string Mode, IReadOnlyList<string> Countries, IReadOnlyList<string> Continents, int Ranges, int MaxRanges, bool DataReady, string State, string? Error, string? Version, int Rows, DateTimeOffset? FetchedAt, bool Live);
public sealed record CatalogEntry(string Code, string Continent);
public sealed record ShieldStatus(IReadOnlyList<ShieldListView> Lists, ShieldCountryView Country, IReadOnlyList<CatalogEntry> Catalog, IReadOnlyList<string> Continents, bool DevFixtures);

/// <summary>
/// The lists and the country data (ARCHITECTURE.md, section 12): fetching them under the outbound rules, keeping the last good one, and turning the choice and the data into the
/// <see cref="Shield"/> the builder takes. The stored lists are rows of <c>shield_lists</c>, the country file is in the data folder and the parsed table in memory.
/// </summary>
public sealed class ShieldService(NpgsqlDataSource db, SettingsStore settings, OwnerAddresses owners, ShieldFetcher fetcher, IRevisionStore revisions, TimeProvider clock, IConfiguration configuration, ILogger<ShieldService> log)
{
    public const string DropKey = "shield.drop.enabled", FireholKey = "shield.firehol.enabled", CountryMode = "shield.country.mode", CountryCodes = "shield.country.codes", CountryContinents = "shield.country.continents";
    public const string DbIp = "dbip";
    public static readonly ShieldSource[] Sources =
    [
        new("drop", "Spamhaus DROP", ["https://www.spamhaus.org/drop/drop_v4.json", "https://www.spamhaus.org/drop/drop_v6.json"], DropKey, "https://www.spamhaus.org/drop/"),
        new("firehol", "FireHOL Level 1", ["https://iplists.firehol.org/files/firehol_level1.netset"], FireholKey, "https://iplists.firehol.org/"),
    ];

    public static readonly TimeSpan ListsEvery = TimeSpan.FromHours(23), MinInterval = TimeSpan.FromHours(1), ListTimeout = TimeSpan.FromSeconds(60), CountryTimeout = TimeSpan.FromMinutes(5);
    public const int MaxListBytes = 2 << 20, MaxCountryGz = 40 << 20;
    public const long MaxCountryText = 256L << 20;

    public string DataDir { get; init; } = Path.Combine(configuration["BASE_DATA"] ?? "data", "shield");
    private string CountryFile => Path.Combine(DataDir, "dbip-country-lite.csv.gz");
    public bool DevFixtures => fetcher.UsesFixtures;

    // ---------- the choice

    private static string Str(IReadOnlyDictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? v.Trim('"') : "";
    private static string[] List(IReadOnlyDictionary<string, string> s, string key) { try { return s.TryGetValue(key, out var v) ? JsonSerializer.Deserialize<string[]>(v) ?? [] : []; } catch (JsonException) { return []; } }
    private static bool On(IReadOnlyDictionary<string, string> s, string key) => !s.TryGetValue(key, out var v) || v == "true";

    public static ShieldChoice ChoiceFrom(IReadOnlyDictionary<string, string> s)
    {
        var asked = Str(s, CountryMode); var mode = asked is Shield.Block or Shield.Allow ? asked : Shield.Off;
        var codes = Continents.Expand(List(s, CountryCodes), List(s, CountryContinents).Where(Continents.IsContinent));
        return new ShieldChoice([.. Sources.Where(x => On(s, x.Setting)).Select(x => x.Id)], mode, codes,
            AddressRules.CanonicalList(List(s, ProtectionSettings.Allow)), AddressRules.CanonicalList(List(s, ProtectionSettings.GuardTrusted)));
    }

    /// <summary>The choice a live revision carries (its own settings snapshot).</summary>
    public static ShieldChoice ChoiceOf(ProxySettings s) => new(s.Shield?.Lists ?? [], s.Shield?.CountryMode ?? Shield.Off, s.Shield?.CountryCodes ?? [], s.GuardAllowlist ?? [], s.GuardTrustedProxy ?? []);

    // ---------- fetching the lists

    internal sealed record Row(string Source, string Networks, int Count, int Skipped, string? Note, string? Version, string? Digest, DateTimeOffset? FetchedAt, DateTimeOffset? ChangedAt, DateTimeOffset? AttemptedAt, string State, string? Error);
    private const string RowColumns = "source, ''::text, network_count, skipped, note, version, digest, fetched_at, changed_at, attempted_at, state, error";
    private static Row ReadRow(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.TextOrNull(4), r.TextOrNull(5), r.TextOrNull(6),
        r.IsDBNull(7) ? null : r.Time(7), r.IsDBNull(8) ? null : r.Time(8), r.IsDBNull(9) ? null : r.Time(9), r.GetString(10), r.TextOrNull(11));

    private Task<Row?> RowAsync(string source, CancellationToken ct) => db.FirstAsync($"select {RowColumns} from shield_lists where source = $1", ReadRow, ct, source);

    private Task AttemptFailedAsync(string source, string code, CancellationToken ct) =>
        db.ExecAsync("insert into shield_lists (source, state, error, attempted_at) values ($1, 'error', $2, $3) on conflict (source) do update set error = excluded.error, attempted_at = excluded.attempted_at", ct, source, code, clock.GetUtcNow());   // the state of a row with a good list stays "ok"

    /// <summary>
    /// Fetches the enabled lists that are due (a day after the last try; an hour after a failed one; with <paramref name="force"/> after an hour, and without waiting when fixtures are used).
    /// Returns the sources whose networks changed. A failed fetch keeps the last good list.
    /// </summary>
    public async Task<IReadOnlyList<string>> RefreshListsAsync(bool force, CancellationToken ct)
    {
        var stored = await settings.GetInstanceAsync(ct);
        var changed = new List<string>(); var now = clock.GetUtcNow();
        foreach (var source in Sources.Where(x => On(stored, x.Setting)))
        {
            var row = await RowAsync(source.Id, ct);
            var gap = force ? (fetcher.UsesFixtures ? TimeSpan.Zero : MinInterval) : row?.Error is not null ? MinInterval : ListsEvery;
            if (row?.AttemptedAt is { } last && now - last < gap) continue;
            if (await FetchListAsync(source, row, ct) is true) changed.Add(source.Id);
        }
        return changed;
    }

    /// <summary>One list: all its files, parsed strictly. True when the stored networks changed, false when they did not, null when the fetch failed (the last good list stays).</summary>
    private async Task<bool?> FetchListAsync(ShieldSource source, Row? before, CancellationToken ct)
    {
        var all = new List<IpRange>(); var skipped = 0; string? note = null;
        foreach (var url in source.Urls)
        {
            using var mem = new MemoryStream();
            if (await fetcher.DownloadAsync(url, mem, MaxListBytes, ListTimeout, ct) is { } error) { await AttemptFailedAsync(source.Id, error, ct); log.LogWarning("List {Source}: {Error}", source.Id, error); return null; }
            var text = System.Text.Encoding.UTF8.GetString(mem.ToArray());
            var parsed = source.Id == "drop" ? ListParsers.Drop(text) : ListParsers.Netset(text);
            if (parsed.TooMany) { await AttemptFailedAsync(source.Id, "too_many", ct); return null; }
            all.AddRange(parsed.Ranges); skipped += parsed.Skipped; note ??= parsed.Note;
        }
        if (all.Count == 0) { await AttemptFailedAsync(source.Id, "no_entries", ct); return null; }
        var cidrs = Nets.Aggregate(all);
        if (before is { State: "ok", Count: > 20 } && cidrs.Count < before.Count / 2) { await AttemptFailedAsync(source.Id, "shrunk", ct); return null; }   // a list that lost half of itself is not believed
        var digest = Nets.Digest(cidrs); var now = clock.GetUtcNow(); var isChange = before?.Digest != digest;
        await db.ExecAsync("insert into shield_lists (source, networks, network_count, skipped, note, digest, fetched_at, changed_at, attempted_at, state, error) values ($1, $2, $3, $4, $5, $6, $7, $7, $7, 'ok', null) " +
            "on conflict (source) do update set networks = excluded.networks, network_count = excluded.network_count, skipped = excluded.skipped, note = excluded.note, digest = excluded.digest, fetched_at = excluded.fetched_at, " +
            "changed_at = case when shield_lists.digest is distinct from excluded.digest then excluded.fetched_at else shield_lists.changed_at end, attempted_at = excluded.attempted_at, state = 'ok', error = null",
            ct, source.Id, string.Join('\n', cidrs), cidrs.Count, skipped, note, digest, now);
        return isChange;
    }

    // ---------- the country data

    /// <summary>Reads the file in the data folder, if there is one, into memory (at start). A damaged file is ignored and said.</summary>
    public async Task LoadCountriesAsync(CancellationToken ct)
    {
        if (!File.Exists(CountryFile) || !CountryLookup.Table.IsEmpty) return;
        await _load.WaitAsync(ct);
        try { if (!CountryLookup.Table.IsEmpty) return; var t = await Task.Run(() => ParseFile(CountryFile), ct); CountryLookup.Table = t; }
        catch (Exception e) when (e is IOException or InvalidDataException or CountryTable.TooManyRows or InvalidOperationException) { log.LogWarning(e, "The country file in the data folder cannot be read"); }
        finally { _load.Release(); }
    }
    private readonly SemaphoreSlim _load = new(1, 1);

    /// <summary>The table goes out of memory when nothing has asked for a country for a while (the app's idle memory is a measured budget); the next page or build loads it again (under a second).</summary>
    public bool DropCountriesIfIdle(TimeSpan idle)
    {
        if (!CountryLookup.DropIfIdle(idle, clock.GetUtcNow())) return false;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        return true;
    }

    private static CountryTable ParseFile(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var capped = new CappedStream(gz, MaxCountryText);
        using var reader = new StreamReader(capped, System.Text.Encoding.UTF8);
        var table = CountryTable.Parse(reader);
        // the parse leaves some tens of MB of lists that are garbage now; the app does not collect by itself while idle and its memory is a measured budget
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        return table;
    }

    /// <summary>Is a fetch of the country file due? Not within a day of the last try; otherwise when there is no data or it is not of this month.</summary>
    public async Task<bool> CountriesDueAsync(CancellationToken ct)
    {
        var row = await RowAsync(DbIp, ct); var now = clock.GetUtcNow();
        if (row?.AttemptedAt is { } a && now - a < TimeSpan.FromDays(1)) return false;
        return !(row is { State: "ok" } && row.Version == Month(now.UtcDateTime) && File.Exists(CountryFile));
    }

    /// <summary>"Update now" for the country file: not within an hour of the last try (without waiting when fixtures are used).</summary>
    public async Task<bool> CountriesForceOkAsync(CancellationToken ct) =>
        fetcher.UsesFixtures || !(await RowAsync(DbIp, ct) is { AttemptedAt: { } a } && clock.GetUtcNow() - a < MinInterval);

    private static string Month(DateTime t) => t.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Fetches this month's file (last month's when this one is not published yet). True when the data changed, false when it did not, null on failure (the last good file stays).</summary>
    public async Task<bool?> RefreshCountriesAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(DataDir);
        var temp = Path.Combine(DataDir, "dbip-" + Guid.NewGuid().ToString("N") + ".tmp");
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            string? error = null; string month = Month(now);
            foreach (var m in new[] { now, now.AddMonths(-1) })
            {
                month = Month(m);
                await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write)) error = await fetcher.DownloadAsync($"https://download.db-ip.com/free/dbip-country-lite-{month}.csv.gz", fs, MaxCountryGz, CountryTimeout, ct);
                if (error != "not_found") break;
            }
            if (error is not null) { await AttemptFailedAsync(DbIp, error, ct); return null; }
            CountryTable table;
            try { table = await Task.Run(() => ParseFile(temp), ct); }
            catch (Exception e) when (e is InvalidDataException or IOException or CountryTable.TooManyRows or InvalidOperationException) { await AttemptFailedAsync(DbIp, "bad_format", ct); return null; }
            var before = await RowAsync(DbIp, ct);
            if (table.Rows == 0) { await AttemptFailedAsync(DbIp, "no_entries", ct); return null; }
            if (before is { State: "ok", Count: > 1000 } && table.Rows < before.Count / 2) { await AttemptFailedAsync(DbIp, "shrunk", ct); return null; }
            string digest; await using (var fs = File.OpenRead(temp)) digest = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct))[..24].ToLowerInvariant();
            File.Move(temp, CountryFile, overwrite: true);
            CountryLookup.Table = table;
            var at = clock.GetUtcNow();
            await db.ExecAsync("insert into shield_lists (source, network_count, skipped, version, digest, fetched_at, changed_at, attempted_at, state, error) values ($1, $2, $3, $4, $5, $6, $6, $6, 'ok', null) " +
                "on conflict (source) do update set network_count = excluded.network_count, skipped = excluded.skipped, version = excluded.version, digest = excluded.digest, fetched_at = excluded.fetched_at, " +
                "changed_at = case when shield_lists.digest is distinct from excluded.digest then excluded.fetched_at else shield_lists.changed_at end, attempted_at = excluded.attempted_at, state = 'ok', error = null",
                ct, DbIp, table.Rows, table.Skipped, month, digest, at);
            return before?.Digest != digest;
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private sealed class CappedStream(Stream inner, long max) : Stream
    {
        private long _read;
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); if ((_read += n) > max) throw new InvalidDataException("The file is larger than allowed."); return n; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    // ---------- the shield for the builder

    private sealed record ListCache(string Key, List<IpRange> Merged, List<string> Cidrs, string Digest, string[] Parts);
    private sealed record CountryCache(string Key, List<IpRange> Merged, List<string> Cidrs, string Digest);
    private ListCache? _lists; private CountryCache? _countries;
    private readonly SemaphoreSlim _build = new(1, 1);

    /// <summary>What a build reads: the digests of the stored lists, the networks of one list (read only when the cached merge is not the one wanted), the digest of the country file, the never-block addresses and the owner's addresses. Lazy where the first way was lazy.</summary>
    internal sealed record BuildInputs(IReadOnlyDictionary<string, string> ListDigests, Func<string, Task<string?>> NetworksOf, Func<Task<string?>> CountryDigest, Func<Task<IReadOnlyList<string>>> Trusted, Func<Task<IEnumerable<string>>> OwnerKeys);

    /// <summary>The ranges and never-block entries for a choice, from what is stored now. Cached by what they were made from; the cost of a call that changed nothing is a few small queries.</summary>
    public async Task<Shield> BuildAsync(ShieldChoice c, CancellationToken ct)
    {
        var digests = (await db.QueryAsync("select source, digest from shield_lists where source <> 'dbip' and state <> 'never' and network_count > 0", r => (r.GetString(0), r.TextOrNull(1) ?? ""), ct)).ToDictionary(x => x.Item1, x => x.Item2);
        return await BuildCoreAsync(c, new BuildInputs(digests,
            async u => await db.ScalarAsync<string>("select networks from shield_lists where source = $1", ct, u),
            async () => await db.ScalarAsync<string>("select digest from shield_lists where source = 'dbip' and state = 'ok'", ct),
            async () => await db.QueryAsync("select address::text from block_trusted", r => r.GetString(0), ct),
            async () => await owners.KeysAsync(ct)), ct);
    }

    /// <summary>The same build over what a service read on the request's connection (<see cref="AddReads"/>): no connection of its own and no trip.</summary>
    public Task<Shield> BuildAsync(ShieldChoice c, Reads reads, CancellationToken ct) => BuildCoreAsync(c, reads.Inputs(ct), ct);

    private async Task<Shield> BuildCoreAsync(ShieldChoice c, BuildInputs input, CancellationToken ct)
    {
        await _build.WaitAsync(ct);
        try
        {
            var rows = input.ListDigests;
            var used = c.Lists.Where(rows.ContainsKey).Order(StringComparer.Ordinal).ToList();
            var lkey = string.Join('|', used.Select(u => u + ":" + rows[u]));
            if (_lists?.Key != lkey)
            {
                var merged = new List<IpRange>();
                foreach (var u in used)
                    if (await input.NetworksOf(u) is { } text)
                        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) if (Nets.ParseNetwork(line) is { } r) merged.Add(r);
                merged = Nets.Merge(merged);
                var cidrs = merged.SelectMany(Nets.ToCidrs).ToList();
                _lists = new ListCache(lkey, merged, cidrs, cidrs.Count == 0 ? "" : Nets.Digest(cidrs), [.. used.Select(u => u + ":" + rows[u])]);
            }
            var codes = c.Mode == Shield.Off ? [] : c.Codes;
            // the country table is in memory only while something asks for it: a build whose key (the file's digest and the codes) is unchanged does not need it at all
            var ckey = "";
            if (codes.Count > 0 && await input.CountryDigest() is { } fileDigest) ckey = fileDigest + "|" + string.Join(',', codes);
            if (_countries?.Key != ckey)
            {
                if (ckey != "") await LoadCountriesAsync(ct);
                var table = CountryLookup.Table;
                var merged = ckey == "" || table.IsEmpty ? [] : table.RangesOf(codes.ToHashSet(StringComparer.Ordinal));
                var cidrs = merged.SelectMany(Nets.ToCidrs).ToList();
                _countries = new CountryCache(merged.Count == 0 ? "" : ckey, merged, cidrs, cidrs.Count == 0 ? "" : Nets.Digest(cidrs));
            }
            var listC = _lists!; var countryC = _countries!;

            // the never-block set: the owner's own lists always; the dynamic ones (never-block list, signed-in devices) only when they lie inside a range that could block them
            var never = new List<string>(c.Allowlist.Concat(c.TrustedProxies));
            var dynamic = new List<string>();
            foreach (var a in await input.Trusted()) dynamic.Add(a.Contains('/') ? a[..a.IndexOf('/')] : a);
            dynamic.AddRange(await input.OwnerKeys());
            var all = c.Mode == Shield.Allow && countryC.Cidrs.Count > 0;
            var blocking = c.Mode == Shield.Block ? Nets.Merge(listC.Merged.Concat(countryC.Merged)) : listC.Merged;
            foreach (var d in dynamic.Distinct(StringComparer.Ordinal).Take(1000))
                if (Nets.FromOwnerText(d) is { } r && (all || Nets.Intersects(blocking, r))) never.Add(AddressRules.Canonical(d)!);
            return new Shield(c.Lists, c.Mode, c.Codes, [.. never.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], listC.Cidrs.Count == 0 ? null : listC.Digest, countryC.Cidrs.Count == 0 ? null : countryC.Digest)
            { ListRanges = listC.Cidrs, CountryRanges = countryC.Cidrs };
        }
        finally { _build.Release(); }
    }

    /// <summary>
    /// The statements of a build and of the status (the stored choice, the rows of the lists, the networks of the lists that are on and whose merge is not in memory yet, the country file's digest, the never-block addresses, the owner's addresses and the
    /// settings the live revision carries) for a batch that a service sends over the request's one connection (PERF-02). After <c>RunAsync</c> hand it to <see cref="BuildAsync(ShieldChoice, Reads, CancellationToken)"/> or <see cref="StatusAsync(Reads, SettingRules, CancellationToken)"/>.
    /// </summary>
    public Reads AddReads(SqlBatch batch) => new(batch, clock.GetUtcNow(), _lists?.Parts ?? [], async (u, ct) => await db.ScalarAsync<string>("select networks from shield_lists where source = $1", ct, u));

    public sealed class Reads
    {
        private readonly SqlBatch.Rows<(string Key, string Json)> _settings;
        private readonly SqlBatch.Rows<Row> _rows;
        private readonly SqlBatch.Rows<(string Source, string Digest, string? Networks)> _networks;
        private readonly SqlBatch.Rows<string> _trusted, _owners, _ddns, _live;
        private readonly Func<string, CancellationToken, Task<string?>> _networksOf;

        internal Reads(SqlBatch batch, DateTimeOffset now, string[] cached, Func<string, CancellationToken, Task<string?>> networksOf)
        {
            _networksOf = networksOf;
            _settings = batch.AddInstance();
            _rows = batch.Add($"select {RowColumns} from shield_lists", ReadRow);
            // the networks travel only for a list that is switched on and whose digest is not the one the cached merge was made of (a list is on unless its setting says otherwise, as <c>On</c> reads it)
            _networks = batch.Add("""
                select l.source, coalesce(l.digest, ''), case when (l.source || ':' || coalesce(l.digest, '')) = any($1) then null else l.networks end
                from shield_lists l join unnest($2::text[], $3::text[]) as s(id, setting) on s.id = l.source
                where l.source <> 'dbip' and l.state <> 'never' and l.network_count > 0
                  and coalesce((select i.value::text from instance_settings i where i.key = s.setting), 'true') = 'true'
                """, r => (r.GetString(0), r.GetString(1), r.TextOrNull(2)), (object)cached, (object)Sources.Select(x => x.Id).ToArray(), (object)Sources.Select(x => x.Setting).ToArray());
            _trusted = batch.Add("select address::text from block_trusted", r => r.GetString(0));
            _owners = batch.Add("select key from owner_addresses where last_seen > $1", r => r.GetString(0), now.AddDays(-OwnerAddresses.Days));
            _ddns = batch.Add("select last_value from ddns_jobs where last_value is not null", r => r.GetString(0));
            _live = batch.Add("select r.settings::text from proxy_state p join revisions r on r.id = p.live_revision_id where p.id = 1 and r.kind <> 'adopt' and r.settings is not null", r => r.GetString(0));
        }

        internal IReadOnlyDictionary<string, string> Stored(SettingRules rules) => SettingsRead.Declared(_settings, rules, SettingScope.Instance);
        internal Dictionary<string, Row> RowsBySource() => _rows.Items.ToDictionary(x => x.Source);
        internal string? LiveSettingsJson => _live.Items.Count > 0 ? _live.Items[0] : null;

        internal BuildInputs Inputs(CancellationToken ct)
        {
            var digests = _networks.Items.ToDictionary(x => x.Source, x => x.Digest);
            var networks = _networks.Items.Where(x => x.Networks is not null).ToDictionary(x => x.Source, x => x.Networks!);
            return new BuildInputs(digests,
                // a list the cache had is not sent again; when the cache changed under the request (another request, a switch of the lists) its text is read once the first way
                async u => networks.TryGetValue(u, out var t) ? t : await _networksOf(u, ct),
                () => Task.FromResult(_rows.Items.FirstOrDefault(x => x.Source == DbIp && x.State == "ok")?.Digest),
                () => Task.FromResult<IReadOnlyList<string>>(_trusted.Items),
                () => Task.FromResult<IEnumerable<string>>(OwnerKeysOf()));
        }

        private HashSet<string> OwnerKeysOf()
        {
            var keys = _owners.Items.ToHashSet();
            foreach (var v in _ddns.Items) if (AddressRules.Normalize(v) is { } ip) keys.Add(AddressRules.PrefixKey(ip));
            return keys;
        }
    }

    public async Task<Shield> BuildFromSettingsAsync(CancellationToken ct) => await BuildAsync(ChoiceFrom(await settings.GetInstanceAsync(ct)), ct);

    // ---------- the page

    public async Task<ShieldStatus> StatusAsync(CancellationToken ct)
    {
        var stored = await settings.GetInstanceAsync(ct);
        var choice = ChoiceFrom(stored);
        var shield = await BuildAsync(choice, ct);
        var live = await revisions.LiveAsync(ct);
        var liveShield = live.RevisionId is { } id && !live.Adopt ? (await revisions.SettingsAsync(id, ct))?.Shield : null;
        var rows = (await db.QueryAsync($"select {RowColumns} from shield_lists", ReadRow, ct)).ToDictionary(x => x.Source);
        return StatusOf(stored, choice, shield, liveShield, rows);
    }

    /// <summary>The same status over what a service read on the request's connection (<see cref="AddReads"/>).</summary>
    public async Task<ShieldStatus> StatusAsync(Reads reads, SettingRules rules, CancellationToken ct)
    {
        var stored = reads.Stored(rules);
        var choice = ChoiceFrom(stored);
        var shield = await BuildAsync(choice, reads, ct);
        var liveShield = reads.LiveSettingsJson is { } json ? JsonSerializer.Deserialize<ProxySettings>(json, Changes.Json)?.Shield : null;
        return StatusOf(stored, choice, shield, liveShield, reads.RowsBySource());
    }

    private ShieldStatus StatusOf(IReadOnlyDictionary<string, string> stored, ShieldChoice choice, Shield shield, Shield? liveShield, Dictionary<string, Row> rows)
    {
        var lists = Sources.Select(s =>
        {
            rows.TryGetValue(s.Id, out var r);
            var enabled = On(stored, s.Setting);
            var liveOn = liveShield?.Lists.Contains(s.Id) == true;
            return new ShieldListView(s.Id, s.Name, enabled, r?.State ?? "never", r?.Error, r?.Count ?? 0, r?.Skipped ?? 0, r?.FetchedAt, r?.ChangedAt, r?.Note, s.Home, enabled == liveOn && (!enabled || liveShield?.ListsDigest == shield.ListsDigest));
        }).ToList();
        rows.TryGetValue(DbIp, out var d);
        var countryLive = liveShield is not null && liveShield.CountryMode == shield.CountryMode && liveShield.CountryCodes.SequenceEqual(shield.CountryCodes) && (shield.CountryMode == Shield.Off || liveShield.CountriesDigest == shield.CountriesDigest);
        var country = new ShieldCountryView(choice.Mode, List(stored, CountryCodes).Where(Continents.IsCountry).Order().ToList(), List(stored, CountryContinents).Where(Continents.IsContinent).Order().ToList(),
            shield.CountryRanges.Count, Shield.MaxCountryRanges, d?.State == "ok" && File.Exists(CountryFile), d?.State ?? "never", d?.Error, d?.Version, d?.Count ?? 0, d?.FetchedAt, countryLive || liveShield is null && shield.CountryMode == Shield.Off);
        return new ShieldStatus(lists, country, [.. Continents.AllCountries.Order(StringComparer.Ordinal).Select(c => new CatalogEntry(c, Continents.Of(c)!))], Continents.Codes, fetcher.UsesFixtures);
    }

    public async Task CleanupAsync(CancellationToken ct) =>
        await db.ExecAsync("delete from shield_sets s where s.created_at < now() - interval '1 day' and not exists (select 1 from revisions r where r.settings->'shield'->>'listsDigest' = s.digest or r.settings->'shield'->>'countriesDigest' = s.digest)", ct);
}
