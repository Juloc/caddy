using System.Globalization;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Proxy;
using Caddy.Shield;

namespace Caddy.Services;

// The pages of Protection and the block lists (group E of the pilot): reads on the request's connection, in the statements the stores had. What the stores own stays with them and is an Execute service (see ProtectionServices.cs): a block by hand,
// its release, the lists of the exceptions and the one rewrite of the guard's file that follows each (the file is written from the table after the commit, so a transaction around the change would not see it). All of it lists addresses, so every service is for the administrator.

/// <summary>The spans of the head: today (the default) or the last 7, 30 or 90 days, as the page keeps it in its address (<c>p</c>); a span the events do not reach (they are kept 90 days) is today.</summary>
public static class ProtectionSpan
{
    public static string Clean(string? p) => p is "7d" or "30d" or "90d" ? p : "today";

    /// <summary>The first UTC day a span counts from, today included.</summary>
    public static DateTimeOffset From(string span, DateTimeOffset now)
    {
        var days = span switch { "7d" => 7, "30d" => 30, "90d" => 90, _ => 1 };
        return new DateTimeOffset(now.UtcDateTime.Date.AddDays(1 - days), TimeSpan.Zero);
    }
}

/// <summary>The numbers over the list: the blocks in force, the refused requests of the span (blocked: 403, over the rate limit: 429, counted like today's numbers of 0.x) and the open suggestions.</summary>
public sealed record ProtectionHead(string Span, int ActiveBlocks, int Blocked, int Limited, int Suggestions, string? FileError);

public sealed record BlocksQuery(string? Span, string? After, string? Q = null, string? From = null);
/// <summary>What the wide table says beside a shown block: the size of the network it covers (the prefix length) and how many requests of it were refused in the span of the head.</summary>
public sealed record BlockTraffic(int Prefix, int Refused);
public sealed record BlocksPageData(ProtectionHead Head, IReadOnlyList<BlockView> Rows, string? Next, IReadOnlyList<LimiterBlock> Limiter, bool Continued, IReadOnlyDictionary<string, BlockTraffic> Traffic);

internal static class ProtectionRows
{
    public const int PerPage = 25;   // a row of the list is about 1.5 kB with its check box and its buttons: a page stays far under the 100 kB of the budget

    public const string BlockColumns = BlockService.Columns;

    /// <summary>A search word as the pattern of <c>ilike</c> (its own wildcards are plain signs); empty for none.</summary>
    public static string Like(string? q)
    {
        var word = (q ?? "").Trim();
        if (word.Length > 100) word = word[..100];
        return word.Length == 0 ? "" : "%" + word.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
    }

    public static string Host(string inet) => BlockService.Host(inet);

    public static BlockView ReadBlock(Npgsql.NpgsqlDataReader r, DateTimeOffset now) => BlockService.ReadBlock(r, now);

    /// <summary>What the block lists and the country rules refused since a time (the table the reader of the access log fills: <c>refused_counts</c>): the lists, then the countries.</summary>
    public const string RefusedSumSql = "select coalesce(sum(requests) filter (where rule = 'list'), 0)::int, coalesce(sum(requests) filter (where rule = 'country'), 0)::int from refused_counts where hour >= $1";

    public const string CountsSql = "select count(*) filter (where kind = 'rate_limit')::int, count(*) filter (where kind in ('blocked', 'list_block'))::int from security_events where at >= $1";

    public const string LimiterSql = "select address::text, max(at + make_interval(secs => retry_after)) from security_events where kind = 'blocked' and retry_after is not null and address is not null and at + make_interval(secs => retry_after) > $1 group by address order by 2 desc limit 50";

    public static LimiterBlock ReadLimiter(Npgsql.NpgsqlDataReader r) => new(Host(r.GetString(0)), r.Time(1), CountryLookup.Of(r.GetString(0)));
}

