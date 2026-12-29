using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Proxy;
using Npgsql;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The routes and the history of applies written the way 1.0 wants it (the services of the routes' pages): a read is a read service on the request's one read connection, a change a write service in a transaction of its own. What 0.x did
// with its own connections in ProxyStore stays there for the background services and the apply; the statements below are the same ones. The one call outside (Caddy's adapter for a custom route) is its own Execute service, so no
// transaction is open while it waits.

/// <summary>The statements behind the list of routes: ONE statement for a page (the rows with their domain, the count of the domain, the app that made the route, the certificate that serves it and the twin in the live revision) and a second for what the bar above needs.</summary>
internal static class RouteRows
{
    public const int PerPage = 20;   // about 3.2 kB a row (a switch form with its token, the keys, the two lines of a card): twenty rows and the shell stay under the 100 kB of the budget

    /// <summary>The columns of a route with the alias <c>r</c>, in the order <see cref="ProxyStore.ReadRoute"/> reads them.</summary>
    internal static readonly string Cols = string.Join(", ", ProxyStore.RouteColumns.Split(", ").Select(c => "r." + c));

    private const string Host = "(case when r.label = '' then d.name else r.label || '.' || d.name end)";

    /// <summary>The days the certificate of a route's host has left (a host route only; null when none serves it), for the aliases <c>r</c> (route) and <c>d</c> (domain): the list and the panel read it with this one text.</summary>
    public const string CertDaysSql = $"""
        case when r.path_prefix = '/' then
                 (select floor(extract(epoch from c.not_after - now()) / 86400)::int from certificate_checks c
                  where c.error is null and c.not_after is not null and c.subject = any(c.names)
                    and c.subject in ({Host}, '*.' || regexp_replace({Host}, '^[^.]*\.', ''))
                  order by (c.subject = {Host}) desc limit 1) end
        """;

    /// <summary>
    /// The tree order of a domain: the domain's own host first (with its paths), then its subdomains by name ("*" last), each host followed by its paths. A domain without a route is one row of its own (the list without a search or a filter shows it).
    /// The key of the order (<c>d_name, lk, s_label, pk, s_path, s_id</c>) is also the cursor. $1 search, $2 filters (a route that fits one of them), $3 the ids of the filters "waits" and "does not answer", $4 to $9 the cursor, $10 the limit, $11 the domains.
    /// </summary>
    public static readonly string Window = $"""
        with cnt as (select domain_id, count(*)::int as n from routes group by domain_id),
             live as materialized (select e.elem ->> 'id' as id, e.elem from proxy_state ps join revisions rv on rv.id = ps.live_revision_id and rv.kind <> 'adopt',
                                   jsonb_array_elements(rv.data -> 'routes') as e(elem) where ps.id = 1),
             open_live as materialized ({RoutePending.OpenLiveSql}),
             k as (
               -- the page first, by the keys alone: what the rows need besides is looked up for these rows only
               select r.id as rid, d.id as did, d.name as d_name,
                      case when r.id is null then 0 when r.label = '' then 1 when r.label = '*' then 3 else 2 end as lk,
                      coalesce(r.label, '') as s_label, case when r.path_prefix = '/' then 0 else 1 end as pk, coalesce(r.path_prefix, '') as s_path, coalesce(r.id::text, '') as s_id
               from domains d
               left join routes r on r.domain_id = d.id
               where (r.id is not null or ($1::text is null and $2::text is null))
                 and ($1::text is null or strpos(lower({Host} || r.path_prefix), lower($1)) > 0
                      or strpos(lower(coalesce(r.upstream_host, '') || ':' || coalesce(r.upstream_port::text, '')), lower($1)) > 0
                      or strpos(lower(coalesce(r.redirect_target, '')), lower($1)) > 0)
                 and ($2::text[] is null or ('login' = any($2::text[]) and r.protected) or ('apps' = any($2::text[]) and r.made_by is not null) or ('home' = any($2::text[]) and r.home_only) or ('off' = any($2::text[]) and (not r.enabled or not d.enabled)) or r.id = any($3::uuid[]))
                 and ($11::text[] is null or d.name = any($11)))
        select {Cols}, d.id as d_id, d.name as d_name, d.enabled as d_on, coalesce(cnt.n, 0) as d_n, g.label as made_label,
               (r.id is not null and not r.removal_asked and (r.made_by is null or coalesce(g.enabled, false))) as eligible,
               {CertDaysSql} as cert_days,
               w.lk, w.s_label, w.pk, w.s_path, w.s_id, live.elem::text as live_json,
               {RoutePending.StillOpenSql("open_live")} as still_open
        from (select * from k
              where $4::text is null or (d_name, lk, s_label, pk, s_path, s_id) > ($4, $5::int, $6, $7::int, $8, $9)
              order by d_name, lk, s_label, pk, s_path, s_id
              limit $10) w
        join domains d on d.id = w.did
        left join routes r on r.id = w.rid
        left join cnt on cnt.domain_id = d.id
        left join app_grants g on g.id = r.made_by
        left join live on live.id = w.s_id
        order by w.d_name, w.lk, w.s_label, w.pk, w.s_path, w.s_id
        """;

    // the ordinals of what follows the columns of the route
    private const int N = ProxyStore.RouteColumnCount;
    public const int DId = N, DName = N + 1, DOn = N + 2, DCount = N + 3, MadeLabel = N + 4, EligibleCol = N + 5, CertDays = N + 6, Lk = N + 7, SLabel = N + 8, Pk = N + 9, SPath = N + 10, SId = N + 11, LiveJson = N + 12, StillOpen = N + 13;

    public const string Meta = "select (select count(*) from routes where made_by is not null)::int, exists (select 1 from routes), exists (select 1 from domains), (select value::text from instance_settings where key = 'cert.warnDays'), (select count(*) from routes where home_only)::int, (select coalesce(string_agg(name, ',' order by name), '') from domains)";

    /// <summary>The routes an apply would take (not those an app asked to delete, not those of an app that is switched off): what "waiting" is measured on.</summary>
    public static readonly string EligibleRoutes = $"select {ProxyStore.RouteColumns} from routes where not removal_asked and (made_by is null or exists (select 1 from app_grants g where g.id = routes.made_by and g.enabled))";

    public const string LiveRoutes = "select e.elem::text from proxy_state ps join revisions rv on rv.id = ps.live_revision_id and rv.kind <> 'adopt', jsonb_array_elements(rv.data -> 'routes') as e(elem) where ps.id = 1";

    /// <summary>What one row of the window holds, read while the reader is on it.</summary>
    public sealed record Row(RouteData? Route, RouteDomain Domain, string? MadeLabel, bool Eligible, int? CertDays, string[] Cursor, string? LiveJson, bool StillOpen = false);

    public static Row ReadRow(Npgsql.NpgsqlDataReader r)
    {
        var route = r.IsDBNull(0) ? null : ProxyStore.ReadRoute(r);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new Row(route, new RouteDomain(r.GetGuid(DId), r.GetString(DName), r.GetBoolean(DOn), r.GetInt32(DCount)), r.TextOrNull(MadeLabel), route is not null && r.GetBoolean(EligibleCol),
            r.IsDBNull(CertDays) ? null : r.GetInt32(CertDays), [r.GetString(DName), r.GetInt32(Lk).ToString(inv), r.GetString(SLabel), r.GetInt32(Pk).ToString(inv), r.GetString(SPath), r.GetString(SId)], r.TextOrNull(LiveJson), r.GetBoolean(StillOpen));
    }
}

/// <summary>
/// One page of the list of routes: twenty-five rows in the tree order of their domain, by cursor. The count of a domain, the app that made a route, the certificate that serves a host and the twin of a route in the live revision (what "waiting for an apply" is
/// measured on) are in the same statement, so the page costs ONE trip however many routes there are. A route made by an app carries the shown name of the app.
/// </summary>
[Tool(Main = true)]
public sealed class ReadRoutes(TargetView targets) : Service<RouteListQuery, RouteList>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read") { GoesOut = false };     // the domains asked for only narrow the list

    protected override ValueTask<Result<RouteList>> Run(Call<RouteListQuery> c) => ListAsync(c, targets, RouteRows.PerPage);

    internal static async ValueTask<Result<RouteList>> ListAsync(Call<RouteListQuery> c, TargetView targets, int perPage)
    {
        var q = (c.In.Q ?? "").Trim();
        if (q.Length > 100) q = q[..100];
        var chosen = (c.In.Filter ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(f => f is "wait" or "login" or "apps" or "home" or "off" or "down").Distinct().ToArray();
        var domains = (c.In.Domains ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().Take(200).ToArray();
        var down = targets.DownIds();   // memory: the routes whose target does not answer (the filter's set and its count)
        var waiting = new HashSet<Guid>();
        if (chosen.Contains("wait"))
        {
            // what waits is a comparison of the saved routes with the live revision's: all of them are read for it (a second trip, only for this filter)
            var pre = c.Sql.Batch();
            var current = pre.Add(RouteRows.EligibleRoutes, ProxyStore.ReadRoute);
            var live = pre.Add(RouteRows.LiveRoutes, r => r.GetString(0));
            var names = pre.Add("select id, name from domains", r => (r.GetGuid(0), r.GetString(1)));
            await pre.RunAsync(c.Ct);
            waiting = RoutePending.Ids(current.Items, [.. live.Items.Select(RoutePending.FromJson).OfType<RouteData>()], names.Items);
        }
        // "waits" and "does not answer" are sets of ids, not columns
        var ids = waiting.Concat(chosen.Contains("down") ? down : []).Distinct().ToArray();
        // a cursor that is not one of ours (a number that is none) is no cursor: the first page, not a failure
        string?[] cursor = Cursor.TryDecode(c.In.After, 6, out var parts) && int.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out _) && int.TryParse(parts[3], System.Globalization.CultureInfo.InvariantCulture, out _) ? parts : new string?[6];
        var batch = c.Sql.Batch();
        // the filter "down" is the statement's "ids that are given" filter with the ids of the routes that do not answer
        var window = batch.Add(RouteRows.Window, RouteRows.ReadRow, q.Length == 0 ? null : q, chosen.Length == 0 ? null : chosen, ids,
            cursor[0], cursor[1] is null ? null : int.Parse(cursor[1]!, System.Globalization.CultureInfo.InvariantCulture), cursor[2], cursor[3] is null ? null : int.Parse(cursor[3]!, System.Globalization.CultureInfo.InvariantCulture), cursor[4], cursor[5], perPage + 1,
            domains.Length == 0 ? null : domains);
        var meta = batch.Add(RouteRows.Meta, r => (FromApps: r.GetInt32(0), AnyRoute: r.GetBoolean(1), AnyDomain: r.GetBoolean(2), Warn: r.TextOrNull(3), Home: r.GetInt32(4), Domains: r.GetString(5)));
        await batch.RunAsync(c.Ct);

        var more = window.Items.Count > perPage;
        var kept = more ? window.Items.Take(perPage).ToList() : window.Items;
        var next = more ? Cursor.Encode(kept[^1].Cursor) : null;
        // what waits for an apply, per row: the one rule (RoutePending.For) against the twin the route has in the live revision (it came with the rows)
        bool Waits(RouteRows.Row x) => x.Route is not null && RoutePending.For(x.Route, x.Eligible, x.LiveJson, x.Domain.Id, x.Domain.Name);
        // what an apply would do with a route that waits: it is new, it is switched off or on, or else it is changed
        static string ChangeKind(RouteData r, string? live) =>
            RoutePending.FromJson(live) is not { } twin ? "new" : twin.Enabled && !r.Enabled ? "off" : !twin.Enabled && r.Enabled ? "on" : "changed";
        var m = meta.Items[0];
        static string Host(RouteRows.Row x) => x.Route!.Label.Length == 0 ? x.Domain.Name : x.Route.Label + "." + x.Domain.Name;
        var warn = int.TryParse(m.Warn, out var days) ? days : ProxySettingRules.DefaultWarnDays;
        return new RouteList([.. kept.Select(x => new RouteListRow(x.Domain, x.Route, x.MadeLabel, Waits(x), x.CertDays, x.Route is { } rt ? targets.Of(rt, Host(x), x.Domain.Enabled) : null, x.StillOpen, Waits(x) ? ChangeKind(x.Route!, x.LiveJson) : null))], next, m.FromApps, m.AnyRoute, m.AnyDomain, warn, m.Home, down.Count, m.Domains.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Every route that the search and the filters keep, for the list page: it sorts by any column (the requests are not in the database), builds its tree and cuts its own pages. At most <see cref="Most"/> rows.</summary>
[NoTool("the list of the routes page; read_routes gives the data in pages")]
public sealed class ReadRouteTable(TargetView targets) : Service<RouteListQuery, RouteList>
{
    public const int Most = 2000;

    public override ServiceInfo Info => new(Op.Read, "proxy.read") { GoesOut = false };

    protected override ValueTask<Result<RouteList>> Run(Call<RouteListQuery> c) => ReadRoutes.ListAsync(c, targets, Most);
}

[Tool(Main = true)]
public sealed class ReadRoute : Service<ById, RouteWithApp>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    protected override async ValueTask<Result<RouteWithApp>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync($"select {ProxyStore.RouteColumns}, (select label from app_grants where id = routes.made_by) from routes where id = $1", r => new RouteWithApp(ProxyStore.ReadRoute(r), r.TextOrNull(ProxyStore.RouteColumnCount)), c.Ct, c.In.Id);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>One route with what its side panel shows beside the list's cells: its domain, whether a change waits for an apply (<see cref="RoutePending.For"/>, the list's rule) and the days its certificate has left (<see cref="RouteRows.CertDaysSql"/>, the list's statement): ONE trip.</summary>
[NoTool("the panel of one route; ReadRoute gives the data")]
public sealed class ReadRouteFacts(TargetView targets, Caddy.Statistics.AccessLogReader reader) : Service<ById, RouteFacts>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);   // it carries the last requests of the host with the client addresses

    protected override async ValueTask<Result<RouteFacts>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var row = batch.Add($"""
            select {RouteRows.Cols}, d.id, d.name, d.enabled, (select count(*)::int from routes where domain_id = d.id), g.label,
                   (not r.removal_asked and (r.made_by is null or coalesce(g.enabled, false))), {RouteRows.CertDaysSql}, live.elem::text
            from routes r join domains d on d.id = r.domain_id left join app_grants g on g.id = r.made_by
            left join (select e.elem ->> 'id' as id, e.elem from proxy_state ps join revisions rv on rv.id = ps.live_revision_id and rv.kind <> 'adopt', jsonb_array_elements(rv.data -> 'routes') as e(elem) where ps.id = 1) live on live.id = r.id::text
            where r.id = $1
            """, r =>
            {
                const int n = ProxyStore.RouteColumnCount;
                return new RouteRows.Row(ProxyStore.ReadRoute(r), new RouteDomain(r.GetGuid(n), r.GetString(n + 1), r.GetBoolean(n + 2), r.GetInt32(n + 3)), r.TextOrNull(n + 4), r.GetBoolean(n + 5), r.IsDBNull(n + 6) ? null : r.GetInt32(n + 6), [], r.TextOrNull(n + 7));
            }, c.In.Id);
        var warn = batch.Add("select value::text from instance_settings where key = 'cert.warnDays'", r => r.TextOrNull(0));
        await batch.RunAsync(c.Ct);
        if (row.Items.Count != 1) return Error.NotFound();
        var x = row.Items[0];
        var host = x.Route!.Label.Length == 0 ? x.Domain.Name : x.Route.Label + "." + x.Domain.Name;
        var days = int.TryParse(warn.Items.FirstOrDefault(), out var w) ? w : ProxySettingRules.DefaultWarnDays;
        return new RouteFacts(x.Route!, x.Domain, x.MadeLabel, RoutePending.For(x.Route!, x.Eligible, x.LiveJson, x.Domain.Id, x.Domain.Name), RoutePending.MarkedDays(x.CertDays, days), targets.Of(x.Route!, host, x.Domain.Enabled), reader.RecentFor(host, 10));
    }
}

/// <summary>The route a form edits (or none, for a new one) and the domains to choose from: one trip. At most two hundred domains are offered (a list longer than that is not a choice a person makes in a list).</summary>
[NoTool("the form view of one route for its page; ReadRoute gives the data")]
public sealed class ReadRouteForm : Service<RouteFormQuery, RouteForm>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<RouteForm>> Run(Call<RouteFormQuery> c)
    {
        var batch = c.Sql.Batch();
        var route = batch.Add($"select {ProxyStore.RouteColumns}, (select label from app_grants where id = routes.made_by) from routes where id = $1", r => new RouteWithApp(ProxyStore.ReadRoute(r), r.TextOrNull(ProxyStore.RouteColumnCount)), c.In.Id);
        var domains = batch.Add("select id, name from domains order by name limit 200", r => new RouteDomainChoice(r.GetGuid(0), r.GetString(1)));
        // an app's route: the other addresses its target is open at
        var twins = c.In.Id is null ? null : batch.Add(
            """
            select o.id, case when o.label = '' then d.name else o.label || '.' || d.name end || case when o.path_prefix = '/' then '' else o.path_prefix end
            from routes me join routes o on o.id <> me.id and o.upstream_port = me.upstream_port and lower(o.upstream_host) = lower(me.upstream_host) join domains d on d.id = o.domain_id
            where me.id = $1 and me.made_by is not null and o.enabled and d.enabled and not o.protected and o.access_group_id is null order by 2 limit 20
            """, r => new RouteTwin(r.GetGuid(0), r.GetString(1)), c.In.Id);
        var open = c.In.Id is null ? null : batch.Add(
            $"select {RoutePending.StillOpenSql($"({RoutePending.OpenLiveSql})")} from routes r join domains d on d.id = r.domain_id where r.id = $1", r => r.GetBoolean(0), c.In.Id);
        await batch.RunAsync(c.Ct);
        if (c.In.Id is not null && route.Items.Count == 0) return Error.NotFound();
        return new RouteForm(route.Items.Count == 1 ? route.Items[0] : null, domains.Items, twins?.Items, open?.Items is [true]);
    }
}

