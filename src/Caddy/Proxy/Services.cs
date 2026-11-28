using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace Caddy.Proxy;

public sealed class SnapshotSource(ProxyStore store) : ISnapshotSource
{
    public Task<Snapshot> ReadAsync(CancellationToken ct) => store.SnapshotAsync(ct);
}

public sealed class ProxySettingsSource(SettingsStore store, Caddy.Shield.ShieldService? shield = null) : IProxySettingsSource
{
    public async Task<ProxySettings> ReadAsync(CancellationToken ct)
    {
        var stored = await store.GetInstanceAsync(ct);
        var settings = ProxySettingRules.Read(stored);
        // the block lists and the country rule: the choice from the settings, the ranges from what is stored now (ARCHITECTURE.md, section 12)
        return shield is null ? settings : settings with { Shield = await shield.BuildAsync(Caddy.Shield.ShieldService.ChoiceFrom(stored), ct) };
    }
}

/// <summary>One apply at a time: an in-process lock first, then a PostgreSQL advisory lock held on its own connection until the apply ends.</summary>
public sealed class PgApplyLock(NpgsqlDataSource db) : IApplyLock
{
    private const long Key = 0x43414444_59415031;   // "CADDYAP1"
    private static readonly SemaphoreSlim Local = new(1, 1);

    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct)
    {
        if (!await Local.WaitAsync(0, ct)) return null;
        NpgsqlConnection? conn = null;
        try
        {
            conn = await db.OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "select pg_try_advisory_lock($1)";
            cmd.Parameters.Add(new NpgsqlParameter { Value = Key });
            if (await cmd.ExecuteScalarAsync(ct) is true) return new Held(conn);
            await conn.DisposeAsync(); Local.Release();
            return null;
        }
        catch { if (conn is not null) await conn.DisposeAsync(); Local.Release(); throw; }
    }

    private sealed class Held(NpgsqlConnection conn) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await using var cmd = conn.CreateCommand(); cmd.CommandText = "select pg_advisory_unlock($1)"; cmd.Parameters.Add(new NpgsqlParameter { Value = Key }); await cmd.ExecuteScalarAsync(); }
            finally { await conn.DisposeAsync(); Local.Release(); }
        }
    }
}

