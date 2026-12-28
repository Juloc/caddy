using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Caddy.Proxy;

/// <summary>A provider as the interface sees it: never the secret.</summary>
public sealed record ProviderView(Guid Id, string Kind, string Label, string CustomerNumber, string Endpoint, DateTimeOffset CreatedAt, bool HasSecret);

/// <summary>
/// The data of the installation in plain SQL: providers, domains, routes (ARCHITECTURE.md, section 1). Nothing here talks to Caddy; an edit changes the
/// tables only, and the apply is the one thing that changes the proxy. These rows belong to the installation, not to one person (DATA-03):
/// who may change them is decided at the endpoint (SEC-03).
/// </summary>
public sealed class ProxyStore(NpgsqlDataSource db, SecretBox box)
{
    // ---------- providers

    private const string ProviderColumns = "id, kind, label, customer_number, endpoint, created_at, length(secret_box) > 0";
    private static ProviderView ReadProvider(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5), r.GetBoolean(6));

    public Task<List<ProviderView>> ProvidersAsync(CancellationToken ct = default) =>
        db.QueryAsync($"select {ProviderColumns} from dns_providers order by label", ReadProvider, ct);

    public async Task<Page<ProviderView>> ProvidersPageAsync(PageRequest page, CancellationToken ct = default)
    {
        var after = Cursor.TryDecode(page.Cursor, 1, out var parts) ? parts[0] : null;
        var rows = await db.QueryAsync($"select {ProviderColumns} from dns_providers where $1::text is null or label > $1 order by label limit $2", ReadProvider, ct, after, page.Limit + 1);
        return Page<ProviderView>.From(rows, page.Limit, p => Cursor.Encode(p.Label));
    }

    public Task<ProviderView?> FindProviderAsync(Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {ProviderColumns} from dns_providers where id = $1", ReadProvider, ct, id);

    public async Task<Result<ProviderView>> CreateProviderAsync(string label, string customerNumber, string endpoint, string apiKey, string apiPassword, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            return (await db.FirstAsync($"insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, 'netcup', $2, $3, $4, $5) returning {ProviderColumns}",
                ReadProvider, ct, id, label, customerNumber, endpoint, box.Encrypt(SecretJson(apiKey, apiPassword), id)))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("provider.label_taken", "A provider with this label exists."); }
    }

    /// <summary>Changes the visible fields; a new secret only when both parts are given (empty = keep the stored one).</summary>
    public async Task<Result<ProviderView?>> UpdateProviderAsync(Guid id, string label, string customerNumber, string endpoint, string? apiKey, string? apiPassword, CancellationToken ct = default)
    {
        try
        {
            if (!string.IsNullOrEmpty(apiKey) && !string.IsNullOrEmpty(apiPassword))
                return await db.FirstAsync($"update dns_providers set label = $2, customer_number = $3, endpoint = $4, secret_box = $5 where id = $1 returning {ProviderColumns}",
                    ReadProvider, ct, id, label, customerNumber, endpoint, box.Encrypt(SecretJson(apiKey, apiPassword), id));
            return await db.FirstAsync($"update dns_providers set label = $2, customer_number = $3, endpoint = $4 where id = $1 returning {ProviderColumns}",
                ReadProvider, ct, id, label, customerNumber, endpoint);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("provider.label_taken", "A provider with this label exists."); }
    }

    public async Task<Result<bool>> DeleteProviderAsync(Guid id, CancellationToken ct = default)
    {
        try { return await db.ExecAsync("delete from dns_providers where id = $1", ct, id) == 1; }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return Error.Conflict("provider.in_use", "A domain uses this provider."); }
    }

    private static string SecretJson(string key, string password) => new JsonObject { ["api_key"] = key, ["api_password"] = password }.ToJsonString();

    /// <summary>The decrypted secret of a provider, for the secret files and the connection test only; null when it cannot be read.</summary>
    public async Task<(string ApiKey, string ApiPassword)?> SecretAsync(Guid providerId, CancellationToken ct = default)
    {
        var sealedValue = await db.ScalarAsync<byte[]>("select secret_box from dns_providers where id = $1", ct, providerId);
        if (sealedValue is null || box.Decrypt(sealedValue, providerId) is not { } json) return null;
        var node = JsonNode.Parse(json)!;
        return ((string)node["api_key"]!, (string)node["api_password"]!);
    }

    // ---------- domains

    internal const string DomainColumns = "id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards";
    internal static DomainData ReadDomain(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.GetFieldValue<string[]>(7));

    public Task<List<DomainData>> DomainsAsync(CancellationToken ct = default) =>
        db.QueryAsync(DomainsSql, ReadDomain, ct);

    public async Task<Page<DomainData>> DomainsPageAsync(PageRequest page, CancellationToken ct = default)
    {
        var after = Cursor.TryDecode(page.Cursor, 1, out var parts) ? parts[0] : null;
        var rows = await db.QueryAsync($"select {DomainColumns} from domains where $1::text is null or name > $1 order by name limit $2", ReadDomain, ct, after, page.Limit + 1);
        return Page<DomainData>.From(rows, page.Limit, d => Cursor.Encode(d.Name));
    }

    public Task<DomainData?> FindDomainAsync(Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {DomainColumns} from domains where id = $1", ReadDomain, ct, id);

    public async Task<Result<DomainData>> CreateDomainAsync(DomainData d, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            return (await db.FirstAsync($"insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards) values ($1, $2, $3, $4, $5, $6, $7, $8) returning {DomainColumns}",
                ReadDomain, ct, id, d.Name, d.CertPlan, d.CoverApex, d.Challenge, d.DnsProviderId, d.Enabled, d.Extra.ToArray()))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("domain.name_taken", "This domain exists."); }
    }

    public async Task<Result<DomainData?>> UpdateDomainAsync(DomainData d, CancellationToken ct = default)
    {
        try
        {
            return await db.FirstAsync($"update domains set name = $2, cert_plan = $3, cover_apex = $4, challenge = $5, dns_provider_id = $6, enabled = $7, extra_wildcards = $8 where id = $1 returning {DomainColumns}",
                ReadDomain, ct, d.Id, d.Name, d.CertPlan, d.CoverApex, d.Challenge, d.DnsProviderId, d.Enabled, d.Extra.ToArray());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("domain.name_taken", "This domain exists."); }
    }

    public async Task<Result<bool>> DeleteDomainAsync(Guid id, CancellationToken ct = default)
    {
        try { return await db.ExecAsync("delete from domains where id = $1", ct, id) == 1; }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return Error.Conflict("domain.in_use", "Routes use this domain."); }
    }

    // ---------- routes

    internal const string RouteColumns =
        "id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify, preserve_host, " +
        "redirect_target, redirect_permanent, custom_text, custom_adapted::text, answer_status, answer_body, note, protected, access_group_id, made_by, home_only, abroad_path, maintenance_until is not null, maintenance_details, world";

    /// <summary>How many columns <see cref="RouteColumns"/> has: whatever a statement selects after them starts at this ordinal.</summary>
    internal const int RouteColumnCount = 28;

    internal static RouteData ReadRoute(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetBoolean(6), r.GetString(7),
        r.TextOrNull(8), r.IsDBNull(9) ? null : r.GetInt32(9), r.GetBoolean(10), r.GetBoolean(11), r.GetBoolean(12),
        r.TextOrNull(13), r.GetBoolean(14), r.TextOrNull(15), r.TextOrNull(16) is { } adapted ? JsonNode.Parse(adapted) : null,
        r.IsDBNull(17) ? null : r.GetInt32(17), r.TextOrNull(18), r.GetString(19), r.GetBoolean(20), r.IsDBNull(21) ? null : r.GetGuid(21), r.IsDBNull(22) ? null : r.GetGuid(22), r.GetBoolean(23), r.TextOrNull(24), r.GetBoolean(25), r.TextOrNull(26), r.GetBoolean(27));

    public Task<List<RouteData>> RoutesAsync(CancellationToken ct = default) =>
        db.QueryAsync($"select {RouteColumns} from routes order by domain_id, label, path_prefix, position, id", ReadRoute, ct);

    public Task<RouteData?> FindRouteAsync(Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {RouteColumns} from routes where id = $1", ReadRoute, ct, id);

    public async Task<Result<RouteData>> CreateRouteAsync(RouteData r, CancellationToken ct = default)
    {
        try
        {
            return (await db.FirstAsync(
                $"""
                 insert into routes (id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify,
                                     preserve_host, redirect_target, redirect_permanent, custom_text, custom_adapted, answer_status, answer_body, note, protected, access_group_id, abroad_path, world)
                 values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17::text::jsonb, $18, $19, $20, $21, $22, $23, $24)
                 returning {RouteColumns}
                 """, ReadRoute, ct, Ids.New(), r.DomainId, r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls,
                r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected, r.AccessGroupId, r.AbroadPath, r.World))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }

    public async Task<Result<RouteData?>> UpdateRouteAsync(RouteData r, CancellationToken ct = default)
    {
        try
        {
            return await db.FirstAsync(
                $"""
                 update routes set domain_id = $2, label = $3, path_prefix = $4, kind = $5, position = $6, enabled = $7, cert_source = $8, upstream_host = $9, upstream_port = $10,
                        upstream_tls = $11, upstream_tls_skip_verify = $12, preserve_host = $13, redirect_target = $14, redirect_permanent = $15, custom_text = $16,
                        custom_adapted = $17::text::jsonb, answer_status = $18, answer_body = $19, note = $20, protected = $21, access_group_id = $22, abroad_path = $23, world = $24, updated_at = now()
                 where id = $1 returning {RouteColumns}
                 """, ReadRoute, ct, r.Id, r.DomainId, r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls,
                r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected, r.AccessGroupId, r.AbroadPath, r.World);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("route.duplicate", "A route for this host and prefix exists."); }
    }

    /// <summary>
    /// Deletes a route. One made by an app leaves a row in <c>app_removed</c> (reason removed_by_owner), so the app's next GET says so, unless the app itself had asked for
    /// the removal. The two statements are one (DATA-01).
    /// </summary>
    public async Task<bool> DeleteRouteAsync(Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<long>(
            """
            with d as (delete from routes where id = $1 returning made_by, removal_asked, domain_id, label, path_prefix),
                 c as (delete from app_access_choices c using d r where r.made_by is not null and c.domain_id = r.domain_id and c.label = r.label and c.path_prefix = r.path_prefix),
                 r as (insert into app_removed (grant_id, host, reason, at)
                       select d.made_by, case when d.label = '' then dm.name else d.label || '.' || dm.name end, 'removed_by_owner', now()
                       from d join domains dm on dm.id = d.domain_id where d.made_by is not null and not d.removal_asked
                       on conflict (grant_id, host) do update set reason = excluded.reason, at = excluded.at)
            select count(*) from d
            """, ct, id) == 1;

    /// <summary>The shown name of the apps that made these routes (the route list marks them "made by").</summary>
    public async Task<Dictionary<Guid, string>> AppLabelsAsync(IEnumerable<Guid> grantIds, CancellationToken ct = default)
    {
        var ids = grantIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        return (await db.QueryAsync("select id, label from app_grants where id = any($1)", r => (r.GetGuid(0), r.GetString(1)), ct, (object)ids)).ToDictionary(x => x.Item1, x => x.Item2);
    }

    // ---------- the wanted state as a whole

    /// <summary>The wanted state: what a revision stores and what the builder reads. Providers show only whether a secret exists.</summary>
    public async Task<Snapshot> SnapshotAsync(CancellationToken ct = default) => new(
        await db.QueryAsync(ProvidersSql, ReadProviderData, ct),
        await DomainsAsync(ct),
        await SnapshotRoutesAsync(ct));

    /// <summary>The three reads of the snapshot as text and readers: the apply pages read them in one trip (ApplyReads), and must read the same rows.</summary>
    internal const string ProvidersSql = "select id, kind, label, customer_number, endpoint, length(secret_box) > 0 from dns_providers order by label";
    internal static ProviderData ReadProviderData(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5));
    internal static readonly string DomainsSql = $"select {DomainColumns} from domains order by name";
    internal static readonly string WantedRoutesSql = $"select {RouteColumns} from routes where not removal_asked and (made_by is null or exists (select 1 from app_grants g where g.id = routes.made_by and g.enabled)) order by domain_id, label, path_prefix, position, id";

    /// <summary>
    /// The routes that are wanted: not those an app asked to delete (they must never go live) and not those of an app whose grant is switched off (neither the owner's apply nor
    /// "back to this revision" can make them live; ARCHITECTURE.md, section 11).
    /// </summary>
    private Task<List<RouteData>> SnapshotRoutesAsync(CancellationToken ct) =>
        db.QueryAsync(WantedRoutesSql, ReadRoute, ct);

    /// <summary>
    /// The routes of an older revision as they may be restored: a route an app made becomes the owner's own (the grant may have changed or be gone, and the old name was never
    /// checked against today's grant); a route of an app whose grant is switched off is left out.
    /// </summary>
    public async Task<List<RouteData>> RestorableRoutesAsync(IEnumerable<RouteData> routes, CancellationToken ct = default) =>
        RestorableRoutes(routes, await DisabledGrantsAsync(ct));

    public static List<RouteData> RestorableRoutes(IEnumerable<RouteData> routes, IReadOnlySet<Guid> disabledGrants) =>
        [.. routes.Where(r => r.MadeBy is not { } g || !disabledGrants.Contains(g)).Select(r => r with { MadeBy = null })];

    /// <summary>"Back to this one" (one rule for the apply and its page): the data of the older revision with the providers as they are now, and only when every provider it names still exists.</summary>
    public static Result<Snapshot> BackTo(Snapshot now, Snapshot old, IReadOnlySet<Guid> disabledGrants, IReadOnlySet<SignInChoice>? signIn = null)
    {
        if (old.Domains.Any(d => d.DnsProviderId is { } p && now.Providers.All(x => x.Id != p))) return Error.Conflict("back_to.provider_missing", "A DNS provider of that revision no longer exists.");
        // a wait page mark (section 15) belongs to the moment, not to a revision: a route that is still there keeps the mark it has now, and an old revision's mark never comes back
        var marks = now.Routes.Where(r => r.Maintenance).ToDictionary(r => r.Id);
        return new Snapshot(now.Providers, old.Domains, [.. RestorableRoutes(old.Routes, disabledGrants).Select(r => marks.TryGetValue(r.Id, out var m) ? r with { Maintenance = true, MaintenanceDetails = m.MaintenanceDetails } : r with { Maintenance = false, MaintenanceDetails = null })
            // an address the administrator put behind the sign-in never runs open again, whatever the older data says (ARCHITECTURE.md, section 11)
            // the address is the domain's number, or its name when the domain was deleted and made again since
            .Select(r => signIn?.Any(s => s.Label == r.Label && s.Path == r.PathPrefix && (s.Domain == r.DomainId || s.Name == old.Domains.FirstOrDefault(d => d.Id == r.DomainId)?.Name)) == true ? r with { Protected = true } : r)]);
    }

    /// <summary>One address an administrator put behind the sign-in, with its domain's number and today's name.</summary>
    public sealed record SignInChoice(Guid Domain, string Label, string Path, string Name);

    /// <summary>The addresses an administrator put behind the sign-in (app_access_choices).</summary>
    public const string SignInChoicesSql = "select c.domain_id, c.label, c.path_prefix, d.name from app_access_choices c join domains d on d.id = c.domain_id where c.protected";
    public static SignInChoice ReadSignInChoice(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3));
    public async Task<HashSet<SignInChoice>> SignInChoicesAsync(CancellationToken ct = default) => (await db.QueryAsync(SignInChoicesSql, ReadSignInChoice, ct)).ToHashSet();

    public async Task<HashSet<Guid>> DisabledGrantsAsync(CancellationToken ct = default) => (await db.QueryAsync("select id from app_grants where not enabled", r => r.GetGuid(0), ct)).ToHashSet();
}