/// <summary>Calls Caddy's own adapter for the text of a custom route (outside, and slow by nature, so no transaction and no connection are held: Execute, design 9) and returns what the adapter made of it, or why it refused.</summary>
[NoTool("custom routes are the owner's in the page: a tool never makes one (route.kind_not_for_tools), so it has nothing to check")]
public sealed class CheckCustomRoute(CustomRouteChecker checker) : Service<CustomText, CustomChecked>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<CustomChecked>> Run(Call<CustomText> c)
    {
        var checkedText = await checker.CheckAsync(c.In.Text, c.Ct);
        return checkedText.Ok ? new CustomChecked(checkedText.Value) : checkedText.Error!;
    }
}

/// <summary>A new route. A custom route comes with what the adapter made of its text (see <see cref="CheckCustomRoute"/>); every rule of the route is checked here, whatever the page did before.</summary>
[NoTool("covered by stage_route_create; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class CreateRoute : Service<RouteSave, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<RouteData>> Run(Call<RouteSave> c)
    {
        var domain = c.In.Route.DomainId is { } id ? (await c.Tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where id = $1", RouteInput.ReadDomain, c.Ct, id)).FirstOrDefault() : null;
        var (route, error) = RouteInput.Build(Guid.Empty, c.In.Route, domain, c.In.Adapted, c.In.Route.HomeOnly ?? false);
        if (error is not null) return error;
        var made = await Insert(c.Tx, route!, c.Ct);
        if (made.Ok) await PendingBy.Note(c.Tx, c.Caller, c.Ct, made.Value.Id);
        return made;
    }

    /// <summary>The insert of a route that was built and checked (also the tool's).</summary>
    internal static async Task<Result<RouteData>> Insert(SqlTx tx, RouteData r, CancellationToken ct, Guid? keep = null)
    {
        try
        {
            var rows = await tx.QueryAsync(
                $"""
                 insert into routes (id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify,
                                     preserve_host, redirect_target, redirect_permanent, custom_text, custom_adapted, answer_status, answer_body, note, protected, access_group_id, abroad_path, world, home_only)
                 values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17::text::jsonb, $18, $19, $20, $21, $22, $23, $24, $25)
                 returning {ProxyStore.RouteColumns}
                 """, ProxyStore.ReadRoute, ct, keep ?? Ids.New(), r.DomainId, r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls,
                r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected, r.AccessGroupId, r.AbroadPath, r.World, r.HomeOnly);
            return rows[0];
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }
}

[NoTool("covered by stage_route_update; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class UpdateRoute : Service<RouteSave, RouteWithApp>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override Error? Validate(RouteSave input) => input.Route.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<RouteWithApp>> Run(Call<RouteSave> c)
    {
        var id = c.In.Route.Id!.Value;
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        // a route an app made belongs to the app: the owner may switch it off, delete it and choose its access (SetAppRouteAccess), nothing else (ARCHITECTURE.md, section 11)
        if (held.MadeBy is not null)
        {
            if (ProxyInput.ChangesMoreThanEnabled(c.In.Route, held)) return Error.Conflict("route.made_by_app", "A route made by an app can only be switched off or deleted.");
            await PendingBy.Note(c.Tx, c.Caller, c.Ct, id);
            return await Switch(c.Tx, id, c.In.Route.Enabled ?? held.Enabled, c.Ct);
        }
        var domain = c.In.Route.DomainId is { } did ? (await c.Tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where id = $1", RouteInput.ReadDomain, c.Ct, did)).FirstOrDefault() : null;
        var (route, error) = RouteInput.Build(id, c.In.Route, domain, c.In.Adapted, c.In.Route.HomeOnly ?? held.HomeOnly);
        if (error is not null) return error;
        var saved = await Save(c.Tx, route!, c.Ct);
        if (saved.Ok) await PendingBy.Note(c.Tx, c.Caller, c.Ct, id);
        return saved;
    }

    /// <summary>The update of a route that was built and checked (also the tool's).</summary>
    internal static async Task<Result<RouteWithApp>> Save(SqlTx tx, RouteData r, CancellationToken ct)
    {
        try
        {
            var rows = await tx.QueryAsync(
                $"""
                 update routes set domain_id = $2, label = $3, path_prefix = $4, kind = $5, position = $6, enabled = $7, cert_source = $8, upstream_host = $9, upstream_port = $10,
                        upstream_tls = $11, upstream_tls_skip_verify = $12, preserve_host = $13, redirect_target = $14, redirect_permanent = $15, custom_text = $16,
                        custom_adapted = $17::text::jsonb, answer_status = $18, answer_body = $19, note = $20, protected = $21, access_group_id = $22, abroad_path = $23, world = $24, home_only = $25, updated_at = now()
                 where id = $1 returning {ProxyStore.RouteColumns}
                 """, ProxyStore.ReadRoute, ct, r.Id, r.DomainId, r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls,
                r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected, r.AccessGroupId, r.AbroadPath, r.World, r.HomeOnly);
            return new RouteWithApp(rows[0], null);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }

    internal static async Task<Result<RouteWithApp>> Switch(SqlTx tx, Guid id, bool enabled, CancellationToken ct)
    {
        try
        {
            var rows = await tx.QueryAsync($"update routes set enabled = $2, updated_at = now() where id = $1 returning {ProxyStore.RouteColumns}, (select label from app_grants where id = routes.made_by)", r => new RouteWithApp(ProxyStore.ReadRoute(r), r.TextOrNull(ProxyStore.RouteColumnCount)), ct, id, enabled);
            return rows.Count == 1 ? rows[0] : Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }
}

/// <summary>
/// The administrator chooses who reaches a route an app made (the one field of it he may set besides on or off). The choice is remembered for the address, so a PUT of an app keeps it, also after the route was deleted by the app (ARCHITECTURE.md, section 11).
/// </summary>
[NoTool("who may reach an app is chosen by a person in the page; a tool never opens a route of an app")]
public sealed class SetAppRouteAccess : Service<AppRouteAccess, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<AppRouteAccess> c)
    {
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, c.In.Id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is null) return Error.Conflict("route.not_app", "This route was not made by an app.");
        await c.Tx.ExecAsync("update routes set protected = $2, updated_at = now() where id = $1", c.Ct, c.In.Id, c.In.Protected);
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, c.In.Id);
        await c.Tx.ExecAsync(
            """
            insert into app_access_choices (domain_id, label, path_prefix, protected, grant_id)
            select domain_id, label, path_prefix, $2, case when $2 then null else made_by end from routes where id = $1
            on conflict (domain_id, label, path_prefix) do update set protected = excluded.protected, grant_id = excluded.grant_id
            """, c.Ct, c.In.Id, c.In.Protected);
        return default(None);
    }
}

/// <summary>The switch of a route (the list's switch, the button of the edit page): on or off and nothing else, so it works for a route an app made too.</summary>
[NoTool("covered by stage_route_enabled; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class SetRouteActive : Service<ActiveChange, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<ActiveChange> c)
    {
        var result = await UpdateRoute.Switch(c.Tx, c.In.Id, c.In.Enabled, c.Ct);
        if (result.Ok) await PendingBy.Note(c.Tx, c.Caller, c.Ct, c.In.Id);
        return result.Ok ? default(None) : result.Error!;
    }
}

/// <summary>The chosen routes of the list switched on or off together, in one transaction: all or none (0.x sent one request for each and stopped at the first that failed, with the rest half done).</summary>
[NoTool("covered by stage_route_enabled, one route at a time; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class SetRoutesActive : Service<RoutesActive, Changed>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override Error? Validate(RoutesActive input) => input.Ids.Count is 0 or > 500 ? Error.Invalid("invalid", "Between 1 and 500 routes.") : null;

    protected override async ValueTask<Result<Changed>> Run(Call<RoutesActive> c)
    {
        try
        {
            var n = await c.Tx.ExecAsync("update routes set enabled = $2, updated_at = now() where id = any($1) and enabled <> $2", c.Ct, (object)c.In.Ids.ToArray(), c.In.Enabled);
            await PendingBy.Note(c.Tx, c.Caller, c.Ct, [.. c.In.Ids]);
            return new Changed(n);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }
}

[ServiceEndpoint("DELETE", "/api/routes/{id}")]
[NoTool("covered by stage_route_delete; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class DeleteRoute : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        if ((await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { c.In.Id }, c.In.Id))[0] != 1) return Error.NotFound();
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, c.In.Id);
        return default(None);
    }
}

/// <summary>The name of a domain, for a sentence about one of its routes.</summary>
[NoTool("the name of a domain for the question before a delete")]
public sealed class ReadDomainName : Service<ById, string>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);

    protected override async ValueTask<Result<string>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync("select name from domains where id = $1", r => r.GetString(0), c.Ct, c.In.Id);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>
/// "Rückgängig" of a delete: the routes of the batch come back with their own ids, as they were (within 30 days; nothing was applied by the delete, so the row is all there is). A host and path taken since say so. A route an app made
/// goes with its "removed by the owner" mark gone, so the app is not refused. STOPGAP bin of Caddy (see 028_bin.sql): base's Bin takes the place when it can keep the rows of a shared table.
/// </summary>
[NoTool("a person's undo of a delete in the page; a tool brings a route back with stage_route_create, where the locked-host rule (RouteToolRules.Refused) applies")]
public sealed class RestoreRoutes : Service<BinBatch, Changed>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<Changed>> Run(Call<BinBatch> c)
    {
        // R8 (latent): the bin keeps the whole row as json (to_jsonb), and jsonb_populate_record fills a column that did not exist then with NULL. A migration that adds a NOT NULL column
        // to routes (or app_grants, see AppStore's restore) without a default would make this insert fail for every row still in the bin (30 days): such a migration must patch
        // bin_items.payload in the same step (set the new key for kind = 'route' / 'app_grant'). Docs: LESSONS.md.
        try
        {
            var n = await c.Tx.QueryAsync(
                """
                with got as (delete from bin_items where batch = $1 and kind = 'route' and deleted_at > now() - interval '30 days' returning payload, extra),
                     chosen as (insert into app_access_choices select (jsonb_populate_record(null::app_access_choices, extra)).* from got where extra is not null
                                on conflict (domain_id, label, path_prefix) do update set protected = app_access_choices.protected or excluded.protected,
                                    grant_id = case when app_access_choices.protected or excluded.protected then null else excluded.grant_id end returning 1),
                     put as (insert into routes select (jsonb_populate_record(null::routes, payload)).* from got returning id, made_by, domain_id, label),
                     gone as (delete from app_removed a using put p join domains dm on dm.id = p.domain_id
                              where p.made_by is not null and a.grant_id = p.made_by and a.host = case when p.label = '' then dm.name else p.label || '.' || dm.name end returning 1)
                select id from put
                """, r => r.GetGuid(0), c.Ct, c.In.Batch);
            await PendingBy.Note(c.Tx, c.Caller, c.Ct, [.. n]);
            return n.Count == 0 ? Error.NotFound() : new Changed(n.Count);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.Conflict("route.restore_missing", "The domain, the app or the access group of the route was deleted meanwhile."); }
    }
}

/// <summary>The chosen routes deleted together, in one transaction (a route an app made leaves its trace for the app, as when one is deleted alone).</summary>
[NoTool("covered by stage_route_delete, one route at a time; a page route service as a tool would skip the locked-host rule (RouteToolRules.Refused)")]
public sealed class DeleteRoutes : Service<RouteIds, Changed>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Danger = Danger.Dangerous };

    protected override Error? Validate(RouteIds input) => input.Ids.Count is 0 or > 500 ? Error.Invalid("invalid", "Between 1 and 500 routes.") : null;

    protected override async ValueTask<Result<Changed>> Run(Call<RouteIds> c)
    {
        var n = (int)(await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)c.In.Ids.ToArray(), c.In.Batch ?? Guid.NewGuid()))[0];
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, [.. c.In.Ids]);
        return new Changed(n);
    }
}

