using System.Text.Json.Serialization;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;
using Npgsql;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The domains, written the way 1.0 wants it (the pages of group A): a read is a read service on the request's one read connection with all its statements in ONE trip, a change is a write service in a transaction of its own. The statements are
// the ones of the 0.x store (ProxyStore keeps its copies for the background services and the apply). A call to the proxy or to a provider is never in here: the certificate check and the DDNS preview are Execute services in ProxyServices.cs and DnsServices.cs.

/// <summary>
/// One row of the list of domains: the domain, the label of its provider, how many routes and jobs it has, the certificate of it that runs out first, how many of its targets do not answer, and its first hosts with the state of their targets.
/// The certificates and DynDNS jobs (for the cards of the page) are not part of the tool's answer; the jobs are read only for a person who may read DNS.
/// </summary>
public sealed record DomainRow(DomainData Domain, string? ProviderLabel, int Routes, int Jobs, CertificateRow? Soonest, int Down = 0, IReadOnlyList<DomainHost>? Hosts = null,
    [property: JsonIgnore] IReadOnlyList<CertificateRow>? Certs = null, [property: JsonIgnore] IReadOnlyList<DdnsJob>? Ddns = null);

/// <summary>One host of a domain in the list of domains: the route behind it, its label (empty for the domain itself) and path, and whether its target answers.</summary>
public sealed record DomainHost(Guid RouteId, string Label, string Path, TargetStatus Target, [property: JsonIgnore] RouteData? Route = null);

public sealed record DomainList(Page<DomainRow> Domains);

/// <summary>The domain a page of it shows at its head: the domain itself, its provider, the counts of its parts, the DDNS address, its certificate that runs out first, and the domain above it when its names live in that zone.</summary>
public sealed record DomainHead(DomainData Domain, string? ProviderLabel, int Routes, int Jobs, string? DdnsValue, CertificateRow? Soonest, DomainRef? Parent);

public sealed record DomainRef(Guid Id, string Name);

internal static class DomainQueries
{
    public const string Columns = "d.id, d.name, d.cert_plan, d.cover_apex, d.challenge, d.dns_provider_id, d.enabled, d.extra_wildcards";
    public const string CertColumns = "c.subject, c.issuer, c.not_before, c.not_after, c.names, c.error, c.checked_at";
    public const string SettingsSql = "select key, value::text from instance_settings where key in ('cert.warnDays', 'cert.criticalDays')";

    public static DomainData Domain(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.GetFieldValue<string[]>(7));

    public sealed record Stored(string Subject, string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, string[] Names, string? Error, DateTimeOffset CheckedAt);

    public static Stored Cert(NpgsqlDataReader r) => new(r.GetString(0), r.TextOrNull(1), r.IsDBNull(2) ? null : r.Time(2), r.IsDBNull(3) ? null : r.Time(3), r.GetFieldValue<string[]>(4), r.TextOrNull(5), r.Time(6));

    public static (string Key, string Value) Setting(NpgsqlDataReader r) => (r.GetString(0), r.GetString(1));

