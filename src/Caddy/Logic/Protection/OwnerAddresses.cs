using System.Collections.Concurrent;
using System.Net;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Caddy.Protection;

/// <summary>
/// The addresses an administrator was seen at in the last 30 days (IPv6 as its /64): they are never blocked, by a person, a rule or an import, and never written to the guard's
/// file (review of milestone 4, point 2). Written at most every 10 minutes per address, from a request that already passed the session guard.
/// </summary>
public sealed class OwnerAddresses(NpgsqlDataSource db, TimeProvider clock, SignIns? signIns = null)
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

    private readonly ConcurrentDictionary<(Guid, string), DateTimeOffset> _checked = new();

    /// <summary>The hook after a request of a signed-in person (the base's <c>PersonRequestNotifier</c>): the address of an administrator is noted, never one of another role. The role is looked up at most every ten minutes per person and address.</summary>
    public async ValueTask SeenAsync(PersonRequest request)
    {
        if (!IPAddress.TryParse(request.Client.Ip, out var ip)) return;
        var key = (request.UserId, AddressRules.PrefixKey(ip)); var now = clock.GetUtcNow();
        if (_checked.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        if (_checked.Count > 1000) _checked.Clear();
        _checked[key] = now;
        var admin = await db.QueryAsync("select true from users where id = $1 and hub_ended_at is null and $2 = any(roles)", r => r.GetBoolean(0), CancellationToken.None, request.UserId, Roles.Admin);
        if (admin.Count > 0)
        {
            await SeenAsync(ip, CancellationToken.None);
            if (signIns is not null) await signIns.NoteAsync(ip, Caddy.Protection.SignIns.OwnHost, CancellationToken.None);   // the tab "Unbekannte Anmeldungen" lists what is not on the fixed list
        }
    }

    public const string SeenSql = "select key from owner_addresses where last_seen > $1", DdnsSql = "select last_value from ddns_jobs where last_value is not null", FixedSql = "select key from fixed_addresses";

    /// <summary>The one place the owner's keys are put together: an administrator session in the last 30 days, the address a DDNS job keeps, and the fixed list (never blocked, whatever else is known). Pure.</summary>
    public static HashSet<string> Compose(IEnumerable<string> seen, IEnumerable<string> ddns, IEnumerable<string> fixedKeys)
    {
        var keys = seen.Concat(fixedKeys).ToHashSet(StringComparer.Ordinal);
        foreach (var v in ddns) if (AddressRules.Normalize(v) is { } ip) keys.Add(AddressRules.PrefixKey(ip));
        return keys;
    }

    /// <summary>The keys of every address that must not be blocked because it is the owner's (see <see cref="Compose"/>).</summary>
    public async Task<HashSet<string>> KeysAsync(CancellationToken ct) => Compose(
        await db.QueryAsync(SeenSql, r => r.GetString(0), ct, clock.GetUtcNow().AddDays(-Days)),
        await db.QueryAsync(DdnsSql, r => r.GetString(0), ct),
        await db.QueryAsync(FixedSql, r => r.GetString(0), ct));

    public async Task CleanupAsync(CancellationToken ct) => await db.ExecAsync("delete from owner_addresses where last_seen < $1", ct, clock.GetUtcNow().AddDays(-Days * 3));
}