/// <summary>The blocks in force, twenty-five to a page by cursor (soonest to end first, an open end last), and for the first page the numbers of the head and the addresses the limiter refuses on its own. One trip.</summary>
[NoTool("a page's own view; ReadBlocks gives the data")]
public sealed class ReadBlocksPage(ProtectionService protection, BlockService blocks, TimeProvider clock) : Service<BlocksQuery, BlocksPageData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<BlocksPageData>> Run(Call<BlocksQuery> c)
    {
        var now = clock.GetUtcNow();
        var span = ProtectionSpan.Clean(c.In.Span);
        DateTimeOffset? afterAt = null; Guid? afterId = null;
        if (Cursor.TryDecode(c.In.After, 2, out var parts) && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) && Guid.TryParse(parts[1], out var id)) { afterAt = when; afterId = id; }
        var like = ProtectionRows.Like(c.In.Q);
        var from = c.In.From is "manual" or "auto" or "import" ? c.In.From : "";
        // the rows of the page: the search (address or reason) and the choice of where a block came from only narrow what is listed
        const string Where = "released_at is null and expires_at > $1 and ($2::timestamptz is null or (expires_at, id) > ($2, $3)) and ($5 = '' or address::text ilike $5 or reason ilike $5) and ($6 = '' or source = $6)";
        var batch = c.Sql.Batch();
        var rows = batch.Add($"select {ProtectionRows.BlockColumns} from blocks where {Where} order by expires_at, id limit $4",
            r => ProtectionRows.ReadBlock(r, now), now, afterAt, afterId, ProtectionRows.PerPage + 1, like, from);
        var head = ProtectionHeadRead.Add(batch, span, now);
        var limiter = batch.Add(ProtectionRows.LimiterSql, ProtectionRows.ReadLimiter, now);
        // beside the shown blocks: the network each covers and its refused requests of the span (one scan of the span's events)
        var traffic = batch.Add($"""
            with shown as (select address from blocks where {Where} order by expires_at, id limit $4),
            refused as (select network(set_masklen(address, case when family(address) = 6 then 64 else 32 end)) as net, count(*)::int as n from security_events
                        where at >= $7 and address is not null and kind in ('rate_limit', 'blocked', 'list_block') group by 1)
            select s.address::text, masklen(s.address), coalesce(r.n, 0) from shown s left join refused r on r.net = network(s.address)
            """, r => (Address: ProtectionRows.Host(r.GetString(0)), Traffic: new BlockTraffic(r.GetInt32(1), r.GetInt32(2))), now, afterAt, afterId, ProtectionRows.PerPage, like, from, ProtectionSpan.From(span, now));
        await batch.RunAsync(c.Ct);

        var more = rows.Items.Count > ProtectionRows.PerPage;
        var kept = more ? rows.Items.Take(ProtectionRows.PerPage).ToList() : rows.Items;
        var next = more ? Cursor.Encode(kept[^1].ExpiresAt.ToString("O", CultureInfo.InvariantCulture), kept[^1].Id.ToString()) : null;
        var beside = new Dictionary<string, BlockTraffic>(StringComparer.Ordinal);
        foreach (var t in traffic.Items) beside[t.Address] = t.Traffic;
        return new BlocksPageData(head(protection.Suggestions.Count, blocks.FileError), kept, next, afterAt is null ? limiter.Items : [], afterAt is not null, beside);
    }
}

/// <summary>The numbers of the head in a batch: the blocks in force and the refused requests of the span. "Refused: blocked" is everything a rule of blocking refused: the guard (an address on its block list or blocked for a while), the block lists and the countries.</summary>
internal static class ProtectionHeadRead
{
    public static Func<int, string?, ProtectionHead> Add(SqlBatch batch, string span, DateTimeOffset now)
    {
        var active = batch.Add("select count(*)::int from blocks where released_at is null and expires_at > $1", r => r.GetInt32(0), now);
        var counts = batch.Add(ProtectionRows.CountsSql, r => (Limited: r.GetInt32(0), Blocked: r.GetInt32(1)), ProtectionSpan.From(span, now));
        var refused = batch.Add(ProtectionRows.RefusedSumSql, r => (Lists: r.GetInt32(0), Countries: r.GetInt32(1)), ProtectionSpan.From(span, now));
        return (suggestions, fileError) =>
        {
            var n = counts.Items[0];
            var rc = refused.Items[0];
            return new ProtectionHead(span, active.Items[0], n.Blocked + rc.Lists + rc.Countries, n.Limited, suggestions, fileError);
        };
    }
}