/// <summary>
/// The secret files of the DNS module (section 5): the only place a provider secret exists unencrypted. Written by temp file and rename, mode 0440, in the
/// directory the proxy mounts read-only. Files of providers that are gone are removed.
/// </summary>
public sealed class SecretFiles(ProxyStore store, Caddy.Gate.GateService gate) : ISecretFiles
{
    public async Task<Result<SecretSync>> SyncAsync(Snapshot data, ProxySettings settings, CancellationToken ct, bool readOnly = false)
    {
        var dir = settings.SecretDirectory;
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);   // what the files held before this sync (null = there was none)
        try
        {
            if (!readOnly) Directory.CreateDirectory(dir);
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var provider in data.Providers.Where(p => data.Domains.Any(d => d.Enabled && d.DnsProviderId == p.Id)))
            {
                if (await store.SecretAsync(provider.Id, ct) is not { } secret) return Fail(dir, previous, new Error(ErrorKind.Failed, "secrets.unreadable", $"The secret of provider '{provider.Label}' cannot be read."));
                if (readOnly)
                {
                    if (!Same(dir, ConfigBuilder.SecretName(provider.Id, "KEY"), secret.ApiKey) || !Same(dir, ConfigBuilder.SecretName(provider.Id, "PASS"), secret.ApiPassword)) return new Error(ErrorKind.Conflict, "secrets.would_change", "A secret file would change.");
                    continue;
                }
                Write(dir, ConfigBuilder.SecretName(provider.Id, "KEY"), secret.ApiKey, wanted, previous);
                Write(dir, ConfigBuilder.SecretName(provider.Id, "PASS"), secret.ApiPassword, wanted, previous);
            }
            // the gate's secret, only while some protected route is switched on (then the proxy reads it at every request)
            var domainsOn = data.Domains.Where(d => d.Enabled).Select(d => d.Id).ToHashSet();
            if (data.Routes.Any(r => r.Enabled && r.Protected && domainsOn.Contains(r.DomainId)))
            {
                if (readOnly) { if (!Same(dir, "GATE_SECRET", await gate.SecretAsync(ct))) return new Error(ErrorKind.Conflict, "secrets.would_change", "A secret file would change."); }
                else Write(dir, "GATE_SECRET", await gate.SecretAsync(ct), wanted, previous);
            }
            if (readOnly) return new SecretSync(false, _ => Task.CompletedTask, _ => Task.CompletedTask);   // nothing was written, and no file nobody names is deleted either
            var stale = Directory.EnumerateFiles(dir).Where(f => IsOurs(Path.GetFileName(f)) && !wanted.Contains(Path.GetFileName(f))).ToList();
            return new SecretSync(previous.Count > 0 || stale.Count > 0,
                _ => { Restore(dir, previous); return Task.CompletedTask; },
                _ => { foreach (var f in stale) File.Delete(f); if (stale.Count > 0) SyncDirectory(dir); return Task.CompletedTask; });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(dir, previous, new Error(ErrorKind.Failed, "secrets.write_failed", e.Message));
        }
    }

    private static bool Same(string dir, string name, string value) { var path = Path.Combine(dir, name); return File.Exists(path) && File.ReadAllText(path) == value; }

    private static bool IsOurs(string name) => name.StartsWith("DNSP_", StringComparison.Ordinal) || name == "GATE_SECRET";

    /// <summary>A sync that stops half way puts back what it had changed.</summary>
    private static Error Fail(string dir, Dictionary<string, string?> previous, Error error) { try { Restore(dir, previous); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the original error is the one to report */ } return error; }

    private static void Restore(string dir, Dictionary<string, string?> previous)
    {
        foreach (var (name, content) in previous)
        {
            var path = Path.Combine(dir, name);
            if (content is null) { if (File.Exists(path)) File.Delete(path); }
            else Replace(dir, name, content);
        }
        if (previous.Count > 0) SyncDirectory(dir);
    }

    private static void Write(string dir, string name, string value, HashSet<string> wanted, Dictionary<string, string?> previous)
    {
        wanted.Add(name);
        var path = Path.Combine(dir, name);
        var before = File.Exists(path) ? File.ReadAllText(path) : null;
        if (before == value) return;
        previous[name] = before;
        Replace(dir, name, value);
        SyncDirectory(dir);
    }

    /// <summary>Temp file, written and flushed to disk, then renamed over the old one. A temp file left by an earlier failure (read-only, 0440) is removed first, or it would block the write.</summary>
    private static void Replace(string dir, string name, string value)
    {
        var path = Path.Combine(dir, name);
        var temp = path + ".tmp";
        if (File.Exists(temp)) File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;   // 0640 while it is written, 0440 when it is in place
        using (var fs = new FileStream(temp, options)) { fs.Write(System.Text.Encoding.UTF8.GetBytes(value)); fs.Flush(flushToDisk: true); }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        File.Move(temp, path, overwrite: true);
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int close(int fd);

    /// <summary>Flushes the directory entry (the rename) to disk. Best effort on other systems.</summary>
    private static void SyncDirectory(string dir)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fd = open(dir, 0 /* O_RDONLY */);
        if (fd < 0) return;
        try { fsync(fd); } finally { close(fd); }
    }
}

/// <summary>The history in plain SQL (ARCHITECTURE.md, section 1). History survives the deletion of a person: the name is kept next to the id.</summary>
public sealed class RevisionStore(NpgsqlDataSource db) : IRevisionStore
{
    public const int KeepConfigs = 100;
    private const string Columns = "id, created_at, actor_id, actor_name, reason, kind, restored_from, state, error_code, error_detail, digest, applied_at, changes::text";