/// <summary>The switch of a domain's head in the list of routes: its routes go with it, as they did when the domain was edited with "active" off.</summary>
[NoTool("the same switch as set_domain_enabled, which is the tool")]
public sealed class SetDomainActive : Service<ActiveChange, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<ActiveChange> c) =>
        await c.Tx.ExecAsync("update domains set enabled = $2 where id = $1", c.Ct, c.In.Id, c.In.Enabled) == 1 ? default(None) : Error.NotFound();
}

// ---------- the history of applies

/// <summary>The statements behind a revision as the history shows it (the columns and the mapping of <see cref="RevisionStore"/>, on the request's connection).</summary>
internal static class RevisionRows
{
    public const string Columns = "id, created_at, actor_id, actor_name, reason, kind, restored_from, state, error_code, error_detail, digest, applied_at, changes::text";

    public static Revision Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.Time(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5),
        r.IsDBNull(6) ? null : r.GetGuid(6), r.GetString(7), r.TextOrNull(8), r.TextOrNull(9), r.GetString(10), r.IsDBNull(11) ? null : r.Time(11),
        r.IsDBNull(12) ? [] : JsonSerializer.Deserialize<List<Change>>(r.GetString(12), Changes.Json) ?? []);

    public const string Live = "select live_revision_id from proxy_state where id = 1";
}