/// <summary>The numbers of the head alone, for the tabs that show the card but not the blocks. One trip.</summary>
[NoTool("a page's own view; ReadProtectionSpan gives the numbers")]
public sealed class ReadProtectionHead(ProtectionService protection, BlockService blocks, TimeProvider clock) : Service<PeriodIn, ProtectionHead>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<ProtectionHead>> Run(Call<PeriodIn> c)
    {
        var batch = c.Sql.Batch();
        var head = ProtectionHeadRead.Add(batch, ProtectionSpan.Clean(c.In.Period), clock.GetUtcNow());
        await batch.RunAsync(c.Ct);
        return head(protection.Suggestions.Count, blocks.FileError);
    }
}

/// <summary>The refused requests of the head's chart: per hour of today up to the hour that runs, or per UTC day of a span (blocked: 403, the block list and the limiter's own escalation; over the rate limit: 429). Read on its own, since a chart over many events is not for the page's own request.</summary>
public sealed record ChartData(string Span, DateOnly First, int[] Blocked, int[] Limited, int[] Lists, int[] Countries);

[NoTool("a page's own chart data; ReadProtectionSpan gives the numbers")]
public sealed class ReadProtectionChart(TimeProvider clock) : Service<PeriodIn, ChartData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<ChartData>> Run(Call<PeriodIn> c)
    {
        var now = clock.GetUtcNow();
        var span = ProtectionSpan.Clean(c.In.Period);
        var days = span switch { "7d" => 7, "30d" => 30, "90d" => 90, _ => 1 };
        var first = DateOnly.FromDateTime(now.UtcDateTime).AddDays(1 - days);
        var from = ProtectionSpan.From(span, now);
        var buckets = span == "today" ? now.UtcDateTime.Hour + 1 : days;
        var blocked = new int[buckets]; var limited = new int[buckets]; var lists = new int[buckets]; var countries = new int[buckets];
        // the guard's own refusals are rows of security_events, what the block lists and the countries refused is counted per hour (refused_counts); one trip for both
        var batch = c.Sql.Batch();
        var rows = span == "today"
            ? batch.Add("select extract(hour from at)::int, kind = 'rate_limit', count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked', 'list_block') group by 1, 2",
                r => (Bucket: r.GetInt32(0), Rate: r.GetBoolean(1), N: r.GetInt32(2)), from)
            : batch.Add("select ((at at time zone 'UTC')::date - $2::date), kind = 'rate_limit', count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked', 'list_block') group by 1, 2",
                r => (Bucket: r.GetInt32(0), Rate: r.GetBoolean(1), N: r.GetInt32(2)), from, first);
        var refused = span == "today"
            ? batch.Add("select extract(hour from hour)::int, rule = 'list', sum(requests)::int from refused_counts where hour >= $1 group by 1, 2",
                r => (Bucket: r.GetInt32(0), List: r.GetBoolean(1), N: r.GetInt32(2)), from)
            : batch.Add("select ((hour at time zone 'UTC')::date - $2::date), rule = 'list', sum(requests)::int from refused_counts where hour >= $1 group by 1, 2",
                r => (Bucket: r.GetInt32(0), List: r.GetBoolean(1), N: r.GetInt32(2)), from, first);
        await batch.RunAsync(c.Ct);
        foreach (var (bucket, rate, n) in rows.Items)
        {
            if (bucket < 0 || bucket >= buckets) continue;     // an event stamped in the future (a wrong clock in the proxy) is not drawn
            if (rate) limited[bucket] += n; else blocked[bucket] += n;
        }
        foreach (var (bucket, list, n) in refused.Items)
        {
            if (bucket < 0 || bucket >= buckets) continue;
            if (list) lists[bucket] += n; else countries[bucket] += n;
        }
        return new ChartData(span, first, blocked, limited, lists, countries);
    }
}

/// <summary>What one rule refused in a span: for each list (<c>rule = list</c>) or country (<c>rule = country</c>) the number of requests, the most first. Counted by the reader of the access log from the proxy's marker, per hour, kept 90 days.</summary>
public sealed record RefusedByIn(string? Rule, string? Span);
public sealed record RefusedCount(string Key, long Requests);
public sealed record RefusedByData(string Span, IReadOnlyList<RefusedCount> Rows);

[Tool]
public sealed class ReadRefusedBy(TimeProvider clock) : Service<RefusedByIn, RefusedByData>
{
    public override ServiceInfo Info => new(Op.Read, "shield.read", Area.Admin);

