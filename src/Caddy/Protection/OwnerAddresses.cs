using System.Collections.Concurrent;
using System.Net;
using Base.Data;
using Npgsql;

namespace Caddy.Protection;

/// <summary>
/// The addresses an administrator was seen at in the last 30 days (IPv6 as its /64): they are never blocked, by a person, a rule or an import, and never written to the guard's
/// file (review of milestone 4, point 2). Written at most every 10 minutes per address, from a request that already passed the session guard.
/// </summary>
public sealed class OwnerAddresses(NpgsqlDataSource db, TimeProvider clock)
{
    public const int Days = 30;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _written = new();

    public async Task SeenAsync(IPAddress? ip, CancellationToken ct)
    {
        if (ip is null) return;
        var key = AddressRules.PrefixKey(ip); var now = clock.GetUtcNow();
        if (_written.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        _written[key] = now;
        if (_written.Count > 1000) _written.Clear();
        await db.ExecAsync("insert into owner_addresses (key, last_seen) values ($1, $2) on conflict (key) do update set last_seen = excluded.last_seen", ct, key, now);
    }

    /// <summary>The keys of every address that must not be blocked because it is the owner's: an administrator session in the last 30 days, or the address a DDNS job keeps.</summary>
    public async Task<HashSet<string>> KeysAsync(CancellationToken ct)
    {
        var keys = (await db.QueryAsync("select key from owner_addresses where last_seen > $1", r => r.GetString(0), ct, clock.GetUtcNow().AddDays(-Days))).ToHashSet();
        foreach (var v in await db.QueryAsync("select last_value from ddns_jobs where last_value is not null", r => r.GetString(0), ct))
            if (AddressRules.Normalize(v) is { } ip) keys.Add(AddressRules.PrefixKey(ip));
        return keys;
    }

    public async Task CleanupAsync(CancellationToken ct) => await db.ExecAsync("delete from owner_addresses where last_seen < $1", ct, clock.GetUtcNow().AddDays(-Days * 3));
}
