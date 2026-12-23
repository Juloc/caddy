using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Proxy;
using Caddy.Shield;
using Caddy.Statistics;

namespace Caddy.Services;

// The services behind the overview (1.0 pilot, group C). What lives in PostgreSQL is ONE read on the request's connection (a batch: one trip). What lives in memory (today's numbers of the access log, the proxy's cached status) is an Execute service:
// it opens no connection, and the page budget does not see it. The head asks the proxy (outside), so it is a part of the page, never part of its request.

public sealed record OverviewCert(string Subject, string State, DateTimeOffset? NotAfter);
public sealed record OverviewJob(string FullName, string State, string? LastValue, DateTimeOffset? LastRunAt, Guid DomainId = default);
/// <param name="Country">The country of the address, from the table in memory; null while that is not loaded or the address has none.</param>
public sealed record OverviewBlock(Guid Id, string Address, string Reason, DateTimeOffset ExpiresAt, string Source = "manual", string? Rule = null, int[]? RuleNumbers = null, string? Country = null);

/// <summary>What the tiles below the head and the feed of changes show, with the numbers the menu's badges are made of.</summary>
public sealed record OverviewData(
    IReadOnlyList<Revision> Recent,
    int CertsDelivered, int CertsExpiring, int CertsCritical, int CertsMissing, IReadOnlyList<OverviewCert> CertsNext,
    IReadOnlyList<OverviewJob> Jobs, int JobsTrouble, int JobsTotal,
    int ActiveBlocks, int NewBlocks, int TurnedAway, IReadOnlyList<int> TurnedAwayHours, IReadOnlyList<OverviewBlock> LastBlocks)
{
    /// <summary>Every certificate that runs out or has run out, the soonest first (the rows that need a person).</summary>
    public IReadOnlyList<OverviewCert> CertsSoon { get; init; } = [];

    /// <summary>How many of <see cref="CertsExpiring"/> have run out already.</summary>
    public int CertsExpired { get; init; }

    /// <summary>A job that needs a look (what the proxy status counts as DDNS trouble).</summary>
    public static bool InTrouble(string state) => state is "uncertain" or "flapping" or "stopped" or "changed_elsewhere" or "error";
}

/// <summary>The recent changes, the certificates, the DDNS jobs and the protection numbers of the overview: one trip for all of it, nothing per row.</summary>
[Tool(Main = true)]
public sealed class ReadOverview(TimeProvider clock, Caddy.Live.MenuCounts menu) : Service<None, OverviewData>
{
    public const int RecentCount = 7, RowsShown = 5, CertsListed = RowsShown, JobsListed = 8, BlocksListed = RowsShown, CertRows = 2000;