    protected override async ValueTask<Result<RefusedByData>> Run(Call<RefusedByIn> c)
    {
        var span = ProtectionSpan.Clean(c.In.Span);
        var rule = c.In.Rule == "country" ? "country" : "list";
        var rows = await c.Sql.QueryAsync("select key, sum(requests)::bigint from refused_counts where rule = $1 and hour >= $2 group by key order by 2 desc, 1 limit 100",
            r => new RefusedCount(r.GetString(0), r.GetInt64(1)), c.Ct, rule, ProtectionSpan.From(span, clock.GetUtcNow()));
        return new RefusedByData(span, rows);
    }
}

public sealed record EventRow(long Id, DateTimeOffset At, string Kind, string? Address, string? Host, string? Country);
public sealed record EventsPageData(IReadOnlyList<EventRow> Rows, string? Next);

/// <summary>What the guard refused, newest first, twenty-five to a page by cursor (the time and the number of the row).</summary>
[Tool]
public sealed class ReadEventsPage : Service<PageIn, EventsPageData>
{
    public const int PerPage = 10;

    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin) { ForeignText = true };

    protected override async ValueTask<Result<EventsPageData>> Run(Call<PageIn> c)
    {
        DateTimeOffset? at = null; long? id = null;
        if (Cursor.TryDecode(c.In.Cursor, 2, out var parts) && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var number)) { at = when; id = number; }
        var rows = await c.Sql.QueryAsync("select id, at, kind, address::text, host from security_events where $1::timestamptz is null or (at, id) < ($1, $2) order by at desc, id desc limit $3",
            r => new EventRow(r.GetInt64(0), r.Time(1), r.GetString(2), r.IsDBNull(3) ? null : ProtectionRows.Host(r.GetString(3)), r.TextOrNull(4), r.IsDBNull(3) ? null : CountryLookup.Of(r.GetString(3))), c.Ct, at, id, PerPage + 1);
        var more = rows.Count > PerPage;
        var kept = more ? rows.Take(PerPage).ToList() : rows;
        return new EventsPageData(kept, more ? Cursor.Encode(kept[^1].At.ToString("O", CultureInfo.InvariantCulture), kept[^1].Id.ToString(CultureInfo.InvariantCulture)) : null);
    }
}

public sealed record EventsListIn(string? After, string? Q, string? Kind);

/// <summary>The events of the page with its search (address or host) and its choice of kind; the order, the cursor and the ten to a page are those of <see cref="ReadEventsPage"/>.</summary>
[NoTool("a page's own view; read_events_page gives the data")]
public sealed class ReadEventsList : Service<EventsListIn, EventsPageData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin) { ForeignText = true };

    protected override async ValueTask<Result<EventsPageData>> Run(Call<EventsListIn> c)
    {
        DateTimeOffset? at = null; long? id = null;
        if (Cursor.TryDecode(c.In.After, 2, out var parts) && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var number)) { at = when; id = number; }
        var kind = c.In.Kind is "rate" or "blocked" ? c.In.Kind : "";
        var rows = await c.Sql.QueryAsync("select id, at, kind, address::text, host from security_events where ($1::timestamptz is null or (at, id) < ($1, $2)) and ($4 = '' or address::text ilike $4 or host ilike $4) and ($5 = '' or ($5 = 'rate' and kind = 'rate_limit') or ($5 = 'blocked' and kind in ('blocked', 'list_block'))) order by at desc, id desc limit $3",
            r => new EventRow(r.GetInt64(0), r.Time(1), r.GetString(2), r.IsDBNull(3) ? null : ProtectionRows.Host(r.GetString(3)), r.TextOrNull(4), r.IsDBNull(3) ? null : CountryLookup.Of(r.GetString(3))), c.Ct, at, id, ReadEventsPage.PerPage + 1, ProtectionRows.Like(c.In.Q), kind);
        var more = rows.Count > ReadEventsPage.PerPage;
        var kept = more ? rows.Take(ReadEventsPage.PerPage).ToList() : rows;
        return new EventsPageData(kept, more ? Cursor.Encode(kept[^1].At.ToString("O", CultureInfo.InvariantCulture), kept[^1].Id.ToString(CultureInfo.InvariantCulture)) : null);
    }
}

public sealed record SuggestionsData(IReadOnlyList<SuggestionView> Items, IReadOnlyList<RuleActionView> Actions);