    public static (int Warn, int Critical) Days(IEnumerable<(string Key, string Value)> rows)
    {
        int warn = ProxySettingRules.DefaultWarnDays, critical = ProxySettingRules.DefaultCriticalDays;
        foreach (var (key, value) in rows)
        {
            if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) continue;
            if (key == ProxySettingRules.CertWarnDays) warn = n; else if (key == ProxySettingRules.CertCriticalDays) critical = n;
        }
        return (warn, critical);
    }

    /// <summary>The row of the certificate list for what the proxy served at the last check: the same rules as the certificate list of 0.x (CertificateService.ListAsync).</summary>
    public static CertificateRow Row(Stored c, DateTimeOffset now, int warn, int critical)
    {
        var state = CertificateRules.State(new CertificateInfo(c.Issuer, c.NotBefore, c.NotAfter, c.Names, c.Error), c.Subject, now, warn, critical);
        var show = state != CertificateRules.Missing;
        return new CertificateRow(c.Subject, show ? c.Names : [], state, show ? c.Issuer : null, show ? c.NotBefore : null, show ? c.NotAfter : null, show ? CertificateRules.DaysLeft(c.NotAfter, now) : null, c.Error, c.CheckedAt);
    }

    /// <summary>A certificate belongs to a domain when its subject is the name, a wildcard of it or a name below it (as the 0.x list filtered).</summary>
    public static bool Under(string domain, string subject) => subject == domain || subject.EndsWith("." + domain, StringComparison.Ordinal);

    /// <summary>The certificate that runs out first, among those that cover their name and have a date.</summary>
    public static CertificateRow? Soonest(IEnumerable<CertificateRow> rows) =>
        rows.Where(r => r.State != CertificateRules.Missing && r.DaysLeft is not null).OrderBy(r => r.DaysLeft).ThenBy(r => r.Subject, StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>The statements behind the head of a domain's page, added to the batch of the page's own read: one trip for the head and for what the page shows besides.</summary>
internal sealed class HeadQuery
{
    private SqlBatch.Rows<(DomainData Domain, string? Label)> _domain = null!;
    private SqlBatch.Rows<(int Routes, int Jobs)> _counts = null!;
    private SqlBatch.Rows<string> _ddns = null!;
    private SqlBatch.Rows<DomainQueries.Stored> _certs = null!;
    private SqlBatch.Rows<(string Key, string Value)> _settings = null!;
    private SqlBatch.Rows<DomainRef> _parent = null!;

    public static HeadQuery Add(SqlBatch batch, Guid id)
    {
        var q = new HeadQuery();
        q._domain = batch.Add($"select {DomainQueries.Columns}, p.label from domains d left join dns_providers p on p.id = d.dns_provider_id where d.id = $1", r => (DomainQueries.Domain(r), r.TextOrNull(8)), id);
        q._counts = batch.Add("select (select count(*) from routes where domain_id = $1), (select count(*) from ddns_jobs where domain_id = $1)", r => ((int)r.GetInt64(0), (int)r.GetInt64(1)), id);
        q._ddns = batch.Add("select last_value from ddns_jobs where domain_id = $1 and last_value is not null order by name, record_type limit 1", r => r.GetString(0), id);
        q._certs = batch.Add($"select {DomainQueries.CertColumns} from certificate_checks c where exists (select 1 from domains d where d.id = $1 and (c.subject = d.name or right(c.subject, length(d.name) + 1) = '.' || d.name)) order by c.subject", DomainQueries.Cert, id);
        q._settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        q._parent = batch.Add("select p.id, p.name from domains d join domains p on p.id <> d.id and right(d.name, length(p.name) + 1) = '.' || p.name where d.id = $1 order by length(p.name) desc limit 1", r => new DomainRef(r.GetGuid(0), r.GetString(1)), id);
        return q;
    }

    /// <summary>The stored certificate checks of the domain, as the list shows them.</summary>
    public IReadOnlyList<CertificateRow> Certs(DateTimeOffset now)
    {
        var (warn, critical) = DomainQueries.Days(_settings.Items);
        return [.. _certs.Items.Select(c => DomainQueries.Row(c, now, warn, critical))];
    }

    public DomainHead? Build(DateTimeOffset now)
    {
        if (_domain.Items.Count == 0) return null;
        var (domain, label) = _domain.Items[0];
        var (routes, jobs) = _counts.Items[0];
        return new DomainHead(domain, label, routes, jobs, _ddns.Items.FirstOrDefault(), DomainQueries.Soonest(Certs(now)), _parent.Items.FirstOrDefault());
    }
}

/// <summary>The list of domains by name, twenty-five to a page: each row with the label of its provider, its routes, its jobs and the certificate of it that runs out first. All of it in ONE trip, none per row.</summary>
[Tool(Main = true)]
public sealed class ReadDomainList(TimeProvider clock, TargetView targets, Permissions permissions) : Service<PageIn, DomainList>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    /// <summary>The hosts a domain shows in the list; the rest is on its own page and in the list of routes.</summary>
    public const int HostsShown = 6;

    /// <summary>The certificates a card of the list shows.</summary>
    public const int CertsShown = 6;

    /// <summary>The DynDNS jobs a card of the list shows.</summary>
    public const int DdnsShown = 6;

    private const string Ids = "select id from domains where $1::text is null or name > $1 order by name limit $2";

    protected override async ValueTask<Result<DomainList>> Run(Call<PageIn> c)
    {
        var page = c.In.Request;
        var after = Cursor.TryDecode(page.Cursor, 1, out var parts) ? parts[0] : null;
        object?[] args = [after, page.Limit + 1];
        var batch = c.Sql.Batch();
        var domains = batch.Add($"select {DomainQueries.Columns}, p.label from domains d left join dns_providers p on p.id = d.dns_provider_id where d.id in ({Ids}) order by d.name", r => (DomainQueries.Domain(r), r.TextOrNull(8)), args);
        // the counts and the first hosts of each domain are one statement: the domain itself, then its subdomains by name; which targets do not answer is known in memory, its ids go in
        var routes = batch.Add($"select domain_id, count(*), count(*) filter (where enabled and id = any($3::uuid[])) from routes where domain_id in ({Ids}) group by domain_id", r => (r.GetGuid(0), ((int)r.GetInt64(1), (int)r.GetInt64(2))), [.. args, targets.DownIds().ToArray()]);
        var hosts = batch.Add($"""
            select {ProxyStore.RouteColumns} from (
              select r.*, row_number() over (partition by r.domain_id order by r.label <> '', r.label = '*', r.label, r.path_prefix, r.position, r.id) as n from routes r where r.domain_id in ({Ids})) x
            where n <= {HostsShown} order by domain_id, n
            """, ProxyStore.ReadRoute, args);
        var jobs = batch.Add($"select domain_id, count(*) from ddns_jobs where domain_id in ({Ids}) group by domain_id", r => (r.GetGuid(0), (int)r.GetInt64(1)), args);
        var certs = batch.Add($"select {DomainQueries.CertColumns} from certificate_checks c where exists (select 1 from domains d where d.id in ({Ids}) and (c.subject = d.name or right(c.subject, length(d.name) + 1) = '.' || d.name))", DomainQueries.Cert, args);
        var settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        // the DynDNS jobs need their own right (dns.read), as on the page of a domain
        var ddns = permissions.Has(c.Caller.Role, "dns.read") ? batch.Add($"""
            select {DdnsStore.Columns} from (select *, row_number() over (partition by domain_id order by name, record_type) as n from ddns_jobs where domain_id in ({Ids})) j
            join domains d on d.id = j.domain_id where j.n <= {DdnsShown} order by j.domain_id, j.name, j.record_type
            """, DdnsStore.Read, args) : null;
        await batch.RunAsync(c.Ct);
        var now = clock.GetUtcNow();
        var (warn, critical) = DomainQueries.Days(settings.Items);
        var ddnsOf = ddns?.Items.ToLookup(x => x.DomainId);
        var rows = certs.Items.Select(x => DomainQueries.Row(x, now, warn, critical)).ToList();
        var routeCount = routes.Items.ToDictionary(x => x.Item1, x => x.Item2);
        var hostsOf = hosts.Items.ToLookup(x => x.DomainId);
        DomainHost[] First(DomainData d) => [.. hostsOf[d.Id].Select(x => new DomainHost(x.Id, x.Label, x.PathPrefix, targets.Of(x, x.Label.Length == 0 ? d.Name : x.Label + "." + d.Name, d.Enabled), x))];
        var jobCount = jobs.Items.ToDictionary(x => x.Item1, x => x.Item2);
        var list = domains.Items.Select(d => new DomainRow(d.Item1, d.Item2, routeCount.GetValueOrDefault(d.Item1.Id).Item1, jobCount.GetValueOrDefault(d.Item1.Id), DomainQueries.Soonest(rows.Where(r => DomainQueries.Under(d.Item1.Name, r.Subject))),
            routeCount.GetValueOrDefault(d.Item1.Id).Item2, First(d.Item1),
            [.. rows.Where(r => DomainQueries.Under(d.Item1.Name, r.Subject)).OrderBy(r => r.Subject, StringComparer.Ordinal).Take(CertsShown)], ddnsOf is null ? null : [.. ddnsOf[d.Item1.Id]])).ToList();
        return new DomainList(Page<DomainRow>.From(list, page.Limit, r => Cursor.Encode(r.Domain.Name)));
    }
}

