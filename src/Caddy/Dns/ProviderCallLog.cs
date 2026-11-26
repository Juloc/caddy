using Base.Core;
using Base.Data;
using Npgsql;

namespace Caddy.Dns;

public sealed record ProviderCallView(DateTimeOffset At, string What, string? Domain, bool Ok, string? ErrorCode, int DurationMs);

/// <summary>
/// The last calls to each provider account: when, what (a code such as records.read, records.write, ddns.check, test.write, login.failed), the domain, ok or the error code, how long.
/// At most <see cref="MaxPerAccount"/> per account, the oldest are dropped. Never a secret, a session id or a record value: only what is named here is stored.
/// </summary>
public sealed class ProviderCallLog(NpgsqlDataSource db, ILogger<ProviderCallLog>? log = null)
{
    public const int MaxPerAccount = 200;
    /// <summary>What the caller is doing, for the code of the call (set at the start of an operation, it flows to the calls under it): "records" (default), "ddns", "test".</summary>
    public static readonly AsyncLocal<string?> Purpose = new();

    public async Task RecordAsync(Guid providerId, string what, string? domain, bool ok, string? errorCode, int durationMs)
    {
        try
        {
            await db.ExecAsync("insert into dns_provider_calls (provider_id, at, what, domain_name, ok, error_code, duration_ms) values ($1, now(), $2, $3, $4, $5, $6)", CancellationToken.None, providerId, what, domain, ok, errorCode, durationMs);
            await db.ExecAsync("delete from dns_provider_calls where provider_id = $1 and id not in (select id from dns_provider_calls where provider_id = $1 order by id desc limit $2)", CancellationToken.None, providerId, MaxPerAccount);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log?.LogWarning(e, "A provider call could not be logged"); }   // the log never breaks the call
    }

    public async Task<List<ProviderCallView>> ListAsync(Guid providerId, int limit, CancellationToken ct) =>
        await db.QueryAsync("select at, what, domain_name, ok, error_code, duration_ms from dns_provider_calls where provider_id = $1 order by id desc limit $2",
            r => new ProviderCallView(r.Time(0), r.GetString(1), r.TextOrNull(2), r.GetBoolean(3), r.TextOrNull(4), r.GetInt32(5)), ct, providerId, Math.Clamp(limit, 1, MaxPerAccount));
}

/// <summary>Wraps the provider client and writes one line per call to <see cref="ProviderCallLog"/>; it changes nothing about the calls.</summary>
public sealed class LoggedDnsClient(IDnsClient inner, ProviderCallLog calls) : IDnsClient
{
    private static string Purpose => ProviderCallLog.Purpose.Value ?? "records";

    private async Task<Result<T>> Timed<T>(DnsAccount account, string what, string? domain, Func<Task<Result<T>>> call)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var r = await call();
        var ms = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        await calls.RecordAsync(account.ProviderId, what, domain, r.Ok, r.Ok ? null : r.Error!.Code, ms);
        return r;
    }

    public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) => Timed(account, Purpose + ".zone", domain, () => inner.ZoneAsync(account, domain, ct));
    public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) => Timed(account, Purpose == "ddns" ? "ddns.check" : Purpose + ".read", domain, () => inner.RecordsAsync(account, domain, ct));
    public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) => Timed(account, Purpose + ".write", domain, () => inner.UpdateAsync(account, domain, ops, ct));

    public async Task<Result> LoginAsync(DnsAccount account, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var r = await inner.LoginAsync(account, ct);
        await calls.RecordAsync(account.ProviderId, r.Ok ? "login.check" : "login.failed", null, r.Ok, r.Ok ? null : r.Error!.Code, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return r;
    }

    /// <summary>The calls inside are logged one by one; when the work never started (the login or the address was refused) that is one "login.failed".</summary>
    public async Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct)
    {
        var ran = false; var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var r = await inner.ExclusiveAsync(account, c => { ran = true; return work(new LoggedDnsClient(c, calls)); }, ct);
        if (!ran && !r.Ok) await calls.RecordAsync(account.ProviderId, "login.failed", null, false, r.Error!.Code, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return r;
    }
}