/// <summary>The addresses that hit a rule that only suggests (the rating's last result, in memory), with the action each rule has now (the settings).</summary>
[Tool]
public sealed class ReadSuggestions(ProtectionService protection, SettingRules rules) : Service<None, SuggestionsData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<SuggestionsData>> Run(Call<None> c)
    {
        var s = ProtectionSettings.Read(await c.Sql.InstanceAsync(rules, c.Ct));
        return new SuggestionsData(protection.Suggestions, [.. ProtectionSettings.RuleNames.Select(r => new RuleActionView(r, s.ActionOf(r).Block ? ProtectionSettings.ActBlock : ProtectionSettings.ActSuggest, s.ActionOf(r).Minutes))]);
    }
}

/// <summary>The rules with their numbers as they are stored and what each hit today (the distinct addresses it blocked since UTC midnight, and those it only suggests now).</summary>
public sealed record RulesData(IReadOnlyDictionary<string, string> Stored, IReadOnlyDictionary<string, int> Today);

[Tool]
public sealed class ReadRules(ProtectionService protection, SettingRules rules, TimeProvider clock) : Service<None, RulesData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<RulesData>> Run(Call<None> c)
    {
        var from = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var batch = c.Sql.Batch();
        var stored = batch.AddInstance();
        var hits = batch.Add("select rule, address::text from blocks where created_at >= $1 and rule is not null group by 1, 2 limit 5000", r => (Rule: r.GetString(0), Address: r.GetString(1)), from);
        var limited = batch.Add("select count(*)::int from security_events where at >= $1 and kind = 'rate_limit'", r => r.GetInt32(0), from);
        await batch.RunAsync(c.Ct);
        var sets = ProtectionSettings.RuleNames.ToDictionary(r => r, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var (rule, address) in hits.Items) if (sets.TryGetValue(rule, out var set)) set.Add(ProtectionRows.Host(address));
        foreach (var s in protection.Suggestions) foreach (var h in s.Hits) if (sets.TryGetValue(h.Rule, out var set)) set.Add(s.Address);
        var today = sets.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
        today["limiter"] = limited.Items[0];
        return new RulesData(SettingsRead.Declared(stored, rules, SettingScope.Instance), today);
    }
}

public sealed record RuleIn(string? Rule);
public sealed record RuleHit1(string Address, string What, DateTimeOffset? At);
public sealed record RuleData(string Rule, IReadOnlyDictionary<string, string> Stored, IReadOnlyList<RuleHit1> Hits);

/// <summary>One rule for its page: the stored numbers and the addresses it hit today (blocked, suggested, and for the limiter those it blocks now). A rule that does not exist is not found.</summary>
[Tool]
public sealed class ReadRule(ProtectionService protection, SettingRules rules, TimeProvider clock) : Service<RuleIn, RuleData>
{
    public static readonly string[] Names = ["limiter", .. ProtectionSettings.RuleNames];

    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<RuleData>> Run(Call<RuleIn> c)
    {
        var rule = c.In.Rule ?? "";
        if (!Names.Contains(rule)) return Error.NotFound();
        var now = clock.GetUtcNow();
        var from = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var batch = c.Sql.Batch();
        var stored = batch.AddInstance();
        var blocked = batch.Add("select address::text, created_at from blocks where created_at >= $1 and rule = $2 order by created_at desc limit 50", r => new RuleHit1(ProtectionRows.Host(r.GetString(0)), "blocked", r.Time(1)), from, rule);
        var limiter = rule == "limiter" ? batch.Add(ProtectionRows.LimiterSql, ProtectionRows.ReadLimiter, now) : null;
        await batch.RunAsync(c.Ct);
        var hits = new List<RuleHit1>(blocked.Items);
        foreach (var s in protection.Suggestions) if (s.Hits.Any(h => h.Rule == rule)) hits.Add(new RuleHit1(s.Address, "suggested", null));
        if (limiter is not null) foreach (var l in limiter.Items) hits.Add(new RuleHit1(l.Address, "limited", null));
        return new RuleData(rule, SettingsRead.Declared(stored, rules, SettingScope.Instance), hits);
    }
}

public sealed record ExceptionsQuery(string? After);
/// <summary>The gateways of the Docker networks: the ones the app found (<c>Found</c>) and the owner's own list (<c>Own</c>, the setting <c>proxy.gateways</c>).</summary>
public sealed record GatewayLists(IReadOnlyList<string> Found, IReadOnlyList<string> Own);

