using Base.Data;
using Npgsql;

namespace Caddy.Dns;

/// <summary>What a run reads of a job besides its row: the sighting of the new address, the changes of the last hour, the errors in a row, the last verification.</summary>
public sealed record DdnsRunRow(string? LastSeenValue, DateTimeOffset? LastSeenAt, DateTimeOffset[] ChangeTimes, int Errors, DateTimeOffset? LastVerify);

/// <summary>
/// The SQL of the DDNS jobs and of the trace row a job's write leaves in <c>dns_changes</c> (SVC-01: the rules and the run loop are in <see cref="DdnsRunner"/>).
/// Like the other stores it opens its own connections: the runner is a singleton that the background service uses too (docs/DECISIONS.md, the stopgap of the stores).
/// </summary>
public sealed class DdnsStore(NpgsqlDataSource db)
{
    private const string Columns = "j.id, j.domain_id, d.name, j.provider_id, j.name, j.record_type, j.interval_seconds, j.enabled, j.keep_on_my_address, j.state, j.state_detail, j.last_value, j.last_run_at, j.next_run_at";
    private const string Open = "j.enabled and j.state not in ('flapping', 'stopped', 'changed_elsewhere')";
    private static DdnsJob Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetBoolean(7), r.GetBoolean(8),
        r.GetString(9), r.TextOrNull(10), r.TextOrNull(11), r.IsDBNull(12) ? null : r.Time(12), r.Time(13), DnsRules.FullName(r.GetString(2), r.GetString(4)));

    public Task<List<DdnsJob>> JobsAsync(CancellationToken ct) => db.QueryAsync($"select {Columns} from ddns_jobs j join domains d on d.id = j.domain_id order by d.name, j.name, j.record_type", Read, ct);
    public Task<DdnsJob?> FindAsync(Guid id, CancellationToken ct) => db.FirstAsync($"select {Columns} from ddns_jobs j join domains d on d.id = j.domain_id where j.id = $1", Read, ct, id);

    public Task<List<DdnsJob>> DueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from ddns_jobs j join domains d on d.id = j.domain_id where {Open} and j.next_run_at <= $1 order by j.next_run_at", Read, ct, now);

    /// <summary>When the next job is due (null: none).</summary>
    public async Task<DateTimeOffset?> NextDueAsync(CancellationToken ct) =>
        // Npgsql hands a timestamptz scalar over as a UTC DateTime: read it as such (as DateTimeOffset? it failed every round and the loop fell back to 30 s)
        await db.ScalarAsync<DateTime?>("select min(next_run_at) from ddns_jobs j where " + Open, ct) is { } t
            ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;

    /// <summary>Inserts a job; throws the unique violation when the name exists already (the caller says so).</summary>
    public Task InsertAsync(Guid id, Guid domainId, Guid providerId, string name, string type, int intervalSeconds, bool keep, DateTimeOffset now, CancellationToken ct) =>
        db.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, keep_on_my_address, next_run_at) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct, id, domainId, providerId, name, type, intervalSeconds, keep, now);

    public Task UpdateAsync(Guid id, int intervalSeconds, bool enabled, bool keep, DateTimeOffset now, CancellationToken ct) =>
        db.ExecAsync("update ddns_jobs set interval_seconds = $2, enabled = $3, keep_on_my_address = $4, next_run_at = least(next_run_at, $5) where id = $1", ct, id, intervalSeconds, enabled, keep, now);

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct) => await db.ExecAsync("delete from ddns_jobs where id = $1", ct, id) == 1;

    public async Task<bool> ResumeAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecAsync("update ddns_jobs set state = 'new', state_detail = null, consecutive_errors = 0, change_times = '{}', last_seen_value = null, last_seen_at = null, next_run_at = $2 where id = $1", ct, id, now) == 1;

    public async Task<DdnsRunRow> RunRowAsync(Guid id, CancellationToken ct) =>
        await db.FirstAsync("select last_seen_value, last_seen_at, change_times, consecutive_errors, last_verify_at from ddns_jobs where id = $1",
            r => new DdnsRunRow(r.TextOrNull(0), r.IsDBNull(1) ? null : r.Time(1), r.GetFieldValue<DateTimeOffset[]>(2), r.GetInt32(3), r.IsDBNull(4) ? null : r.Time(4)), ct, id) ?? new DdnsRunRow(null, null, [], 0, null);

    public Task<int> ErrorsAsync(Guid id, CancellationToken ct) => db.ScalarAsync<int>("select consecutive_errors from ddns_jobs where id = $1", ct, id);

    public Task SaveRunAsync(Guid id, string state, string? detail, string? last, string? seen, DateTimeOffset? seenAt, bool wrote, bool verified, int errors, DateTimeOffset now, DateTimeOffset next, CancellationToken ct) =>
        db.ExecAsync(
            """
            update ddns_jobs set state = $2, state_detail = $3, last_value = $4, last_seen_value = $5, last_seen_at = $6, consecutive_errors = $7, last_run_at = $8, next_run_at = $9,
              change_times = case when $10 then (select coalesce(array_agg(t), '{}') from unnest(change_times || $8::timestamptz) t where t > $8 - interval '1 hour') else change_times end,
              last_verify_at = case when $11 then $8 else last_verify_at end
            where id = $1
            """, ct, id, state, detail, last, seen, seenAt, errors, now, next, wrote, verified);

    /// <summary>The trace comes first: a crash in the middle of the send leaves a row in state "sending".</summary>
    public Task BeginChangeAsync(Guid changeId, Guid providerId, Guid domainId, string domainName, string opsJson, string beforeDigest, CancellationToken ct) =>
        db.ExecAsync("insert into dns_changes (id, actor_name, provider_id, domain_id, domain_name, kind, ops, before_digest, result) values ($1, 'ddns', $2, $3, $4, 'ddns', $5::text::jsonb, $6, 'sending')",
            ct, changeId, providerId, domainId, domainName, opsJson, beforeDigest);

    public Task<long> FailedChangesSinceAsync(Guid domainId, DateTimeOffset since, Guid exceptId, CancellationToken ct) =>
        db.ScalarAsync<long>("select count(*) from dns_changes where kind = 'ddns' and result <> 'applied' and id <> $3 and domain_id = $1 and at > $2", ct, domainId, since, exceptId);

    public Task FinishChangeAsync(Guid changeId, string outcome, string? errorCode, CancellationToken ct) =>
        db.ExecAsync("update dns_changes set result = $2, error_code = $3 where id = $1", ct, changeId, outcome, errorCode);

    public Task DropChangeAsync(Guid changeId, CancellationToken ct) => db.ExecAsync("delete from dns_changes where id = $1", ct, changeId);
}
