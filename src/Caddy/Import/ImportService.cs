using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Auth;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Import;

public sealed record ImportBody(string? Host, int? Port, string? Database, string? User, string? Password);
public sealed record ImportReport(bool DryRun, IReadOnlyList<ReportItem> Actions, IReadOnlyList<ReportItem> Skipped, IReadOnlyList<ReportItem> Notes);

/// <summary>
/// Reads the old app's PostgreSQL schema <c>caddy_ui</c> read-only, maps it (<see cref="ImportMapper"/>) and, unless it is a dry run, writes it in one transaction.
/// The connection string comes from the administrator for one call and is never stored or logged. Running it twice changes nothing the second time:
/// <c>import_map</c> remembers which old row became which new row.
/// </summary>
public sealed class ImportService(NpgsqlDataSource db, Caddy.Protection.BlockService blockService, TimeProvider clock)
{
    private static async Task<T?> Scalar<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        return await cmd.ExecuteScalarAsync(ct) is { } v and not DBNull ? (T)v : default;
    }

    private const string Provider = "dns_providers", Domain = "managed_domains", Route = "managed_routes", Block = "ip_block_rules";

    public async Task<Result<ImportReport>> RunAsync(NpgsqlConnectionStringBuilder connection, bool dryRun, CancellationToken ct)
    {
        OldData old;
        try { old = await ReadAsync(connection, ct); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or System.Net.Sockets.SocketException or TimeoutException)
        {
            // a short reason, never the driver's own text: this answer would otherwise show an administrator what any address, port or name answers
            var why = e switch { PostgresException { SqlState: "28P01" or "28000" } => "login", PostgresException { SqlState: "3D000" } => "database", PostgresException => "database", TimeoutException => "timeout", _ => "connect" };
            return new Error(ErrorKind.Invalid, "import.connect." + why, "The old database cannot be read with these details.");
        }
        var plan = ImportMapper.Map(old);
        var actions = new List<ReportItem>(); var skipped = new List<ReportItem>(plan.Skipped);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        async Task<Guid?> Mapped(string table, Guid oldId) => await Scalar<Guid?>(conn, tx, "select new_id from import_map where old_table = $1 and old_id = $2", ct, table, oldId);
        async Task Remember(string table, Guid oldId, Guid newId) =>
            await conn.ExecAsync(tx, "insert into import_map (old_table, old_id, new_id) values ($1, $2, $3) on conflict (old_table, old_id) do update set new_id = excluded.new_id, imported_at = now()", ct, table, oldId, newId);

        var providerIds = new Dictionary<Guid, Guid>();
        foreach (var p in plan.Providers)
        {
            if (await Mapped(Provider, p.OldId) is { } existing)
            {
                providerIds[p.OldId] = existing;
                actions.Add(new("provider.update", p.Label));
                if (!dryRun) await conn.ExecAsync(tx, "update dns_providers set label = $2, customer_number = case when octet_length(secret_box) = 0 then $3 else customer_number end where id = $1", ct, existing, p.Label, p.CustomerNumber);
                continue;
            }
            var byLabel = await Scalar<Guid?>(conn, tx, "select id from dns_providers where label = $1", ct, p.Label);
            if (byLabel is { } same) { providerIds[p.OldId] = same; actions.Add(new("provider.adopt", p.Label)); if (!dryRun) await Remember(Provider, p.OldId, same); continue; }
            var id = Ids.New(); providerIds[p.OldId] = id;
            actions.Add(new("provider.create", p.Label));
            // no secret is taken: an empty value marks "secret missing" until the owner enters it, and the apply refuses until then
            if (!dryRun) { await conn.ExecAsync(tx, "insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, 'netcup', $2, $3, '', $4)", ct, id, p.Label, p.CustomerNumber, Array.Empty<byte>()); await Remember(Provider, p.OldId, id); }
        }

        var domainIds = new Dictionary<Guid, Guid>();
        foreach (var d in plan.Domains)
        {
            Guid? provider = d.OldProviderId is { } op && providerIds.TryGetValue(op, out var np) ? np : null;
            if (await Mapped(Domain, d.OldId) is { } existing)
            {
                domainIds[d.OldId] = existing;
                actions.Add(new("domain.update", d.Name));
                if (!dryRun) await conn.ExecAsync(tx, "update domains set cert_plan = $2, cover_apex = $3, challenge = $4, dns_provider_id = $5, enabled = case when $6 then enabled else enabled end where id = $1", ct, existing, d.CertPlan, d.CoverApex, d.Challenge, provider, d.Enabled);
                continue;
            }
            if (await Scalar<Guid?>(conn, tx, "select id from domains where name = $1", ct, d.Name) is { } same)
            {
                domainIds[d.OldId] = same; actions.Add(new("domain.adopt", d.Name));   // a domain made by hand keeps its settings; the routes attach to it
                if (!dryRun) await Remember(Domain, d.OldId, same);
                continue;
            }
            var id = Ids.New(); domainIds[d.OldId] = id;
            actions.Add(new("domain.create", d.Name));
            if (!dryRun) { await conn.ExecAsync(tx, "insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled) values ($1, $2, $3, $4, $5, $6, $7)", ct, id, d.Name, d.CertPlan, d.CoverApex, d.Challenge, provider, d.Enabled); await Remember(Domain, d.OldId, id); }
        }

        foreach (var pr in plan.Routes)
        {
            var r = pr.Route;
            var domainId = domainIds[pr.OldDomainId];
            var name = (r.Label.Length == 0 ? "" : r.Label + ".") + "…" + (r.PathPrefix == "/" ? "" : r.PathPrefix);
            var mapped = await Mapped(Route, pr.OldId);
            var clash = r.Enabled ? await Scalar<Guid?>(conn, tx, "select id from routes where domain_id = $1 and label = $2 and path_prefix = $3 and enabled and id <> coalesce($4, '00000000-0000-0000-0000-000000000000'::uuid)", ct, domainId, r.Label, r.PathPrefix, mapped) : null;
            var subject = $"{r.Label}{(r.Label.Length > 0 ? "." : "")}{(plan.Domains.First(d => d.OldId == pr.OldDomainId).Name)}{(r.PathPrefix == "/" ? "" : r.PathPrefix)}";
            if (clash is not null) { skipped.Add(new("route.exists", subject)); continue; }
            var args = new object?[] { r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls, r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected };
            if (mapped is { } existing)
            {
                actions.Add(new("route.update", subject));
                if (!dryRun) await conn.ExecAsync(tx,
                    "update routes set domain_id = $2, label = $3, path_prefix = $4, kind = $5, position = $6, enabled = case when $7 then enabled else enabled end, cert_source = $8, upstream_host = $9, upstream_port = $10, upstream_tls = $11, upstream_tls_skip_verify = $12, preserve_host = $13, redirect_target = $14, redirect_permanent = $15, custom_text = $16, custom_adapted = $17::text::jsonb, answer_status = $18, answer_body = $19, note = $20, protected = case when $21 then protected else protected end, updated_at = now() where id = $1",
                    ct, [existing, domainId, .. args]);
                continue;
            }
            var id = Ids.New();
            actions.Add(new("route.create", subject));
            if (!dryRun)
            {
                await conn.ExecAsync(tx,
                    "insert into routes (id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify, preserve_host, redirect_target, redirect_permanent, custom_text, custom_adapted, answer_status, answer_body, note, protected) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17::text::jsonb, $18, $19, $20, $21)",
                    ct, [id, domainId, .. args]);
                await Remember(Route, pr.OldId, id);
            }
        }

        // blocks: marked as imported, never longer than a year, an old one without an end gets 30 days; the owner's own addresses and the never-block list are not touched
        var prot = Caddy.Protection.ProtectionSettings.Read(await new Base.Web.Settings.SettingsStore(db).GetInstanceAsync(ct));
        var now = clock.GetUtcNow();
        foreach (var b in plan.Blocks)
        {
            var subject = b.Address; var address = Caddy.Protection.AddressRules.Normalize(b.Address)!;
            if (await Mapped(Block, b.OldId) is not null) { actions.Add(new("block.update", subject)); continue; }   // made before: kept as it is (a release here stays released)
            if (Caddy.Protection.AddressRules.InNetworks(address, prot.Allowlist) || await Scalar<bool>(conn, tx, "select exists (select 1 from block_trusted where address = $1::inet)", ct, subject)) { skipped.Add(new("block.protected", subject)); continue; }
            if (await Scalar<bool>(conn, tx, "select exists (select 1 from blocks where address = $1::inet and released_at is null and expires_at > $2)", ct, subject, now)) { skipped.Add(new("block.exists", subject)); continue; }
            var expires = b.ExpiresAt is { } e ? (e > now.AddDays(365) ? now.AddDays(365) : e) : now.AddDays(30);
            var id = Ids.New();
            actions.Add(new("block.create", subject, b.ExpiresAt is null ? "30" : null));
            if (!dryRun)
            {
                await conn.ExecAsync(tx, "insert into blocks (id, address, reason, source, rule, rule_numbers, created_at, expires_at, actor_id, actor_name) values ($1, $2::inet, $3, 'import', null, '{}', $4, $5, null, 'import')", ct, id, subject, b.Reason.Length == 0 ? "imported" : b.Reason, now, expires);
                await Remember(Block, b.OldId, id);
            }
        }

        if (dryRun) await tx.RollbackAsync(ct); else { await tx.CommitAsync(ct); if (plan.Blocks.Count > 0) await blockService.SyncFileAsync(ct); }
        return new ImportReport(dryRun, actions, skipped, plan.Notes);
    }

    /// <summary>Reads the old schema in a read-only transaction. Nothing is changed in the old database, whatever role the string names.</summary>
    private static async Task<OldData> ReadAsync(NpgsqlConnectionStringBuilder builder, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        await conn.ExecAsync(tx, "set transaction read only", ct);

        static JsonNode? Json(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : JsonNode.Parse(r.GetString(i));
        async Task<List<T>> Q<T>(string sql, Func<NpgsqlDataReader, T> map)
        {
            await using var cmd = conn.Cmd(tx, sql);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            var list = new List<T>();
            while (await rd.ReadAsync(ct)) list.Add(map(rd));
            return list;
        }
        var providers = await Q("select id, provider_type, label, config_json::text from caddy_ui.dns_providers order by label", r => new OldProvider(r.GetGuid(0), r.GetString(1), r.GetString(2), Json(r, 3)));
        var domains = await Q("select id, name, enabled, default_certificate_mode, dns_provider_id, config_json::text from caddy_ui.managed_domains order by name",
            r => new OldDomain(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), Json(r, 5)));
        var routes = await Q("select r.id, r.name, r.domain_id, r.subdomain, r.host, r.kind, r.enabled, r.sort_order, r.certificate_mode, r.access_group_id, g.name, r.config_json::text from caddy_ui.managed_routes r left join caddy_ui.access_groups g on g.id = r.access_group_id",
            r => new OldRoute(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetBoolean(6), r.GetInt32(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.TextOrNull(10), Json(r, 11)));
        var blocks = await Q("select id, address_or_network::text, coalesce(reason, ''), expires_at from caddy_ui.ip_block_rules where enabled and released_at is null and (expires_at is null or expires_at > now()) order by created_at",
            r => new OldBlock(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3)));
        var groups = await Q("select count(*)::int from caddy_ui.access_groups", r => r.GetInt32(0));
        var credentials = await Q("select count(*)::int from caddy_ui.access_credentials", r => r.GetInt32(0));
        await tx.RollbackAsync(ct);   // nothing to keep: the transaction only read
        return new OldData(providers, domains, routes, blocks, groups[0], credentials[0]);
    }
}