public sealed record ExceptionsData(IReadOnlyList<string> Allowlist, IReadOnlyList<TrustedView> Trusted, string? Next, bool Continued, GatewayLists? Gateways = null);

/// <summary>The addresses that are never blocked and never slowed: the list of the settings (at most fifty, all of them on the first page) and the never-block list, twenty to a page by cursor (newest first).</summary>
[Tool]
public sealed class ReadExceptions(Caddy.Proxy.DockerGateways gateways) : Service<ExceptionsQuery, ExceptionsData>
{
    public const int PerPage = 20;

    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<ExceptionsData>> Run(Call<ExceptionsQuery> c)
    {
        DateTimeOffset? at = null; string? address = null;
        if (Cursor.TryDecode(c.In.After, 2, out var parts) && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) && AddressRules.Normalize(parts[1]) is { } ip) { at = when; address = ip.ToString(); }
        var batch = c.Sql.Batch();
        var allow = batch.Add("select value::text from instance_settings where key = $1", r => r.GetString(0), ProtectionSettings.Allow);
        var own = batch.Add("select value::text from instance_settings where key = $1", r => r.GetString(0), Caddy.Proxy.ProxySettingRules.Gateways);
        var trusted = batch.Add("select address::text, note, created_at from block_trusted where $1::timestamptz is null or (created_at, address) < ($1, $2::inet) order by created_at desc, address desc limit $3",
            r => new TrustedView(ProtectionRows.Host(r.GetString(0)), r.GetString(1), r.Time(2)), at, address, PerPage + 1);
        await batch.RunAsync(c.Ct);
        var list = at is null && allow.Items.Count == 1 ? ReadList(allow.Items[0]) : [];
        var more = trusted.Items.Count > PerPage;
        var kept = more ? trusted.Items.Take(PerPage).ToList() : trusted.Items;
        return new ExceptionsData(list, kept, more ? Cursor.Encode(kept[^1].CreatedAt.ToString("O", CultureInfo.InvariantCulture), kept[^1].Address) : null, at is not null,
            new GatewayLists(gateways.Found, own.Items.Count == 1 ? ReadList(own.Items[0]) : []));
    }

    private static List<string> ReadList(string json)
    {
        try { return [.. AddressRules.CanonicalList(JsonSerializer.Deserialize<string[]>(json) ?? [])]; } catch (JsonException) { return []; }
    }
}

/// <summary>Does the configuration that runs in the proxy have the guard at all? (an old apply, or a hand edit, could have removed it: then no block holds and the page must say so). A call to the proxy, so a part and an Execute service.</summary>
public sealed record GuardState(bool? Live);

[NoTool("covered by read_protection, which carries guardLive")]
public sealed class ReadGuardState(IProxyGateway gateway) : Service<None, GuardState>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.read", Area.Admin);

    protected override async ValueTask<Result<GuardState>> Run(Call<None> c)
    {
        var live = await gateway.ReadConfigAsync(c.Ct);
        return new GuardState(live.Ok && live.Value.Trim() != "null" ? live.Value.Contains("caddy_ui_guard", StringComparison.Ordinal) : null);
    }
}

public sealed record BlockIds(IReadOnlyList<Guid> Ids);

/// <summary>Releases the chosen blocks: all of them and the file written once. Over the stores that own their connections and the file (Execute), as the release of one is.</summary>
[Tool]
public sealed class ReleaseBlocks(BlockService blocks) : Service<BlockIds, Changed>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(BlockIds input) => input.Ids.Count is 0 or > 500 ? Error.Invalid("invalid", "Choose between one and 500 blocks.") : null;

    protected override async ValueTask<Result<Changed>> Run(Call<BlockIds> c) => new Changed(await blocks.ReleaseManyAsync(c.In.Ids.Distinct().ToList(), c.Ct));
}

