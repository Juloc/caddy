using Base.Data;
using Npgsql;

namespace Caddy.Apps;

/// <summary>What the setup door was asked and how it ended (the table <c>app_setup</c>, migration 034).</summary>
public sealed record SetupRecord(Guid GrantId, string Domain, Guid? DomainId, string Mode, IReadOnlyList<string> Names, string State, string? ErrorCode, string? ErrorText, DateTimeOffset StartedAt);

/// <summary>The rows of the first setup in plain SQL (ARCHITECTURE.md, section 16). The domain, the provider and the routes are made by the stores that own them; this one holds the claim ("once") and the end.</summary>
public sealed class SetupStore(NpgsqlDataSource db, TimeProvider clock)
{
    private const string Columns = "grant_id, domain, domain_id, mode, names, state, error_code, error_text, started_at";

    private static SetupRecord Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.Time(8));

    public Task<SetupRecord?> FindAsync(Guid grantId, CancellationToken ct = default) => db.FirstAsync($"select {Columns} from app_setup where grant_id = $1", Read, ct, grantId);

    public Task<List<SetupRecord>> RunningAsync(CancellationToken ct = default) => db.QueryAsync($"select {Columns} from app_setup where state = 'running' order by started_at", Read, ct);

    /// <summary>How many domains the instance has, not counting the <c>.local</c> names of the first start (<c>CADDY_BOOT_ROUTES</c>): the setup door is open only while there are none.</summary>
    public async Task<long> DomainCountAsync(CancellationToken ct = default) => await db.ScalarAsync<long>("select count(*) from domains where name not like '%.local'", ct);

    /// <summary>The "once": the first claim of a grant wins. False: this grant did the setup already.</summary>
    public async Task<bool> ClaimAsync(Guid grantId, string domain, string mode, IReadOnlyList<string> names, CancellationToken ct = default) =>
        await db.ExecAsync("insert into app_setup (grant_id, domain, mode, names, started_at) values ($1, $2, $3, $4, $5) on conflict do nothing", ct, grantId, domain, mode, names.ToArray(), clock.GetUtcNow()) == 1;

    public Task SetDomainAsync(Guid grantId, Guid domainId, CancellationToken ct = default) => db.ExecAsync("update app_setup set domain_id = $2 where grant_id = $1", ct, grantId, domainId);

    public Task FinishAsync(Guid grantId, string state, string? code, string? text, CancellationToken ct = default) =>
        db.ExecAsync("update app_setup set state = $2, error_code = $3, error_text = $4 where grant_id = $1", ct, grantId, state, code, text is { Length: > 300 } ? text[..300] : text);

    /// <summary>A setup that could not be made whole goes back: the routes the grant made, its domain, its kind, and the claim, so the door can be asked again.</summary>
    public async Task UndoAsync(Guid grantId, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "delete from routes where made_by = $1", ct, grantId);
            await conn.ExecAsync(tx, "delete from app_audit where grant_id = $1 and result in ('created', 'moved', 'changed')", ct, grantId);
            await conn.ExecAsync(tx, "delete from app_grant_domains where grant_id = $1", ct, grantId);
            await conn.ExecAsync(tx, "update app_grants set kind = 'setup', any_name = false where id = $1", ct, grantId);
            await conn.ExecAsync(tx, "delete from app_setup where grant_id = $1", ct, grantId);
        }, ct);
}
