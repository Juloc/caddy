using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Proxy;
using Npgsql;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Apps;

/// <summary>
/// The grants of the apps, the routes they made and the audit of the door in plain SQL (ARCHITECTURE.md, section 11). These rows belong to the installation, not to
/// one person (DATA-03); who may change a grant is decided at the endpoint (SEC-03). A key is never stored, only its SHA-256.
/// </summary>
public sealed class AppStore(NpgsqlDataSource db, SettingsStore settings, TimeProvider clock)
{
    public static readonly TimeSpan KeyOverlap = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AuditKeep = TimeSpan.FromDays(90);
    public const int MaxRefusedPerGrant = 100;

    // ---------- grants

    private const string GrantColumns =
        """
        g.id, g.name, g.label, g.upstream_host, g.upstream_port, g.upstream_tls, g.mode, g.patterns, g.any_name, g.max_routes, g.new_names_per_day, g.enabled, g.key_id,
        g.last_call_at, g.created_at, g.key_hash, g.prev_key_hash, g.prev_key_until, (select count(*) from routes r where r.made_by = g.id), g.changes_per_day, g.kind
        """;

    private async Task<List<GrantRow>> ReadGrantsAsync(string where, CancellationToken ct, params object?[] args)
    {
        var rows = await db.QueryAsync($"select {GrantColumns} from app_grants g {where}", r => (
            r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? (int?)null : r.GetInt32(4), r.GetBoolean(5), r.GetString(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.GetInt32(9), r.GetInt32(10),
            r.GetBoolean(11), r.GetString(12), r.IsDBNull(13) ? (DateTimeOffset?)null : r.Time(13), r.Time(14), r.GetFieldValue<byte[]>(15), r.IsDBNull(16) ? null : r.GetFieldValue<byte[]>(16),
            r.IsDBNull(17) ? (DateTimeOffset?)null : r.Time(17), (int)r.GetInt64(18), r.GetInt32(19), r.GetString(20)), ct, args);
        if (rows.Count == 0) return [];
        var domains = (await db.QueryAsync("select gd.grant_id, d.id, d.name from app_grant_domains gd join domains d on d.id = gd.domain_id order by d.name", r => (r.GetGuid(0), new GrantDomain(r.GetGuid(1), r.GetString(2))), ct))
            .ToLookup(x => x.Item1, x => x.Item2);
        return [.. rows.Select(x => new GrantRow(new GrantView(x.Item1, x.Item2, x.Item3, x.Item4, x.Item5, x.Item6, x.Item7, x.Item8, x.Item9, x.Item10, x.Item11, x.Item12, x.Item13, [.. domains[x.Item1]], x.Item19, x.Item14, x.Item15, 0, x.Item20, x.Item21),
            x.Item16, x.Item17, x.Item18))];
    }

    public async Task<List<GrantView>> GrantsAsync(CancellationToken ct = default) => [.. (await ReadGrantsAsync("order by g.label, g.name", ct)).Select(g => g.View)];
    public async Task<GrantRow?> FindRowAsync(Guid id, CancellationToken ct = default) => (await ReadGrantsAsync("where g.id = $1", ct, id)).FirstOrDefault();
    public async Task<GrantView?> FindAsync(Guid id, CancellationToken ct = default) => (await FindRowAsync(id, ct))?.View;
    public async Task<GrantRow?> FindByKeyIdAsync(string keyId, CancellationToken ct = default) => (await ReadGrantsAsync("where g.key_id = $1", ct, keyId)).FirstOrDefault();

    /// <summary>
    /// The grant of the first setup whose key hashes to this value (section 16): JulOS's own key has no <c>cdy_</c> shape, so the door finds it by its hash. Only a grant of kind setup, or one that did the setup (it is an installer now and the key stays).
    /// </summary>
    public async Task<GrantRow?> FindSetupByHashAsync(byte[] hash, CancellationToken ct = default) =>
        (await ReadGrantsAsync("where g.key_hash = $1 and (g.kind = 'setup' or exists (select 1 from app_setup s where s.grant_id = g.id))", ct, hash)).FirstOrDefault();

    /// <summary>
    /// Makes the grant of the first setup from the entry of the install file: no domain, no routes, no upstream, the installer's limits already (it becomes an installer with them). Its key is JulOS's: only the hash is here.
    /// False: a grant with this name or key exists.
    /// </summary>
    public async Task<bool> CreateSetupAsync(string name, byte[] keyHash, CancellationToken ct = default)
    {
        var d = GrantDefaults.Installer;
        try
        {
            await db.ExecAsync(
                """
                insert into app_grants (id, name, label, mode, patterns, any_name, max_routes, new_names_per_day, key_id, key_hash, created_at, updated_at, changes_per_day, kind)
                values ($1, $2, $3, 'any', '{}', false, $4, $5, $6, $7, $8, $8, $9, 'setup')
                """, ct, Ids.New(), name, "Setup (" + name + ")", d.MaxRoutes, d.NewNamesPerDay, SetupRules.KeyIdOf(keyHash), keyHash, clock.GetUtcNow(), d.ChangesPerDay);
            return true;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return false; }
    }

    /// <summary>The setup grant becomes an installer on the domain, with the installer defaults (<see cref="GrantDefaults.Installer"/>). False when it is no setup grant (any more).</summary>
    public async Task<bool> BecomeInstallerAsync(Guid grantId, Guid domainId, CancellationToken ct = default)
    {
        var d = GrantDefaults.Installer;
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "update app_grants set kind = 'installer', mode = 'any', any_name = true, max_routes = $2, new_names_per_day = $3, changes_per_day = $4, updated_at = $5 where id = $1 and kind = 'setup'", ct,
                grantId, d.MaxRoutes, d.NewNamesPerDay, d.ChangesPerDay, clock.GetUtcNow()) == 0) return false;
            await conn.ExecAsync(tx, "insert into app_grant_domains (grant_id, domain_id) values ($1, $2)", ct, grantId, domainId);
            return true;
        }, ct);
    }

    /// <summary>Makes a grant and its key. The full key is in the answer once; afterwards only its hash exists.</summary>
    public async Task<Result<(GrantView Grant, string Key)>> CreateAsync(GrantInput g, CancellationToken ct = default)
    {
        var (key, keyId, hash) = AppKeys.Create();
        var id = Ids.New();
        var now = clock.GetUtcNow();
        try
        {
            await db.InTransactionAsync(async (conn, tx) =>
            {
                await conn.ExecAsync(tx,
                    """
                    insert into app_grants (id, name, label, upstream_host, upstream_port, upstream_tls, mode, patterns, any_name, max_routes, new_names_per_day, key_id, key_hash, created_at, updated_at, changes_per_day, kind)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $14, $15, $16)
                    """, ct, id, g.Name, g.Label, g.UpstreamHost, g.UpstreamPort, g.UpstreamTls, g.Mode, g.Patterns.ToArray(), g.AnyName, g.MaxRoutes, g.NewNamesPerDay, keyId, hash, now, g.ChangesPerDay, g.Kind);
                foreach (var d in g.DomainIds.Distinct()) await conn.ExecAsync(tx, "insert into app_grant_domains (grant_id, domain_id) values ($1, $2)", ct, id, d);
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("grant.name_taken", "An app with this name has a grant."); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.Invalid("grant.domain_missing", "A domain of the grant does not exist."); }
        return ((await FindAsync(id, ct))!, key);
    }

    /// <summary>Changes the limits and the list of domains and patterns; the name, the upstream and the mode stay (they are what the routes were made with).</summary>
    public async Task<Result<GrantView?>> UpdateAsync(Guid id, GrantInput g, CancellationToken ct = default)
    {
        try
        {
            var found = await db.InTransactionAsync(async (conn, tx) =>
            {
                // a domain the grant lets go of must not hold a route of it
                if (await conn.Cmd(tx, "select count(*) from routes where made_by = $1 and domain_id <> all($2)", id, g.DomainIds.Distinct().ToArray()).ExecuteScalarAsync(ct) is long held and > 0) return -1;
                var n = await conn.ExecAsync(tx, "update app_grants set label = $2, patterns = $3, any_name = $4, max_routes = $5, new_names_per_day = $6, updated_at = $7, changes_per_day = $8 where id = $1", ct, id, g.Label, g.Patterns.ToArray(), g.AnyName, g.MaxRoutes, g.NewNamesPerDay, clock.GetUtcNow(), g.ChangesPerDay);
                if (n == 0) return 0;
                await conn.ExecAsync(tx, "delete from app_grant_domains where grant_id = $1 and domain_id <> all($2)", ct, id, g.DomainIds.Distinct().ToArray());
                foreach (var d in g.DomainIds.Distinct()) await conn.ExecAsync(tx, "insert into app_grant_domains (grant_id, domain_id) values ($1, $2) on conflict do nothing", ct, id, d);
                return 1;
            }, ct);
            if (found < 0) return Error.Conflict("grant.domain_in_use", "The app holds routes on a domain that was taken out.");
            return found == 0 ? (GrantView?)null : await FindAsync(id, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.Invalid("grant.domain_missing", "A domain of the grant does not exist."); }
    }

    /// <summary>
    /// Switches a grant on or off. Off: its routes in the tables are switched off at the same time (they stay, shown as refused / grant_disabled), the apply that takes them out of
    /// the proxy follows at once (<see cref="AppApplier"/>). The key still authenticates, so the app can read why.
    /// </summary>
    public async Task<bool> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "update app_grants set enabled = $2, updated_at = $3 where id = $1", ct, id, enabled, clock.GetUtcNow()) == 0) return false;
            if (!enabled) await conn.ExecAsync(tx, "update routes set enabled = false, updated_at = now() where made_by = $1 and enabled", ct, id);
            return true;
        }, ct);

    /// <summary>
    /// A new secret under the same visible id (the door finds the grant by that id); the key before it still works for ten minutes, so an app can switch without a gap.
    /// Null when the grant does not exist. Without <paramref name="overlap"/> (a key that was stolen) the old key stops at once.
    /// </summary>
    public async Task<string?> RotateKeyAsync(Guid id, bool overlap = true, CancellationToken ct = default)
    {
        var current = await db.ScalarAsync<string>("select key_id from app_grants where id = $1", ct, id);
        if (current is null) return null;
        var (key, _, hash) = AppKeys.Create(current);
        var now = clock.GetUtcNow();
        return await db.ExecAsync("update app_grants set prev_key_hash = case when $5 then key_hash end, prev_key_until = case when $5 then $2 end, key_hash = $3, updated_at = $4 where id = $1", ct, id, now + KeyOverlap, hash, now, overlap) == 1 ? key : null;
    }

    /// <summary>
    /// Deletes a grant that holds no routes; its key goes with it. A grant with routes must let go of them first. False: there is no such grant. The grant is kept 30 days for "Rückgängig" (<see cref="RestoreAsync"/>; the key works again): STOPGAP bin of Caddy,
    /// see 028_bin.sql (base's Bin keeps a row of a person's own table; the grants are shared).
    /// </summary>
    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (await conn.Cmd(tx, "select count(*) from routes where made_by = $1", id).ExecuteScalarAsync(ct) is long held and > 0) return Error.Conflict("grant.has_routes", "The app still holds routes.");
            await conn.ExecAsync(tx, "delete from bin_items where deleted_at < now() - interval '30 days'", ct);
            await conn.ExecAsync(tx,
                """
                insert into bin_items (batch, kind, payload, extra)
                select g.id, 'app_grant', to_jsonb(g), jsonb_build_object(
                    'domains', (select coalesce(jsonb_agg(jsonb_build_object('id', d.domain_id, 'name', dm.name)), '[]'::jsonb) from app_grant_domains d join domains dm on dm.id = d.domain_id where d.grant_id = g.id),
                    'removed', (select coalesce(jsonb_agg(to_jsonb(r)), '[]'::jsonb) from app_removed r where r.grant_id = g.id))
                from app_grants g where g.id = $1
                """, ct, id);
            return (Result<bool>)(await conn.ExecAsync(tx, "delete from app_grants where id = $1", ct, id) == 1);
        }, ct);

    /// <summary>
    /// "Rückgängig" of a delete: the grant comes back with its id, its key, its domains, its "refused" marks and its audit rows (the audit rows were only unlinked by the delete: they are linked again by the grant's key id; the marks are in the snapshot). False: not in the bin
    /// any more. Conflicts: <c>grant.domain_missing</c> (a domain of the grant was deleted meanwhile, the message names it: nothing is restored with fewer domains), <c>grant.name_taken</c>, <c>grant.restore_failed</c> (anything else the database refuses).
    /// </summary>
    public async Task<Result<bool>> RestoreAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync(async (conn, tx) =>
            {
                const string live = "batch = $1 and kind = 'app_grant' and deleted_at > now() - interval '30 days'";
                if (await conn.Cmd(tx, $"select count(*) from bin_items where {live}", id).ExecuteScalarAsync(ct) is not long and > 0) return (Result<bool>)false;
                if (await conn.Cmd(tx, "select string_agg(x ->> 'name', ', ') from bin_items b, jsonb_array_elements(b.extra -> 'domains') x where b.batch = $1 and b.kind = 'app_grant' and b.deleted_at > now() - interval '30 days' and not exists (select 1 from domains where id = (x ->> 'id')::uuid)", id).ExecuteScalarAsync(ct) is string missing and { Length: > 0 })
                    return Error.Conflict("grant.domain_missing", $"Cannot restore the app: the domain(s) {missing} were deleted meanwhile.");
                await conn.ExecAsync(tx, $"insert into app_grants select (jsonb_populate_record(null::app_grants, payload)).* from bin_items where {live}", ct, id);
                await conn.ExecAsync(tx, "insert into app_grant_domains (grant_id, domain_id) select $1, (x ->> 'id')::uuid from bin_items b, jsonb_array_elements(b.extra -> 'domains') x where b.batch = $1 and b.kind = 'app_grant'", ct, id);
                await conn.ExecAsync(tx, "insert into app_removed select (jsonb_populate_recordset(null::app_removed, b.extra -> 'removed')).* from bin_items b where b.batch = $1 and b.kind = 'app_grant'", ct, id);
                await conn.ExecAsync(tx, "update app_audit set grant_id = $1 where grant_id is null and key_id = (select payload ->> 'key_id' from bin_items where batch = $1 and kind = 'app_grant')", ct, id);
                await conn.ExecAsync(tx, "delete from bin_items where batch = $1 and kind = 'app_grant'", ct, id);
                return true;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("grant.name_taken", "An app with this name exists."); }
        catch (PostgresException) { return Error.Conflict("grant.restore_failed", "The app cannot be restored."); }
    }

    // ---------- the routes of an app

    private const string RouteRowColumns = ProxyStore.RouteColumns + ", removal_asked, updated_at, (select case when routes.label = '' then d.name else routes.label || '.' || d.name end from domains d where d.id = routes.domain_id)";

    public Task<List<AppRouteRow>> RoutesOfAsync(Guid grantId, CancellationToken ct = default) =>
        db.QueryAsync($"select {RouteRowColumns} from routes where made_by = $1 order by created_at, id", ReadRouteRow, ct, grantId);

    /// <summary>Every route of every app that has one, for the apply (the plan is made from these and the live data).</summary>
    public Task<List<AppRouteRow>> AllAppRoutesAsync(CancellationToken ct = default) =>
        db.QueryAsync($"select {RouteRowColumns} from routes where made_by is not null order by created_at, id", ReadRouteRow, ct);

    private static AppRouteRow ReadRouteRow(NpgsqlDataReader r) => new(ProxyStore.ReadRoute(r), r.GetString(ProxyStore.RouteColumnCount + 2), r.GetBoolean(ProxyStore.RouteColumnCount), r.Time(ProxyStore.RouteColumnCount + 1));

    public Task<List<RefusedRow>> RefusedOfAsync(Guid grantId, CancellationToken ct = default) =>
        db.QueryAsync("select host, reason, at from app_removed where grant_id = $1 order by at desc", r => new RefusedRow(r.GetString(0), r.GetString(1), r.Time(2)), ct, grantId);

    public Task<RefusedRow?> RefusedAsync(Guid grantId, string host, CancellationToken ct = default) =>
        db.FirstAsync("select host, reason, at from app_removed where grant_id = $1 and host = $2", r => new RefusedRow(r.GetString(0), r.GetString(1), r.Time(2)), ct, grantId, host);

    /// <summary>Remembers that a host was refused (or failed), so the app's next GET says why. At most <see cref="MaxRefusedPerGrant"/> per grant: the oldest go.</summary>
    public async Task RecordRefusedAsync(Guid grantId, string host, string reason, CancellationToken ct = default)
    {
        await db.ExecAsync("insert into app_removed (grant_id, host, reason, at) values ($1, $2, $3, $4) on conflict (grant_id, host) do update set reason = excluded.reason, at = excluded.at", ct, grantId, host, reason, clock.GetUtcNow());
        await db.ExecAsync("delete from app_removed where grant_id = $1 and host in (select host from app_removed where grant_id = $1 order by at desc offset $2)", ct, grantId, MaxRefusedPerGrant);
    }

    /// <summary>
    /// Everything an ask depends on besides the grant (the input of <see cref="AppRules.Check"/>). The routes that are taken are the union of the tables and of what the proxy runs
    /// (<paramref name="live"/>): a name the owner deleted in the draft is still served until the owner applies.
    /// </summary>
    public async Task<AppWorld> WorldAsync(GrantRow grant, ProxySettings proxy, Snapshot? live, CancellationToken ct = default, string? handLabel = null, Func<RouteData, string, DateTimeOffset?>? downSince = null)
    {
        var domains = await db.QueryAsync("select id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards from domains order by name",
            r => new DomainData(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.GetFieldValue<string[]>(7)), ct);
        var routes = await db.QueryAsync("select r.id, case when r.label = '' then d.name else r.label || '.' || d.name end, r.made_by, r.upstream_host, r.upstream_port, (r.protected or r.access_group_id is not null) from routes r join domains d on d.id = r.domain_id",
            r => (Id: r.GetGuid(0), Host: r.GetString(1), MadeBy: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Upstream: r.IsDBNull(3) || r.IsDBNull(4) ? null : $"{r.GetString(3)}:{r.GetInt32(4)}", Gated: r.GetBoolean(5)), ct);
        var world = routes.Select(r => new WorldRoute(r.Host, r.MadeBy, r.Upstream, r.Gated)).ToList();
        var gated = routes.Where(r => r.Gated && r.Upstream is not null).Select(r => new GatedRoute(r.Host, r.MadeBy, r.Upstream!)).ToList();
        if (live is not null)
        {
            var known = routes.Select(r => r.Id).ToHashSet();
            var liveDomains = live.Domains.ToDictionary(d => d.Id);
            // a route that runs but is not in the tables any more (deleted in the draft) is the owner's as far as the name is concerned
            foreach (var r in live.Routes.Where(r => r.Enabled && !known.Contains(r.Id) && liveDomains.ContainsKey(r.DomainId))) world.Add(new WorldRoute(ProxyValidator.HostOf(liveDomains[r.DomainId], r), null));
            // the routes with a sign-in or an access group that run now count where they lead, also when the tables have changed them since
            foreach (var r in live.Routes.Where(r => GatedHosts.IsGated(r) && TargetOf(r) is not null && liveDomains.ContainsKey(r.DomainId)))
                gated.Add(new GatedRoute(ProxyValidator.HostOf(liveDomains[r.DomainId], r), r.MadeBy, TargetOf(r)!));
        }
        var choices = (await db.QueryAsync("select case when c.label = '' then d.name else c.label || '.' || d.name end, c.protected, c.grant_id from app_access_choices c join domains d on d.id = c.domain_id where c.path_prefix = '/'",
            r => (Host: r.GetString(0), Choice: new AccessChoice(r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetGuid(2))), ct)).ToDictionary(x => x.Host, x => x.Choice, StringComparer.Ordinal);
        var since = clock.GetUtcNow() - TimeSpan.FromDays(1);
        // a "moved" (the new host of an upstream the grant held already) takes no new-name slot, but its certificate order counts against the authority's limit
        var created = await db.QueryAsync("select host, result from app_audit where grant_id = $1 and result in ('created', 'adopted', 'moved') and at > $2 and host is not null", r => (Host: r.GetString(0), Moved: r.GetString(1) == "moved"), ct, grant.Id, since);
        var single = domains.Where(d => grant.View.Domains.Any(x => x.Id == d.Id) && d.CertPlan == "single").ToList();
        return new AppWorld(domains, world, await ReservedAsync(proxy, ct), grant.View.RoutesUsed, created.Count(h => !h.Moved), created.Count(h => AppRules.DomainOf(single, h.Host) is not null), handLabel is null ? null : await HandRoutesAsync(handLabel, live, downSince, ct), gated, choices);
    }

    private static string? TargetOf(RouteData r) => r.UpstreamHost is { Length: > 0 } h && r.UpstreamPort is { } p ? $"{h}:{p}" : null;

    /// <summary>
    /// The routes the owner made by hand with this label, as far as the adoption rules need them (ARCHITECTURE.md, section 13): proxy routes on "/" that are not asked to be removed. <paramref name="live"/> says whether the proxy runs a route exactly as saved;
    /// <paramref name="downSince"/> asks the probe's memory (a route that is not live has none).
    /// </summary>
    private async Task<List<HandRoute>> HandRoutesAsync(string label, Snapshot? live, Func<RouteData, string, DateTimeOffset?>? downSince, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            $"select {ProxyStore.RouteColumns}, (select case when routes.label = '' then d.name else routes.label || '.' || d.name end from domains d where d.id = routes.domain_id) from routes where made_by is null and not removal_asked and kind = 'proxy' and path_prefix = '/' and label = $1",
            r => (Route: ProxyStore.ReadRoute(r), Host: r.GetString(ProxyStore.RouteColumnCount)), ct, label);
        var list = new List<HandRoute>();
        foreach (var (route, host) in rows)
        {
            var liveRoute = live?.Routes.FirstOrDefault(x => x.Id == route.Id);
            var same = liveRoute is not null && liveRoute == route;
            list.Add(new(host, route.Kind, route.Enabled, route.Protected, route.HomeOnly, route.AccessGroupId is not null, route.AbroadPath is not null, route.UpstreamHost, route.UpstreamPort, same, same ? downSince?.Invoke(route, host) : null, route.UpstreamTls));
        }
        return list;
    }

    // ---------- the reserved labels (a setting; the default is www and mail, and the labels of this app's own host and of the hub's are always in)

    public const string ReservedKey = "apps.reserved";

    /// <summary>The setting of the reserved labels (OPS-03): a list of plain labels, lower case. Unknown keys are refused by the base.</summary>
    public static IReadOnlyList<SettingRule> Rules { get; } =
    [
        SettingRule.TextList(ReservedKey, SettingScope.Instance, 50, 63, s => s == s.ToLowerInvariant() && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && !s.StartsWith('-') && !s.EndsWith('-')),
        // the domain a proposal for a new app is made on (ARCHITECTURE.md, section 13): a domain name, empty = none chosen (the grant's first domain is used)
        new(ProposalDomainKey, SettingScope.Instance, v => v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() is { } s && (s.Length == 0 || s.Length <= 253 && s == s.ToLowerInvariant() && ProxyValidator.IsDomainName(s)) ? JsonSerializer.Serialize(s) : null),
    ];

    public const string ProposalDomainKey = "apps.proposalDomain";

    /// <summary>The domain proposals are made on, or null.</summary>
    public async Task<string?> ProposalDomainAsync(CancellationToken ct = default) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(ProposalDomainKey, out var json) && JsonSerializer.Deserialize<string>(json) is { Length: > 0 } d ? d : null;
    public static readonly string[] DefaultReserved = ["www", "mail"];

    private static string? FirstLabel(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Split('.')[0] is { Length: > 0 } l ? l.ToLowerInvariant() : null;

    public async Task<IReadOnlyList<string>> ReservedAsync(ProxySettings proxy, CancellationToken ct = default)
    {
        var stored = await settings.GetInstanceAsync(ct);
        var list = (stored.TryGetValue(ReservedKey, out var json) && JsonSerializer.Deserialize<string[]>(json) is { } own ? own.Select(x => x.ToLowerInvariant()) : DefaultReserved).ToList();
        // whatever the owner lists, this app's own host and the hub's can never be taken by an app
        if (FirstLabel(proxy.AppUrl) is { } self) list.Add(self);
        if (stored.TryGetValue("hub.url", out var hub) && FirstLabel(JsonSerializer.Deserialize<string>(hub)) is { } hubLabel) list.Add(hubLabel);
        return [.. list.Distinct()];
    }

    // ---------- writing a route for an app

    public enum PutResult { Created, Changed, Unchanged, Taken, RateLimited, LimitReached, GrantDisabled, Adopted, Moved }

    /// <summary>What the rules judged about a hand route (<see cref="AppRules.Adopt"/>): the basis and the route as it was seen. It is looked at again under the lock; if the route is not exactly that any more, nothing is taken.</summary>
    public sealed record AdoptPlan(string Basis, HandRoute Seen);

    /// <summary>
    /// One ask that passed the rules: the route is made (or changed, or asked for again after the app removed it or the owner switched it off) in one transaction. The grant's row is
    /// locked first, so two asks of one app are counted one after the other: its switch, the maximum, the new names and the changes of a day are looked at again under that lock
    /// (the rules before it read them without it). The audit row of a change is written in the same transaction. Routes made for an app always pass the visitor's own Host to the
    /// upstream (preserve_host) and use the grant's upstream. <paramref name="mayChange"/> is asked only when something would change (the limit of changes per minute).
    /// </summary>
    public async Task<PutResult> PutRouteAsync(GrantView grant, DomainData domain, string label, bool wantProtected, Func<bool> mayChange, string keyId, string address, CancellationToken ct = default, InstallerAsk? ask = null, AdoptPlan? adopt = null)
    {
        var host = $"{label}.{domain.Name}";
        // an installer says where each route leads and who may reach it; an app's routes lead where its grant says and are open to everybody who can reach the proxy
        var (upHost, upPort, home) = ask is null ? (grant.UpstreamHost, grant.UpstreamPort, false) : (ask.UpstreamHost, ask.UpstreamPort, ask.HomeOnly);
        var now = clock.GetUtcNow(); var since = now - TimeSpan.FromDays(1);
        try
        {
            return await db.InTransactionAsync(async (conn, tx) =>
            {
                (bool Enabled, int Max, int PerDay, int ChangesPerDay)? g = null;
                await using (var cmd = conn.Cmd(tx, "select enabled, max_routes, new_names_per_day, changes_per_day from app_grants where id = $1 for update", grant.Id))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                    if (await r.ReadAsync(ct)) g = (r.GetBoolean(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
                if (g is not { } lim || !lim.Enabled) return PutResult.GrantDisabled;
                (Guid Id, bool Protected, bool Enabled, bool Removing, string? Host, int? Port, bool Home)? held = null;
                await using (var cmd = conn.Cmd(tx, "select id, protected, enabled, removal_asked, upstream_host, upstream_port, home_only from routes where made_by = $1 and domain_id = $2 and label = $3 and path_prefix = '/' for update", grant.Id, domain.Id, label))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                    if (await r.ReadAsync(ct)) held = (r.GetGuid(0), r.GetBoolean(1), r.GetBoolean(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? (int?)null : r.GetInt32(5), r.GetBoolean(6));
                var changesToday = (long)(await conn.Cmd(tx, "select count(*) from app_audit where grant_id = $1 and at > $2 and result in ('created', 'adopted', 'moved', 'changed', 'removing', 'deleted')", grant.Id, since).ExecuteScalarAsync(ct))!;
                (bool Protected, Guid? Grant)? chosen = null;
                await using (var cmd = conn.Cmd(tx, "select protected, grant_id from app_access_choices where domain_id = $1 and label = $2 and path_prefix = '/' for update", domain.Id, label))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                    if (await r.ReadAsync(ct)) chosen = (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetGuid(1));
                var signChosen = chosen is { Protected: true };
                var openChosen = chosen is { Protected: false };
                Task ForgetAsync() => conn.ExecAsync(tx, "delete from app_access_choices where domain_id = $1 and label = $2 and path_prefix = '/'", ct, domain.Id, label);
                if (held is { } h)
                {
                    // the administrator chose who reaches this address: it stays, the app's other fields count as always (ARCHITECTURE.md, section 11; the rule is AppRules.Access)
                    var sign = signChosen || wantProtected;
                    // "Alle" was chosen for what the route led to: with another target the app's word counts and the "Alle" goes
                    var moved = ask is not null && (!string.Equals(h.Host, upHost, StringComparison.OrdinalIgnoreCase) || h.Port != upPort);
                    if (openChosen && chosen!.Value.Grant == grant.Id && !moved)
                    {
                        // nor does it hold against an ask with the sign-in for a route that has it, while another gated route of this grant leads there
                        sign = wantProtected && h.Protected && (bool)(await conn.Cmd(tx, "select exists (select 1 from routes where made_by = $1 and id <> $4 and (protected or access_group_id is not null) and lower(upstream_host) = lower($2) and upstream_port = $3)",
                            grant.Id, upHost, upPort, h.Id).ExecuteScalarAsync(ct))!;
                    }
                    var forget = openChosen && (chosen!.Value.Grant != grant.Id || moved || sign);
                    if (h.Protected == sign && h.Enabled && !h.Removing && (ask is null || (h.Host, h.Port, h.Home) == (upHost, upPort, home))) return PutResult.Unchanged;
                    if (changesToday >= lim.ChangesPerDay) return PutResult.LimitReached;
                    if (!mayChange()) return PutResult.RateLimited;
                    if (forget) await ForgetAsync();
                    await conn.ExecAsync(tx, "update routes set protected = $2, enabled = true, removal_asked = false, upstream_host = coalesce($3, upstream_host), upstream_port = coalesce($4, upstream_port), home_only = coalesce($5, home_only), updated_at = now() where id = $1", ct,
                        h.Id, sign, ask?.UpstreamHost, ask?.UpstreamPort, ask?.HomeOnly);
                    await conn.ExecAsync(tx, "delete from app_removed where grant_id = $1 and host = $2", ct, grant.Id, host);
                    await conn.ExecAsync(tx, "insert into app_audit (at, grant_id, key_id, address, call, host, result) values ($1, $2, $3, $4, 'PUT /routes/{host}', $5, 'changed')", ct, now, grant.Id, keyId, address, host);
                    await conn.ExecAsync(tx, "update app_grants set last_call_at = $2 where id = $1", ct, grant.Id, now);
                    return PutResult.Changed;
                }
                // a new name: the maximum, the new names of the day and the changes of the day, counted now
                var inUse = (long)(await conn.Cmd(tx, "select count(*) from routes where made_by = $1", grant.Id).ExecuteScalarAsync(ct))!;
                var createdToday = (long)(await conn.Cmd(tx, "select count(*) from app_audit where grant_id = $1 and at > $2 and result in ('created', 'adopted')", grant.Id, since).ExecuteScalarAsync(ct))!;
                // a move: the installer's new host for an upstream it holds exactly one route for already (the old one is deleted next). One route more for the moment, no new-name slot, but a change of the day
                var move = adopt is null && ask is not null && grant.Kind == GrantKinds.Installer
                    && (long)(await conn.Cmd(tx, "select count(*) from routes where made_by = $1 and lower(upstream_host) = lower($2) and upstream_port = $3", grant.Id, upHost, upPort).ExecuteScalarAsync(ct))! == 1;
                if (inUse >= lim.Max + (move ? 1 : 0) || !move && createdToday >= lim.PerDay || changesToday >= lim.ChangesPerDay) return PutResult.LimitReached;
                // a new host of an upstream the installer holds exactly one route for, and that one stands behind the sign-in by the administrator's choice: the sign-in moves along ("Alle" never does; AppRules.Access)
                var carried = ask is not null && grant.Kind == GrantKinds.Installer && (bool)(await conn.Cmd(tx,
                    """
                    select count(*) = 1 and coalesce(bool_or(c.protected), false) from routes r join domains d on d.id = r.domain_id
                    left join app_access_choices c on c.domain_id = r.domain_id and c.label = r.label and c.path_prefix = r.path_prefix
                    where r.made_by = $1 and lower(r.upstream_host) = lower($2) and r.upstream_port = $3
                    """, grant.Id, upHost, upPort).ExecuteScalarAsync(ct))!;
                // a new route: a chosen sign-in counts for whoever takes the address, else the app's word; an "Alle" goes (what it was chosen for is not there any more)
                var fresh = carried || signChosen || wantProtected;
                async Task RememberAsync()
                {
                    if (carried) await conn.ExecAsync(tx, "insert into app_access_choices (domain_id, label, protected) values ($1, $2, true) on conflict (domain_id, label, path_prefix) do update set protected = true, grant_id = null", ct, domain.Id, label);
                    else if (openChosen) await ForgetAsync();
                }
                if (adopt is not null && ask is not null)
                {
                    // the owner's route on this host, looked at again under its lock: it must still be exactly what the rules judged (nobody switched it off, changed its target or took it, meanwhile)
                    var row = await ReadHandAsync(conn, tx, domain.Id, label, ct);
                    if (row is not { } seen || seen.MadeBy is not null || !Same(seen, adopt.Seen)) return PutResult.Taken;
                    if (!mayChange()) return PutResult.RateLimited;
                    // (a) the same upstream: the route stays as it is and gets the grant, the PUT's protection and reach; (a') the same container by the installer's word, or (b) a target that did not answer for a day: the PUT replaces what leads where (the owner's other settings of it go with it)
                    if (adopt.Basis is "stale" or "same_as")
                        await conn.ExecAsync(tx, "update routes set made_by = $2, protected = $3, home_only = $4, upstream_host = $5, upstream_port = $6, upstream_tls = $7, upstream_tls_skip_verify = false, preserve_host = true, cert_source = 'inherit', note = '', enabled = true, removal_asked = false, updated_at = now() where id = $1", ct,
                            seen.Id, grant.Id, fresh, home, upHost, upPort, grant.UpstreamTls);
                    else
                        await conn.ExecAsync(tx, "update routes set made_by = $2, protected = $3, home_only = $4, removal_asked = false, updated_at = now() where id = $1", ct, seen.Id, grant.Id, fresh, home);
                    await RememberAsync();
                    await conn.ExecAsync(tx, "delete from app_removed where grant_id = $1 and host = $2", ct, grant.Id, host);
                    await conn.ExecAsync(tx, "insert into app_audit (at, grant_id, key_id, address, call, host, result) values ($1, $2, $3, $4, 'PUT /routes/{host}', $5, 'adopted')", ct, now, grant.Id, keyId, address, host);
                    await conn.ExecAsync(tx, "update app_grants set last_call_at = $2 where id = $1", ct, grant.Id, now);
                    return PutResult.Adopted;
                }
                if (!mayChange()) return PutResult.RateLimited;
                await conn.ExecAsync(tx,
                    """
                    insert into routes (id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify, preserve_host, note, protected, made_by, home_only)
                    values ($1, $2, $3, '/', 'proxy', 0, true, 'inherit', $4, $5, $6, false, true, '', $7, $8, $9)
                    """, ct, Ids.New(), domain.Id, label, upHost, upPort, grant.UpstreamTls, fresh, grant.Id, home);
                await RememberAsync();
                await conn.ExecAsync(tx, "delete from app_removed where grant_id = $1 and host = $2", ct, grant.Id, host);
                await conn.ExecAsync(tx, "insert into app_audit (at, grant_id, key_id, address, call, host, result) values ($1, $2, $3, $4, 'PUT /routes/{host}', $5, $6)", ct, now, grant.Id, keyId, address, host, move ? "moved" : "created");
                await conn.ExecAsync(tx, "update app_grants set last_call_at = $2 where id = $1", ct, grant.Id, now);
                return move ? PutResult.Moved : PutResult.Created;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // the app holds this host already (two asks at once): that is the same ask. Otherwise the owner made the same name at the same moment.
            return await db.ScalarAsync<long>("select count(*) from routes where made_by = $1 and domain_id = $2 and label = $3", ct, grant.Id, domain.Id, label) > 0 ? PutResult.Unchanged : PutResult.Taken;
        }
    }

    private static async Task<(Guid Id, Guid? MadeBy, string Kind, bool Enabled, bool Protected, bool Home, bool Group, bool Abroad, string? Host, int? Port)?> ReadHandAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid domainId, string label, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select id, made_by, kind, enabled, protected, home_only, access_group_id is not null, abroad_path is not null, upstream_host, upstream_port from routes where domain_id = $1 and label = $2 and path_prefix = '/' for update", domainId, label);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return (r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetInt32(9));
    }

    private static bool Same((Guid Id, Guid? MadeBy, string Kind, bool Enabled, bool Protected, bool Home, bool Group, bool Abroad, string? Host, int? Port) row, HandRoute seen) =>
        (row.Kind, row.Enabled, row.Protected, row.Home, row.Group, row.Abroad, row.Host, row.Port) == (seen.Kind, seen.Enabled, seen.Protected, seen.HomeOnly, seen.HasAccessGroup, seen.HasAbroadPath, seen.UpstreamHost, seen.UpstreamPort);

    /// <summary>
    /// An apply that took routes over was not accepted by the proxy: the routes go back to the owner exactly as the live revision had them (the rules had seen them equal to it), and the app's next GET says apply_failed.
    /// </summary>
    public async Task FailAdoptedAsync(IEnumerable<(Guid GrantId, string Host, RouteData Before)> adopted, CancellationToken ct = default)
    {
        foreach (var (grant, host, b) in adopted)
        {
            await db.ExecAsync(
                "update routes set made_by = null, protected = $2, home_only = $3, upstream_host = $4, upstream_port = $5, upstream_tls = $6, upstream_tls_skip_verify = $7, preserve_host = $8, cert_source = $9, note = $10, enabled = $11, updated_at = now() where id = $1 and made_by = $12",
                ct, b.Id, b.Protected, b.HomeOnly, b.UpstreamHost, b.UpstreamPort, b.UpstreamTls, b.UpstreamTlsSkipVerify, b.PreserveHost, b.CertSource, b.Note, b.Enabled, grant);
            await RecordRefusedAsync(grant, host, AppReasons.ApplyFailed, ct);
        }
    }

    /// <summary>How many changes (new names, changes of protected, deletes) the app made in the last day: the cap of changes per day counts them.</summary>
    public async Task<(long Changes, int Cap)> ChangesTodayAsync(Guid grantId, CancellationToken ct = default) =>
        (await db.ScalarAsync<long>("select count(*) from app_audit where grant_id = $1 and at > $2 and result in ('created', 'adopted', 'moved', 'changed', 'removing', 'deleted')", ct, grantId, clock.GetUtcNow() - TimeSpan.FromDays(1)),
         await db.ScalarAsync<int>("select changes_per_day from app_grants where id = $1", ct, grantId));

    /// <summary>
    /// The app does not need a host any more. The row is always only marked: the worker takes a live route out of the proxy with its apply, and deletes a row that never went live
    /// (so a route cannot be live without a row, whatever an apply that is running right now was built from).
    /// </summary>
    public async Task<bool> MarkRemovalAsync(Guid grantId, string host, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "delete from app_removed where grant_id = $1 and host = $2", ct, grantId, host);
            return await conn.ExecAsync(tx,
                """
                update routes set removal_asked = true, updated_at = now()
                where made_by = $1 and path_prefix = '/' and not removal_asked
                  and (case when label = '' then (select name from domains d where d.id = routes.domain_id) else label || '.' || (select name from domains d where d.id = routes.domain_id) end) = $2
                """, ct, grantId, host) > 0;
        }, ct);

    /// <summary>Forgets a refused host (a DELETE of it).</summary>
    public Task<int> ForgetRefusedAsync(Guid grantId, string host, CancellationToken ct = default) => db.ExecAsync("delete from app_removed where grant_id = $1 and host = $2", ct, grantId, host);

    /// <summary>After a successful app apply: the routes the app asked to remove are gone from the proxy, so they go from the tables too.</summary>
    public Task<int> DeleteRemovedAsync(IReadOnlyCollection<Guid> routeIds, CancellationToken ct = default) =>
        db.ExecAsync("delete from routes where id = any($1) and removal_asked", ct, (object)routeIds.ToArray());

    /// <summary>A failed apply: the new routes of that round are not made. They become "refused" with apply_failed, and the app sees that.</summary>
    public async Task FailAddedAsync(IEnumerable<(Guid Id, Guid GrantId, string Host)> added, string reason = AppReasons.ApplyFailed, CancellationToken ct = default)
    {
        foreach (var (id, grant, host) in added)
        {
            if (await db.ExecAsync("delete from routes where id = $1 and made_by = $2", ct, id, grant) == 1) await RecordRefusedAsync(grant, host, reason, ct);
        }
    }

    // ---------- the audit

    /// <summary>One row for a call of the door; for a call with a valid key (<paramref name="touch"/>) the grant's last call is noted in the same statement. A wrong key never does.</summary>
    public Task AuditAsync(Guid? grantId, string keyId, string address, string call, string? host, string result, CancellationToken ct = default, bool touch = true) =>
        db.ExecAsync(
            """
            with a as (insert into app_audit (at, grant_id, key_id, address, call, host, result) values ($1, $2, $3, $4, $5, $6, $7))
            update app_grants set last_call_at = $1 where id = $2 and $8
            """, ct, clock.GetUtcNow(), grantId, keyId, address, call, host, result, touch);

    // ---------- the wait page (ARCHITECTURE.md, section 15)

    private const string HostSql = "case when r.label = '' then d.name else r.label || '.' || d.name end";

    /// <summary>
    /// The routes of one host the grant may put the wait page on: the routes it made (an adopted one too), and for an installer every route of the host in one of its domains, hand routes included. A grant that is switched off holds nothing.
    /// Empty = not held (the door answers 404, the same as for an unknown host).
    /// </summary>
    public Task<List<Guid>> MaintenanceTargetsAsync(GrantView grant, string host, CancellationToken ct = default) =>
        !grant.Enabled ? Task.FromResult(new List<Guid>()) :
        db.QueryAsync(
            $"""
             select r.id from routes r join domains d on d.id = r.domain_id
             where {HostSql} = $1 and not r.removal_asked
               and (r.made_by = $2 or ($3 and exists (select 1 from app_grant_domains gd where gd.grant_id = $2 and gd.domain_id = d.id)))
             """, r => r.GetGuid(0), ct, host, grant.Id, grant.IsInstaller);

    /// <summary>Puts the mark on (<paramref name="until"/>, <paramref name="details"/>) or takes it off (until null). Returns how many routes changed. This is no route change: it counts for no cap and no name slot.</summary>
    public Task<int> SetMaintenanceAsync(IReadOnlyList<Guid> ids, DateTimeOffset? until, string? details, CancellationToken ct = default) =>
        db.ExecAsync("update routes set maintenance_until = $2::timestamptz, maintenance_details = $3::text where id = any($1) and (maintenance_until is distinct from $2::timestamptz or maintenance_details is distinct from $3::text)", ct, ids.ToArray(), until, until is null ? null : details);

    /// <summary>When the mark of a host ends, or null while it is off.</summary>
    public async Task<DateTimeOffset?> MaintenanceUntilAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default) =>
        (await db.QueryAsync("select max(maintenance_until) from routes where id = any($1)", r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.Time(0), ct, ids.ToArray())).FirstOrDefault();

    /// <summary>Takes off every mark that has ended. Returns how many routes were cleared.</summary>
    public Task<int> ExpireMaintenanceAsync(DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecAsync("update routes set maintenance_until = null, maintenance_details = null where maintenance_until <= $1", ct, now);

    /// <summary>The routes that carry a mark now, with the address of the link: what the proxy has to run (the plan of the applier compares it with the live data).</summary>
    public async Task<Dictionary<Guid, string?>> MarkedRoutesAsync(CancellationToken ct = default) =>
        (await db.QueryAsync("select id, maintenance_details from routes where maintenance_until is not null and not removal_asked", r => (r.GetGuid(0), r.TextOrNull(1)), ct)).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Every host a route stands for (the wildcard names as they are: <c>*.example.com</c>), of the domains that are on: what an address in "details" may name.</summary>
    public async Task<List<string>> ServedHostsAsync(CancellationToken ct = default) =>
        await db.QueryAsync($"select distinct {HostSql} from routes r join domains d on d.id = r.domain_id where d.enabled and not r.removal_asked", r => r.GetString(0), ct);

    /// <summary>The audit is kept 90 days.</summary>
    public Task<int> TrimAuditAsync(CancellationToken ct = default) => db.ExecAsync("delete from app_audit where at < $1", ct, clock.GetUtcNow() - AuditKeep);

    // ---------- the state of a host: the certificate

    public async Task<CertificateInfo?> CertificateAsync(string host, string domainName, CancellationToken ct = default)
    {
        var row = await db.FirstAsync("select issuer, not_before, not_after, names, error from certificate_checks where subject = $1 or subject = $2 order by (subject = $1) desc limit 1",
            r => new CertificateInfo(r.TextOrNull(0), r.IsDBNull(1) ? null : r.Time(1), r.IsDBNull(2) ? null : r.Time(2), r.GetFieldValue<string[]>(3), r.TextOrNull(4)), ct, host, "*." + domainName);
        return row;
    }
}