/// <summary>Where the settings of protection and of the block lists are saved from their pages: the same rules as every other setting (<see cref="SettingRule"/>: a value that does not pass is refused before anything is written), but only the keys of the area of the page, whoever the form says.</summary>
internal static class AreaSettings
{
    public static (string[] Keys, string?[] Values, Validator Check) Clean(SettingRules rules, SaveSettingsInput input, Func<string, bool> inArea)
    {
        var v = new Validator();
        var keys = new List<string>(); var values = new List<string?>();
        foreach (var change in input.Changes)
        {
            if (!inArea(change.Key) || rules.Find(SettingScope.Instance, change.Key) is not { } rule) { v.Fail(change.Key, Validator.NotValid); continue; }
            if (change.Json is null) { keys.Add(change.Key); values.Add(null); continue; }
            string? stored = null;
            try { using var doc = JsonDocument.Parse(change.Json); stored = rule.Normalize(doc.RootElement.Clone()); }
            catch (JsonException) { /* not JSON at all: the same as a value the rule refuses */ }
            if (stored is null) { v.Fail(change.Key, Validator.NotValid); continue; }
            keys.Add(change.Key); values.Add(stored);
        }
        return ([.. keys], [.. values], v);
    }

    public static async Task WriteAsync(SettingsStore store, string[] keys, string?[] values, CancellationToken ct)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (values[i] is { } json) await store.SetInstanceAsync(keys[i], json, ct);
            else await store.DeleteInstanceAsync(keys[i], ct);
        }
    }
}

/// <summary>Saves the rules of protection, the limiter's numbers and the list of addresses that are exempt (the keys <c>protection.*</c> and <c>guard.*</c> only).</summary>
[Tool]
public sealed class SaveProtectionSettings(SettingRules rules, SettingsStore store, BlockService blocks, Caddy.Proxy.GatewaySource gateways) : Service<SaveSettingsInput, None>
{
    private static bool InArea(string key) => key.StartsWith("protection.", StringComparison.Ordinal) || key.StartsWith("guard.", StringComparison.Ordinal) || key == Caddy.Proxy.ProxySettingRules.Gateways;

    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(SaveSettingsInput input) => AreaSettings.Clean(rules, input, InArea).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<SaveSettingsInput> c)
    {
        var (keys, values, _) = AreaSettings.Clean(rules, c.In, InArea);
        // the list of own addresses never holds a gateway address (a gateway says nothing about who the client is)
        var at = Array.IndexOf(keys, ProtectionSettings.Allow);
        if (at >= 0 && values[at] is { } listJson && JsonSerializer.Deserialize<string[]>(listJson) is { } entries && await gateways.CurrentAsync(c.Ct) is { } known && entries.Any(x => Caddy.Proxy.GatewayEntries.IsGateway(x, known)))
        {
            var refused = new Validator(); refused.Fail(ProtectionSettings.Allow, Caddy.Proxy.GatewayEntries.RefusedCode);
            return refused.Error!;
        }
        await AreaSettings.WriteAsync(store, keys, values, c.Ct);
        if (keys.Contains(ProtectionSettings.GuardTrusted)) await blocks.SyncFileAsync(c.Ct);   // a front proxy is never written as a block: the guard's file is written again
        return new None();
    }
}

/// <summary>Saves the choice of the block lists and of the countries (the keys <c>shield.*</c> only). It goes live with the next apply.</summary>
[Tool]
public sealed class SaveShieldSettings(SettingRules rules, SettingsStore store) : Service<SaveSettingsInput, None>
{
    private static bool InArea(string key) => key.StartsWith("shield.", StringComparison.Ordinal);

    public override ServiceInfo Info => new(Op.Execute, "shield.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(SaveSettingsInput input) => AreaSettings.Clean(rules, input, InArea).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<SaveSettingsInput> c)
    {
        var (keys, values, _) = AreaSettings.Clean(rules, c.In, InArea);
        await AreaSettings.WriteAsync(store, keys, values, c.Ct);
        return new None();
    }
}

/// <summary>One block (the question before "never block this address again" names its address).</summary>
[Tool]
public sealed class ReadBlock(TimeProvider clock) : Service<ById, BlockView>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<BlockView>> Run(Call<ById> c)
    {
        var now = clock.GetUtcNow();
        var rows = await c.Sql.QueryAsync($"select {ProtectionRows.BlockColumns} from blocks where id = $1", r => ProtectionRows.ReadBlock(r, now), c.Ct, c.In.Id);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>
/// Takes one address off the exempt list of the settings (the list is the owner's own, <c>protection.allowlist</c>). The list is read and written again as one value, as 0.x's page did; an address that is not on it is not found. Execute: the settings' store owns its connection
/// and the guard's file is written from it afterwards.
/// </summary>
[Tool]
public sealed class RemoveAllowed(SettingsStore store, BlockService blocks) : Service<AddressIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<AddressIn> c)
    {
        if (AddressRules.Canonical(c.In.Address) is not { } wanted) return Error.NotFound();
        var stored = await store.GetInstanceAsync(c.Ct);
        string[] list;
        try { list = stored.TryGetValue(ProtectionSettings.Allow, out var json) ? JsonSerializer.Deserialize<string[]>(json) ?? [] : []; } catch (JsonException) { list = []; }
        var rest = list.Where(x => AddressRules.Canonical(x) != wanted).ToArray();
        if (rest.Length == list.Length) return Error.NotFound();
        if (rest.Length == 0) await store.DeleteInstanceAsync(ProtectionSettings.Allow, c.Ct);
        else await store.SetInstanceAsync(ProtectionSettings.Allow, JsonSerializer.Serialize(rest), c.Ct);
        await blocks.SyncFileAsync(c.Ct);      // the guard's file is written from the table and the settings
        return new None();
    }
}