/// <summary>The head of one domain's page (the edit page and the tabs that need nothing else).</summary>
[Tool]
public sealed class ReadDomain(TimeProvider clock) : Service<ById, DomainHead>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    protected override async ValueTask<Result<DomainHead>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        await batch.RunAsync(c.Ct);
        return head.Build(clock.GetUtcNow()) is { } built ? built : Error.NotFound();
    }
}

public sealed record DomainCerts(DomainHead Head, IReadOnlyList<CertificateRow> Certs);

/// <summary>
/// The certificates of one domain: every name the plan and the routes of the domain need a certificate of its own for (the wildcard, the apex, the extra wildcards, a route's own name), with what the proxy served at the last check. The names are worked
/// out by the builder's own rule from the domain and its routes (ConfigBuilder.ManagedNames); no proxy is asked, the checks are stored.
/// </summary>
[Tool]
public sealed class ReadDomainCerts(TimeProvider clock) : Service<ById, DomainCerts>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    /// <summary>A domain with more routes than this shows the certificates of the first ones (the list is a view, the proxy builds from all of them).</summary>
    private const int RoutesRead = 2000;

    protected override async ValueTask<Result<DomainCerts>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        var routes = batch.Add($"select {ProxyStore.RouteColumns} from routes where domain_id = $1 and enabled order by id limit {RoutesRead}", ProxyStore.ReadRoute, c.In.Id);
        await batch.RunAsync(c.Ct);
        var now = clock.GetUtcNow();
        if (head.Build(now) is not { } built) return Error.NotFound();
        var stored = head.Certs(now).ToDictionary(x => x.Subject);
        var names = ConfigBuilder.ManagedNames(new Snapshot([], [built.Domain], routes.Items));
        var rows = names.Select(n => stored.TryGetValue(n, out var row) ? row : new CertificateRow(n, [], CertificateRules.Missing, null, null, null, null, null, null)).ToList();
        return new DomainCerts(built, rows);
    }
}