    private static Revision Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.Time(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5),
        r.IsDBNull(6) ? null : r.GetGuid(6), r.GetString(7), r.TextOrNull(8), r.TextOrNull(9), r.GetString(10), r.IsDBNull(11) ? null : r.Time(11), r.IsDBNull(12) ? [] : JsonSerializer.Deserialize<List<Change>>(r.GetString(12), Changes.Json) ?? []);

    public async Task<Revision> InsertAsync(NewRevision n, CancellationToken ct)
    {
        var id = Ids.New();
        if (n.Settings?.Shield is { } sh) { await SaveSetAsync(sh.ListsDigest, sh.ListRanges, ct); await SaveSetAsync(sh.CountriesDigest, sh.CountryRanges, ct); }
        return (await db.FirstAsync(
            $"insert into revisions (id, actor_id, actor_name, reason, kind, restored_from, data, config, digest, state, error_code, error_detail, changes, settings) values ($1, $2, $3, $4, $5, $6, $7::text::jsonb, $8::text::jsonb, $9, $10, $11, $12, $13::text::jsonb, $14::text::jsonb) returning {Columns}",
            Read, ct, id, n.ActorId, n.ActorName, n.Reason, n.Kind, n.RestoredFrom, JsonSerializer.Serialize(n.Data, Changes.Json), n.ConfigJson, n.Digest, n.State, n.ErrorCode, n.ErrorDetail, JsonSerializer.Serialize(n.Changes ?? [], Changes.Json), n.Settings is null ? null : JsonSerializer.Serialize(n.Settings, Changes.Json)))!;
    }

    public async Task AddStepsAsync(Guid revisionId, IReadOnlyList<RevisionStep> steps, CancellationToken ct)
    {
        foreach (var s in steps)
            await db.ExecAsync("insert into revision_steps (revision_id, seq, name, state, detail, at) values ($1, $2, $3, $4, $5::text::jsonb, $6) on conflict (revision_id, seq) do update set state = excluded.state, detail = excluded.detail",
                ct, revisionId, s.Seq, s.Name, s.State, s.Detail?.ToJsonString() ?? "{}", s.At);
    }

    public Task SetStateAsync(Guid revisionId, string state, string? errorCode, string? errorDetail, CancellationToken ct) =>
        db.ExecAsync("update revisions set state = $2, error_code = $3, error_detail = $4 where id = $1", ct, revisionId, state, errorCode, errorDetail);

    public async Task SealAppliedAsync(Guid revisionId, string digest, CancellationToken ct)
    {
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "update revisions set state = 'applied', applied_at = now(), error_code = null, error_detail = null where id = $1", ct, revisionId);
            await conn.ExecAsync(tx, "update proxy_state set live_revision_id = $1, live_digest = $2, checked_at = now() where id = 1", ct, revisionId, digest);
            // the body of the sent config is kept for the newest revisions only: their data and steps stay
            await conn.ExecAsync(tx, "update revisions set config = null where config is not null and id not in (select id from revisions order by id desc limit $1)", ct, KeepConfigs);
        }, ct);
    }

    public async Task<LiveState> LiveAsync(CancellationToken ct) =>
        await db.FirstAsync("select p.live_revision_id, p.live_digest, coalesce(r.kind = 'adopt', false) from proxy_state p left join revisions r on r.id = p.live_revision_id where p.id = 1",
            r => new LiveState(r.IsDBNull(0) ? null : r.GetGuid(0), r.TextOrNull(1), r.GetBoolean(2)), ct) ?? new LiveState(null, null);

    public async Task<Snapshot?> DataAsync(Guid revisionId, CancellationToken ct) =>
        await db.ScalarAsync<string>("select data::text from revisions where id = $1", ct, revisionId) is { } json ? JsonSerializer.Deserialize<Snapshot>(json, Changes.Json) : null;

    public async Task<ProxySettings?> SettingsAsync(Guid revisionId, CancellationToken ct)
    {
        if (await db.ScalarAsync<string>("select settings::text from revisions where id = $1", ct, revisionId) is not { } json || JsonSerializer.Deserialize<ProxySettings>(json, Changes.Json) is not { } settings) return null;
        // the ranges of the block lists and countries are kept once by digest; a revision carries the digests (ARCHITECTURE.md, section 12)
        if (settings.Shield is { } sh)
            settings = settings with { Shield = sh with { ListRanges = await SetAsync(sh.ListsDigest, ct), CountryRanges = await SetAsync(sh.CountriesDigest, ct) } };
        return settings;
    }

    private async Task<IReadOnlyList<string>> SetAsync(string? digest, CancellationToken ct) =>
        digest is null ? [] : await db.ScalarAsync<string>("select cidrs from shield_sets where digest = $1", ct, digest) is { } text ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];

    private async Task SaveSetAsync(string? digest, IReadOnlyList<string> cidrs, CancellationToken ct)
    {
        if (digest is not null && cidrs.Count > 0) await db.ExecAsync("insert into shield_sets (digest, cidrs) values ($1, $2) on conflict (digest) do nothing", ct, digest, string.Join('\n', cidrs));
    }

    public Task<Revision?> FindUnfinishedAsync(string digest, CancellationToken ct) =>
        db.FirstAsync($"select {Columns} from revisions where digest = $1 and state in ('applying', 'unknown') order by id desc limit 1", Read, ct, digest);

    public async Task AdoptAsync(Snapshot data, string configJson, string digest, CancellationToken ct)
    {
        var rev = await InsertAsync(new(null, "app", "first read of the running proxy", "adopt", null, data, configJson, digest, "applying", null, null), ct);
        await SealAppliedAsync(rev.Id, digest, ct);
    }

    // ---------- reading for the interface

    public async Task<Page<Revision>> ListAsync(PageRequest page, CancellationToken ct)
    {
        Guid? after = Cursor.TryDecode(page.Cursor, out var id) ? id : null;
        var rows = await db.QueryAsync($"select {Columns} from revisions where $1::uuid is null or id < $1 order by id desc limit $2", Read, ct, after, page.Limit + 1);
        return Page<Revision>.From(rows, page.Limit, r => Cursor.Encode(r.Id));
    }

    /// <summary>The revision that is being applied right now (at most one: an apply holds the lock), or null.</summary>
    public Task<Guid?> ApplyingIdAsync(CancellationToken ct) => db.ScalarAsync<Guid?>("select id from revisions where state = 'applying' and kind <> 'adopt' order by id desc limit 1", ct);

    public Task<Revision?> FindAsync(Guid id, CancellationToken ct) => db.FirstAsync($"select {Columns} from revisions where id = $1", Read, ct, id);

    public Task<List<RevisionStep>> StepsAsync(Guid id, CancellationToken ct) =>
        db.QueryAsync("select seq, name, state, detail::text, at from revision_steps where revision_id = $1 order by seq",
            r => new RevisionStep(r.GetInt32(0), r.GetString(1), r.GetString(2), System.Text.Json.Nodes.JsonNode.Parse(r.GetString(3)), r.Time(4)), ct, id);

    public Task<string?> ConfigAsync(Guid id, CancellationToken ct) => db.ScalarAsync<string>("select config::text from revisions where id = $1", ct, id);

    /// <summary>The data of the live revision (what the proxy is meant to run), or null when nothing was applied yet.</summary>
    /// <summary>The data of the live revision (what the proxy is meant to run), or null when nothing was applied yet, or when the live one is only the first read of a foreign proxy.</summary>
    public async Task<Snapshot?> LiveDataAsync(CancellationToken ct) => await LiveAsync(ct) is { RevisionId: { } id, Adopt: false } ? await DataAsync(id, ct) : null;

    /// <summary>
    /// "Back to this one": replaces the wanted state by the data of an older revision, in one transaction. Providers are not part of the data (their secrets are
    /// not stored there): one that is gone cannot be brought back.
    /// </summary>
    public async Task<Result> RestoreDataAsync(Snapshot data, CancellationToken ct)
    {
        var existing = (await db.QueryAsync("select id from dns_providers", r => r.GetGuid(0), ct)).ToHashSet();
        if (data.Domains.Any(d => d.DnsProviderId is { } p && !existing.Contains(p))) return Error.Conflict("back_to.provider_missing", "A DNS provider of that revision no longer exists.");
        try
        {
        await db.InTransactionAsync(async (conn, tx) =>
        {
            // every route an app holds becomes the owner's (or goes away) with this restore: the app sees "removed_by_owner" and may ask again (ARCHITECTURE.md, section 11)
            await conn.ExecAsync(tx,
                """
                insert into app_removed (grant_id, host, reason, at)
                select r.made_by, case when r.label = '' then d.name else r.label || '.' || d.name end, 'removed_by_owner', now()
                from routes r join domains d on d.id = r.domain_id
                where r.made_by is not null and not r.removal_asked
                on conflict (grant_id, host) do update set reason = excluded.reason, at = excluded.at
                """, ct);
            await conn.ExecAsync(tx, "delete from routes", ct);
            // a domain an app's grant uses stays (the grant holds it: restrict); the others are replaced by the revision's
            await conn.ExecAsync(tx, "delete from domains where id <> all($1) and id not in (select domain_id from app_grant_domains)", ct, (object)data.Domains.Select(x => x.Id).ToArray());
            foreach (var d in data.Domains)
                await conn.ExecAsync(tx,
                    """
                    insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards) values ($1, $2, $3, $4, $5, $6, $7, $8)
                    on conflict (id) do update set name = excluded.name, cert_plan = excluded.cert_plan, cover_apex = excluded.cover_apex, challenge = excluded.challenge,
                                                   dns_provider_id = excluded.dns_provider_id, enabled = excluded.enabled, extra_wildcards = excluded.extra_wildcards
                    """, ct, d.Id, d.Name, d.CertPlan, d.CoverApex, d.Challenge, d.DnsProviderId, d.Enabled, d.Extra.ToArray());
            foreach (var r in data.Routes)
                await conn.ExecAsync(tx,
                    """
                    insert into routes (id, domain_id, label, path_prefix, kind, position, enabled, cert_source, upstream_host, upstream_port, upstream_tls, upstream_tls_skip_verify,
                                        preserve_host, redirect_target, redirect_permanent, custom_text, custom_adapted, answer_status, answer_body, note, protected, access_group_id, made_by)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17::text::jsonb, $18, $19, $20, $21, $22, (select id from app_grants where id = $23))
                    """, ct, r.Id, r.DomainId, r.Label, r.PathPrefix, r.Kind, r.Position, r.Enabled, r.CertSource, r.UpstreamHost, r.UpstreamPort, r.UpstreamTls,
                    r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget, r.RedirectPermanent, r.CustomText, r.CustomAdapted?.ToJsonString(), r.AnswerStatus, r.AnswerBody, r.Note, r.Protected, r.AccessGroupId, r.MadeBy);
        }, ct);
        }
        // a domain a grant holds has the name of another one in the revision, or a route clashes: the restore stops with nothing changed (one transaction), and says so
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return Error.Conflict("back_to.conflict", "The data of that revision clashes with what apps hold."); }
        return Result.Success;
    }
}