    /// <summary>The statements behind the menu's badges (<see cref="Caddy.Live.MenuCounts"/> asks the same).</summary>
    internal const string JobCountsSql = "select count(*), count(*) filter (where state in ('uncertain', 'flapping', 'stopped', 'changed_elsewhere', 'error')) from ddns_jobs",
        BlockCountsSql = "select count(*), count(*) filter (where created_at > $2) from blocks where released_at is null and expires_at > $1";

    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);   // the last blocks hold addresses

    protected override async ValueTask<Result<OverviewData>> Run(Call<None> c)
    {
        var now = clock.GetUtcNow();
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var batch = c.Sql.Batch();
        var recent = batch.Add($"select {RevisionRows.Columns} from revisions order by id desc limit {RecentCount}", RevisionRows.Read);
        var certs = batch.Add($"select {DomainQueries.CertColumns} from certificate_checks c order by c.subject limit {CertRows}", DomainQueries.Cert);
        var settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        var jobs = batch.Add($"select d.name, j.name, j.state, j.last_value, j.last_run_at, d.id from ddns_jobs j join domains d on d.id = j.domain_id order by (j.state in ('uncertain', 'flapping', 'stopped', 'changed_elsewhere', 'error')) desc, d.name, j.name, j.record_type limit {JobsListed}",
            r => (Domain: r.GetString(0), Name: r.GetString(1), State: r.GetString(2), Last: r.TextOrNull(3), At: r.IsDBNull(4) ? (DateTimeOffset?)null : r.Time(4), DomainId: r.GetGuid(5)));
        var jobCounts = batch.Add(JobCountsSql, r => ((int)r.GetInt64(0), (int)r.GetInt64(1)));
        var blocks = batch.Add(BlockCountsSql, r => ((int)r.GetInt64(0), (int)r.GetInt64(1)), now, now.AddHours(-24));
        var last = batch.Add($"select id, address::text, reason, expires_at, source, rule, rule_numbers from blocks where released_at is null and expires_at > $1 order by created_at desc limit {BlocksListed}",
            r => new OverviewBlock(r.GetGuid(0), Host(r.GetString(1)), r.GetString(2), r.Time(3), r.GetString(4), r.TextOrNull(5), r.GetFieldValue<int[]>(6), CountryLookup.Of(r.GetString(1))), now);
        // "turned away today" is what Protection counts as "Refused: blocked" plus the rate limit: the guard's events (rate, block, block file) and what the block lists and countries refused (refused_counts)
        var away = batch.Add("select extract(hour from at)::int, count(*)::int from security_events where at >= $1 and kind in ('rate_limit', 'blocked', 'list_block') group by 1",
            r => (Hour: r.GetInt32(0), All: r.GetInt32(1)), day);
        var awayCounted = batch.Add("select extract(hour from hour)::int, sum(requests)::int from refused_counts where hour >= $1 group by 1", r => (Hour: r.GetInt32(0), All: r.GetInt32(1)), day);
        await batch.RunAsync(c.Ct);

        var (warn, critical) = DomainQueries.Days(settings.Items);
        var rows = certs.Items.Select(x => DomainQueries.Row(x, now, warn, critical)).ToList();
        var soon = rows.Where(r => r.State is CertificateRules.Warning or CertificateRules.Critical or CertificateRules.Expired).ToList();
        var next = soon.Concat(rows.Where(r => r.State == CertificateRules.Ok)).Where(r => r.NotAfter is not null).OrderBy(r => r.NotAfter).ThenBy(r => r.Subject, StringComparer.Ordinal).Take(CertsListed)
            .Select(r => new OverviewCert(r.Subject, r.State, r.NotAfter)).ToList();
        var hours = new int[24];
        foreach (var a in away.Items.Concat(awayCounted.Items)) if (a.Hour is >= 0 and < 24) hours[a.Hour] += a.All;
        var data = new OverviewData([.. recent.Items], rows.Count(r => r.State != CertificateRules.Missing), soon.Count, rows.Count(r => r.State is CertificateRules.Critical or CertificateRules.Expired), rows.Count(r => r.State == CertificateRules.Missing), next,
            [.. jobs.Items.Select(j => new OverviewJob(Caddy.Dns.DnsRules.FullName(j.Domain, j.Name), j.State, j.Last, j.At, j.DomainId))], jobCounts.Items[0].Item2, jobCounts.Items[0].Item1,
            blocks.Items[0].Item1, blocks.Items[0].Item2, hours.Sum(), hours, last.Items)
        { CertsExpired = soon.Count(r => r.State == CertificateRules.Expired), CertsSoon = [.. soon.Where(r => r.NotAfter is not null).OrderBy(r => r.NotAfter).ThenBy(r => r.Subject, StringComparer.Ordinal).Take(JobsListed).Select(r => new OverviewCert(r.Subject, r.State, r.NotAfter))] };
        menu.Update(data);      // the menu's badges keep what this read found (memory only)
        return data;
    }

    private static string Host(string inet) => inet.Contains('/') ? inet[..inet.IndexOf('/')] : inet;
}

/// <summary>Today's numbers of the access log, from memory: the requests, the share of errors, the hours so far and the three busiest hosts. The first call of a day loads them from the statistics file once; no PostgreSQL.</summary>
public sealed record TodayNumbers(long Requests, double ErrorRate, IReadOnlyList<long> Hours, IReadOnlyList<TodayCounters.HostCount> Hosts, IReadOnlyList<TodayCounters.HostHours> Series);

[Tool]
public sealed class ReadTodayNumbers(AccessLogReader reader) : Service<None, TodayNumbers>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin) { ForeignText = true };   // host names

    protected override async ValueTask<Result<TodayNumbers>> Run(Call<None> c)
    {
        await reader.EnsureTodayAsync(c.Ct);
        var today = reader.Today.Snapshot();
        var top = reader.Today.TopHosts(ReadOverview.RowsShown);
        return new TodayNumbers(today.Requests, today.ErrorRate, today.Hours, top, reader.Today.HoursOf(top));
    }
}

