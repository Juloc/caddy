using System.Net;
using Base.Data;
using Base.Web.Settings;
using Caddy.Statistics;
using Npgsql;

namespace Caddy.Shield;

/// <summary>
/// Which of the block lists hold an address (ARCHITECTURE.md, section 12). The ranges of each list are kept apart from the merged set the proxy gets (that one cannot say which list a range came from):
/// per list the sorted, merged ranges and a binary search. A list with more than <see cref="MaxRanges"/> ranges is not kept (the fetcher already refuses files over 2 MiB, so a real list never gets there), which bounds the memory.
/// </summary>
public sealed class ListLookup
{
    public const int MaxRanges = 100_000;
    public static readonly ListLookup Empty = new([]);

    private readonly (string Id, bool Enabled, List<IpRange> Ranges)[] _lists;

    /// <param name="lists">Per list: its id, whether the settings have it on, and its ranges (in any order).</param>
    public ListLookup(IEnumerable<(string Id, bool Enabled, IEnumerable<IpRange> Ranges)> lists) =>
        _lists = [.. lists.Select(l => (l.Id, l.Enabled, Nets.Merge(l.Ranges))).Where(l => l.Item3.Count <= MaxRanges)];

    public int Ranges => _lists.Sum(l => l.Ranges.Count);

    /// <summary>
    /// The lists that hold the address: every one that is on and holds it (an address of both DROP and FireHOL is counted for each). When none that is on holds it (the lists changed after the proxy
    /// got its configuration) the ones that are off but stored are asked, so a refusal is not lost; none at all gives an empty answer.
    /// </summary>
    public IReadOnlyList<string> Which(IPAddress ip)
    {
        var on = _lists.Where(l => l.Enabled && Nets.Contains(l.Ranges, ip)).Select(l => l.Id).ToList();
        if (on.Count > 0) return on;
        return [.. _lists.Where(l => !l.Enabled && Nets.Contains(l.Ranges, ip)).Select(l => l.Id)];
    }
}

/// <summary>One hour of refusals of one rule and one list or country: what the table <c>refused_counts</c> holds.</summary>
public sealed record RefusalTally(DateTimeOffset Hour, string Rule, string Key, int Requests);

/// <summary>
/// Counts what the block lists and the country rules refused (the access log shows a marker for each, <see cref="Refusal"/>). The one reader of the access log hands it every cycle's events;
/// it finds the list or the country of each refused client and adds the counts to <c>refused_counts</c> in one statement. The guard's own refusals (rate, block) are already rows of
/// <c>security_events</c> and are not counted here. A failure is logged and never stops the reader (the counts of that cycle are lost, which is the better error: the log position is kept in the reader).
/// </summary>
public sealed class RefusalCounter(NpgsqlDataSource db, SettingsStore settings, ShieldService shield, ILogger<RefusalCounter> log)
{
    public const string Unknown = "??";
    private ListLookup _lookup = ListLookup.Empty; private string _lookupKey = "";
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The hour a time belongs to (UTC).</summary>
    public static DateTimeOffset HourOf(DateTimeOffset at) { var u = at.UtcDateTime; return new DateTimeOffset(u.Year, u.Month, u.Day, u.Hour, 0, 0, TimeSpan.Zero); }

    /// <summary>
    /// Pure: the counts of these events per hour, rule and list or country. A list refusal counts once for every list that holds the address; a country refusal for the address's country,
    /// <see cref="Unknown"/> when the data has none. An event with no or another marker counts for nothing.
    /// </summary>
    public static List<RefusalTally> Tally(IEnumerable<AccessEvent> events, ListLookup lists, Func<string, string?> countryOf)
    {
        var sums = new Dictionary<(DateTimeOffset, string, string), int>();
        void Add(DateTimeOffset hour, string rule, string key) { sums.TryGetValue((hour, rule, key), out var n); sums[(hour, rule, key)] = n + 1; }
        foreach (var e in events)
        {
            if (e.Refused is not (Refusal.List or Refusal.Country)) continue;
            var hour = HourOf(e.At);
            if (e.Refused == Refusal.List)
            {
                if (IPAddress.TryParse(e.Client, out var ip)) foreach (var id in lists.Which(ip)) Add(hour, Refusal.List, id);
            }
            else Add(hour, Refusal.Country, CleanCode(countryOf(e.Client)));
        }
        return [.. sums.Select(x => new RefusalTally(x.Key.Item1, x.Key.Item2, x.Key.Item3, x.Value))];
    }

    private static string CleanCode(string? code) => code is { Length: 2 } && code.All(char.IsAsciiLetterUpper) ? code : Unknown;

    public async Task CountAsync(IReadOnlyList<AccessEvent> events, CancellationToken ct)
    {
        try
        {
            if (!events.Any(e => e.Refused is Refusal.List or Refusal.Country)) return;
            var lists = events.Any(e => e.Refused == Refusal.List) ? await LookupAsync(ct) : ListLookup.Empty;
            if (events.Any(e => e.Refused == Refusal.Country) && CountryLookup.Table.IsEmpty) await shield.LoadCountriesAsync(ct);   // the table is in memory only while something asks for it
            var tally = Tally(events, lists, c => CountryLookup.Of(c));
            if (tally.Count > 0) await AddAsync(tally, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The refused requests of the block lists and countries could not be counted"); }
    }

    /// <summary>Adds the counts to the table: one statement for all rows, existing rows of the same hour grow.</summary>
    public async Task AddAsync(IReadOnlyList<RefusalTally> tally, CancellationToken ct) =>
        await db.ExecAsync("insert into refused_counts (hour, rule, key, requests) select * from unnest($1::timestamptz[], $2::text[], $3::text[], $4::int[]) " +
            "on conflict (hour, rule, key) do update set requests = refused_counts.requests + excluded.requests",
            ct, tally.Select(t => t.Hour).ToArray(), tally.Select(t => t.Rule).ToArray(), tally.Select(t => t.Key).ToArray(), tally.Select(t => t.Requests).ToArray());

    /// <summary>The lookup for the lists as stored now: rebuilt only when a list's data or the choice of lists changed (two small statements otherwise).</summary>
    private async Task<ListLookup> LookupAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var on = ShieldService.ChoiceFrom(await settings.GetInstanceAsync(ct)).Lists;
            var rows = await db.QueryAsync("select source, coalesce(digest, '') from shield_lists where source <> 'dbip' and network_count > 0 order by source", r => (Id: r.GetString(0), Digest: r.GetString(1)), ct);
            var key = string.Join('|', rows.Select(r => r.Id + ":" + r.Digest + ":" + (on.Contains(r.Id) ? "1" : "0")));
            if (key == _lookupKey) return _lookup;
            var built = new List<(string, bool, IEnumerable<IpRange>)>();
            foreach (var (id, _) in rows)
            {
                var text = await db.ScalarAsync<string>("select networks from shield_lists where source = $1", ct, id) ?? "";
                built.Add((id, on.Contains(id), text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Nets.ParseNetwork).Where(r => r is not null).Select(r => r!.Value).ToList()));
            }
            _lookup = new ListLookup(built); _lookupKey = key;
            return _lookup;
        }
        finally { _gate.Release(); }
    }
}