/// <summary>A page of the history, newest first by cursor (twenty to a page), and which revision is the one that runs: one trip.</summary>
[Tool]
public sealed class ReadHistory : Service<PageIn, HistoryList>
{
    public const int PerPage = 20;
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);

    protected override async ValueTask<Result<HistoryList>> Run(Call<PageIn> c)
    {
        var limit = c.In.Limit is { } l ? Math.Clamp(l, 1, 100) : PerPage;
        Guid? after = Cursor.TryDecode(c.In.Cursor, out var id) ? id : null;
        var batch = c.Sql.Batch();
        var rows = batch.Add($"select {RevisionRows.Columns} from revisions where $1::uuid is null or id < $1 order by id desc limit $2", RevisionRows.Read, after, limit + 1);
        var live = batch.Add(RevisionRows.Live, r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0));
        await batch.RunAsync(c.Ct);
        return new HistoryList(Page<Revision>.From(rows.Items, limit, r => Cursor.Encode(r.Id)), live.Items.FirstOrDefault());
    }
}

/// <summary>One revision with its steps, whether it is the one that runs, and the applied revision before it: one trip.</summary>
[NoTool("a page's own view of the history; ReadRevisions and ReadRevision give the data")]
public sealed class ReadRevisionPage : Service<ById, RevisionPage>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);

    protected override async ValueTask<Result<RevisionPage>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var revision = batch.Add($"select {RevisionRows.Columns} from revisions where id = $1", RevisionRows.Read, c.In.Id);
        var steps = batch.Add("select seq, name, state, detail::text, at from revision_steps where revision_id = $1 order by seq",
            r => new RevisionStep(r.GetInt32(0), r.GetString(1), r.GetString(2), System.Text.Json.Nodes.JsonNode.Parse(r.GetString(3)), r.Time(4)), c.In.Id);
        var live = batch.Add(RevisionRows.Live, r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0));
        var previous = batch.Add("select id from revisions where state = 'applied' and kind <> 'adopt' and id < $1 order by id desc limit 1", r => r.GetGuid(0), c.In.Id);
        await batch.RunAsync(c.Ct);
        if (revision.Items.Count == 0) return Error.NotFound();
        return new RevisionPage(revision.Items[0], steps.Items, live.Items.FirstOrDefault() == c.In.Id, previous.Items.Count == 1 ? previous.Items[0] : null);
    }
}

/// <summary>How many changes wait for an apply (the bar above the list of routes): the saved state against the live revision's, as the apply's preview counts them. ONE trip: the three reads of the saved state (the apply's own statements) and the live data.</summary>
[Tool]
public sealed class CountPending : Service<None, PendingCount>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read", Area.Admin);

    private const string LiveData = "select r.data::text from proxy_state p join revisions r on r.id = p.live_revision_id and r.kind <> 'adopt' where p.id = 1";

    protected override async ValueTask<Result<PendingCount>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var providers = batch.Add(ProxyStore.ProvidersSql, ProxyStore.ReadProviderData);
        var domains = batch.Add(ProxyStore.DomainsSql, ProxyStore.ReadDomain);
        var routes = batch.Add(ProxyStore.WantedRoutesSql, ProxyStore.ReadRoute);
        var live = batch.Add(LiveData, r => r.GetString(0));
        await batch.RunAsync(c.Ct);
        var before = live.Items.Count == 1 ? System.Text.Json.JsonSerializer.Deserialize<Snapshot>(live.Items[0], Changes.Json) : null;
        return new PendingCount(Changes.Compute(before, new Snapshot(providers.Items, domains.Items, routes.Items)).Count);
    }
}