/// <param name="CachedOnly">Only what is in memory and still good: the answer has no view when a look would have to ask the proxy.</param>
public sealed record HeadIn(bool CachedOnly = false);

/// <summary>A route that does not answer: its host, its target and since when.</summary>
public sealed record DownRoute(Guid Id, string Host, string Target, DateTimeOffset? Since);

/// <param name="Probed">How many routes have an answer by now, a good or a bad one (the head says the share that answers); one that was not asked yet does not count.</param>
public sealed record HeadAnswer(ProxyLiveView? View, IReadOnlyList<DownRoute> Down, int Probed = 0);

/// <summary>The head of the overview: what the proxy says now (the live view, kept in memory and rebuilt only when something changed, once in five minutes at the least: one look at the proxy and a few statements when it is rebuilt).</summary>
[NoTool("covered by read_overview and read_proxy_status")]
public sealed class ReadHead(ProxyLive live, TargetView targets) : Service<HeadIn, HeadAnswer>
{
    // stopgap: belongs in base (CODE-07) (finding 20): a read that may call something outside; the stores behind the live view open their own connections, so this is Execute.
    public override ServiceInfo Info => new(Op.Execute, "proxy.read", Area.Admin);

    protected override async ValueTask<Result<HeadAnswer>> Run(Call<HeadIn> c)
    {
        var view = c.In.CachedOnly ? live.Peek() : await live.CurrentAsync(c.Ct);
        var states = targets.States();
        var down = states.Where(s => s.Status.State == TargetState.Down).OrderBy(s => s.Route.Host, StringComparer.Ordinal)
            .Select(s => new DownRoute(s.Route.Id, s.Route.Host, s.Route.Target, s.Status.Since)).ToList();
        return new HeadAnswer(view, down, states.Count(s => s.Status.State != TargetState.Unknown));
    }
}

/// <summary>"Check again": the live view of the proxy is thrown away, so the next look asks the proxy.</summary>
[Tool]
public sealed class RecheckProxy(ProxyLive live) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read", Area.Admin) { GoesOut = false };

    protected override ValueTask<Result<None>> Run(Call<None> c)
    {
        live.Touch();
        return ValueTask.FromResult<Result<None>>(default(None));
    }
}

/// <summary>The state the widget "Proxy status" shows: how many targets are asked, the hosts that do not answer and the certificates that run out (expired, or in the page's warning state), the most urgent first.</summary>
public sealed record StatusWidgetData(int Targets, IReadOnlyList<string> Down, IReadOnlyList<StatusCert> Certs);

public sealed record StatusCert(string Subject, int DaysLeft, bool Expired);

/// <summary>The data of the widget at <c>/widgets/status</c>: the target view (memory) and the stored certificate checks (one batch, one trip, like the overview); host names only, no address.</summary>
[NoTool("the state of the widget tile; the overview reads cover it")]
public sealed class ReadStatusWidget(TargetView targets, TimeProvider clock) : Service<None, StatusWidgetData>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);   // host names

    protected override async ValueTask<Result<StatusWidgetData>> Run(Call<None> c)
    {
        var now = clock.GetUtcNow();
        var batch = c.Sql.Batch();
        var certs = batch.Add($"select {DomainQueries.CertColumns} from certificate_checks c order by c.subject limit {ReadOverview.CertRows}", DomainQueries.Cert);
        var settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        await batch.RunAsync(c.Ct);
        var (warn, critical) = DomainQueries.Days(settings.Items);
        var trouble = certs.Items.Select(x => DomainQueries.Row(x, now, warn, critical))
            .Where(r => r.State is CertificateRules.Warning or CertificateRules.Critical or CertificateRules.Expired && r.NotAfter is not null)
            .OrderBy(r => r.NotAfter).ThenBy(r => r.Subject, StringComparer.Ordinal)
            .Select(r => new StatusCert(r.Subject, Math.Max(0, r.DaysLeft ?? 0), r.State == CertificateRules.Expired)).ToList();
        var states = targets.States();
        var down = states.Where(s => s.Status.State == TargetState.Down).Select(s => s.Route.Host).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new StatusWidgetData(states.Count, down, trouble);
    }
}