public sealed record DomainRoutes(DomainHead Head, Page<RouteData> Routes);

/// <summary>The routes of one domain by label and path, fifty to a page (the tab "Routes" of the domain page; the routes themselves are edited on their own pages).</summary>
[Tool]
public sealed class ReadDomainRoutes(TimeProvider clock) : Service<DomainPageIn, DomainRoutes>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    protected override async ValueTask<Result<DomainRoutes>> Run(Call<DomainPageIn> c)
    {
        var page = PageRequest.From(c.In.Limit, c.In.Cursor);
        var key = Cursor.TryDecode(page.Cursor, 3, out var parts) && Guid.TryParse(parts[2], out var after) ? (Label: parts[0], Path: parts[1], Id: after) : (Label: (string?)null, Path: (string?)null, Id: Guid.Empty);
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        var routes = batch.Add($"select {ProxyStore.RouteColumns} from routes where domain_id = $1 and ($2::text is null or (label, path_prefix, id) > ($2, $3, $4)) order by label, path_prefix, id limit $5", ProxyStore.ReadRoute, c.In.Id, key.Label, key.Path, key.Id, page.Limit + 1);
        await batch.RunAsync(c.Ct);
        return head.Build(clock.GetUtcNow()) is { } built
            ? new DomainRoutes(built, Page<RouteData>.From(routes.Items, page.Limit, r => Cursor.Encode(r.Label, r.PathPrefix, r.Id.ToString())))
            : Error.NotFound();
    }
}

// ---------- changes

/// <summary>The providers a domain's check is made against: only the one the request names (the check looks for no other).</summary>
internal static class DomainWrites
{
    public static async ValueTask<IReadOnlyList<ProviderData>> ProvidersAsync(SqlTx tx, Guid? id, CancellationToken ct) =>
        id is null ? [] : await tx.QueryAsync("select id, kind, label, customer_number, endpoint, length(secret_box) > 0 from dns_providers where id = $1",
            r => new ProviderData(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)), ct, id.Value);
}

[Tool]
public sealed class CreateDomain : Service<DomainRequest, DomainData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { GoesOut = false };

    protected override async ValueTask<Result<DomainData>> Run(Call<DomainRequest> c)
    {
        var (domain, error) = DomainInput.Check(Guid.Empty, c.In, await DomainWrites.ProvidersAsync(c.Tx, c.In.DnsProviderId, c.Ct));
        if (error is not null) return error;
        var id = Ids.New();
        try
        {
            var rows = await c.Tx.QueryAsync($"insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards) values ($1, $2, $3, $4, $5, $6, $7, $8) returning {DomainQueries.Columns.Replace("d.", "")}",
                DomainQueries.Domain, c.Ct, id, domain!.Name, domain.CertPlan, domain.CoverApex, domain.Challenge, domain.DnsProviderId, domain.Enabled, domain.Extra.ToArray());
            return rows[0];
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("domain.name_taken", "This domain exists."); }
    }
}

[Tool]
public sealed class UpdateDomain : Service<DomainRequest, DomainData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(DomainRequest input) => input.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<DomainData>> Run(Call<DomainRequest> c)
    {
        var (domain, error) = DomainInput.Check(c.In.Id!.Value, c.In, await DomainWrites.ProvidersAsync(c.Tx, c.In.DnsProviderId, c.Ct));
        if (error is not null) return error;
        try
        {
            var rows = await c.Tx.QueryAsync($"update domains set name = $2, cert_plan = $3, cover_apex = $4, challenge = $5, dns_provider_id = $6, enabled = $7, extra_wildcards = $8 where id = $1 returning {DomainQueries.Columns.Replace("d.", "")}",
                DomainQueries.Domain, c.Ct, domain!.Id, domain.Name, domain.CertPlan, domain.CoverApex, domain.Challenge, domain.DnsProviderId, domain.Enabled, domain.Extra.ToArray());
            return rows.Count == 1 ? rows[0] : Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("domain.name_taken", "This domain exists."); }
    }
}

public sealed record EnabledChange(Guid Id, bool Enabled);

/// <summary>Switches a domain off or on and changes nothing else (the button of the edit page): its routes then stay out of, or go into, the next apply.</summary>
[Tool]
public sealed class SetDomainEnabled : Service<EnabledChange, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<EnabledChange> c) =>
        await c.Tx.ExecAsync("update domains set enabled = $2 where id = $1", c.Ct, c.In.Id, c.In.Enabled) == 1 ? default(None) : Error.NotFound();
}

[Tool]
public sealed class DeleteDomain : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        try { return await c.Tx.ExecAsync("delete from domains where id = $1", c.Ct, c.In.Id) == 1 ? default(None) : Error.NotFound(); }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return Error.Conflict("domain.in_use", "Routes use this domain."); }
    }
}