internal static class ImportEndpoints
{
    public static void MapImport(this IEndpointRouteBuilder app)
    {
        async Task<IResult> Handle(ImportBody body, ImportService import, bool dryRun, HttpContext ctx)
        {
            // the connection is built from fields (never a free connection string: it could carry any driver option), each checked
            var v = new Validator();
            var host = v.Text("host", body.Host, 253);
            if (host.Length > 0 && !(System.Net.IPAddress.TryParse(host, out _) || ProxyValidator.IsUpstreamHost(host))) v.Fail("host", Validator.NotValid);
            var port = body.Port ?? 5432;
            if (port is < 1 or > 65535) v.Fail("port", Validator.OutOfRange);
            var database = v.Text("database", body.Database, 63); var user = v.Text("user", body.User, 63);
            foreach (var (name, value) in new[] { ("database", database), ("user", user) }) if (value.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9_.-]+$")) v.Fail(name, Validator.NotValid);
            var password = v.Text("password", body.Password, 200);
            if (password.Any(char.IsControl)) v.Fail("password", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var connection = new NpgsqlConnectionStringBuilder { Host = host, Port = port, Database = database, Username = user, Password = password, Timeout = 10, CommandTimeout = 30, Pooling = false };
            return (await import.RunAsync(connection, dryRun, ctx.RequestAborted)).ToHttp(Results.Ok);
        }
        app.MapPost("/api/import/preview", (ImportBody body, ImportService import, HttpContext ctx) => Handle(body, import, true, ctx)).RequireRole(Roles.Admin);
        app.MapPost("/api/import/run", (ImportBody body, ImportService import, HttpContext ctx) => Handle(body, import, false, ctx)).RequireRole(Roles.Admin);
    }
}