/// <summary>
/// Puts one address or network on the exempt list of the settings (<c>protection.allowlist</c>), the add the page of the exceptions lacked on 1.0 (0.x added to it through its generic settings). The whole list passes the setting's own rule (at most fifty, each an address or a
/// network no wider than the rule allows) before it is written; the answer names the field <c>address</c>. An address that is on the list already is not added twice. Execute, like <see cref="RemoveAllowed"/>: the guard's file is written from the settings afterwards.
/// </summary>
[Tool]
public sealed class AddAllowed(SettingRules rules, SettingsStore store, BlockService blocks, Caddy.Proxy.GatewaySource gateways) : Service<AddressIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<AddressIn> c)
    {
        var v = new Validator();
        var wanted = AddressRules.Canonical(c.In.Address?.Trim());
        if (wanted is null) { v.Fail("address", Validator.NotValid); return v.Error!; }
        if (Caddy.Proxy.GatewayEntries.IsGateway(wanted, await gateways.CurrentAsync(c.Ct))) { v.Fail("address", Caddy.Proxy.GatewayEntries.RefusedCode); return v.Error!; }   // a gateway address is never home
        var stored = await store.GetInstanceAsync(c.Ct);
        string[] list;
        try { list = stored.TryGetValue(ProtectionSettings.Allow, out var json) ? JsonSerializer.Deserialize<string[]>(json) ?? [] : []; } catch (JsonException) { list = []; }
        if (list.Any(x => AddressRules.Canonical(x) == wanted)) return new None();
        string? json2 = null;
        if (rules.Find(SettingScope.Instance, ProtectionSettings.Allow) is { } rule)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize<string[]>([.. list, wanted]));
            json2 = rule.Normalize(doc.RootElement.Clone());
        }
        if (json2 is null) { v.Fail("address", list.Length >= 50 ? Validator.TooLong : Validator.NotValid); return v.Error!; }
        await store.SetInstanceAsync(ProtectionSettings.Allow, json2, c.Ct);
        await blocks.SyncFileAsync(c.Ct);
        return new None();
    }
}

/// <summary>The front proxies the guard believes (<c>guard.trustedProxy</c>), as the page of their edit needs them.</summary>
public sealed record FrontProxies(IReadOnlyList<string> Items);

[Tool]
public sealed class ReadFrontProxies(SettingRules rules) : Service<None, FrontProxies>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<FrontProxies>> Run(Call<None> c) =>
        new FrontProxies(ProtectionSettings.Read(await c.Sql.InstanceAsync(rules, c.Ct)).TrustedProxies ?? []);
}

/// <summary>The gateway addresses of the Docker networks (ARCHITECTURE.md, section 13): the ones the app found and the owner's own list, as the page of their edit needs them.</summary>
[Tool]
public sealed class ReadGateways(SettingRules rules, Caddy.Proxy.DockerGateways gateways) : Service<None, GatewayLists>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);

    protected override async ValueTask<Result<GatewayLists>> Run(Call<None> c)
    {
        var stored = await c.Sql.InstanceAsync(rules, c.Ct);
        var own = Caddy.Proxy.ProxySettingRules.Read(stored).Gateways ?? [];
        return new GatewayLists(gateways.Found, own);
    }
}
