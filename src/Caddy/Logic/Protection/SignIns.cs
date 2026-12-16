using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Caddy.Protection;

public sealed record FixedView(string Key, string Note, DateTimeOffset CreatedAt);
public sealed record SignInView(string Host, string Key, string Address, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, int Count, string? Country, bool LooksLikeYours);

/// <summary>
/// The sign-ins from addresses that are not on the fixed list of the owner's own addresses (ARCHITECTURE.md, "Own addresses and unknown sign-ins"), and the fixed list itself.
/// A sign-in is noted from the base's hook after a request of an administrator (host <see cref="OwnHost"/>) and from the gate's accept (the protected host), at most every ten minutes per host and address from memory.
/// </summary>
public sealed class SignIns(NpgsqlDataSource db, TimeProvider clock, Caddy.Proxy.GatewaySource? gateways = null)
{
    public const string OwnHost = "caddy";
    public const int MaxFixed = 100, MaxRows = 500, Days = 90;
    private readonly ConcurrentDictionary<(string, string), DateTimeOffset> _written = new();

    public const string RowColumns = "host, key, address, first_seen, last_seen, count";
    public const string ListSql = "select " + RowColumns + " from seen_signins s where not dismissed and not exists (select 1 from fixed_addresses f where f.key = s.key) order by last_seen desc limit 100";
    public const string FixedSql = "select key, note, created_at from fixed_addresses order by created_at, key";

    public static FixedView ReadFixed(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.Time(2));

    /// <summary>A row as the tab shows it; the suggestion is worked out afterwards from the fixed list (<see cref="WithSuggestion"/>).</summary>
    public static SignInView ReadRow(NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.Time(3), r.Time(4), r.GetInt32(5), Caddy.Shield.CountryLookup.Of(r.GetString(2)), false);

    public static SignInView WithSuggestion(SignInView row, IReadOnlyCollection<string> fixedKeys) =>
        row with { LooksLikeYours = IPAddress.TryParse(row.Address, out var ip) && LooksLikeYours(ip, fixedKeys) };

    /// <summary>The suggestion "looks like your network": the address shares its IPv4 /24 or IPv6 /48 with an address on the fixed list. Pure.</summary>
    public static bool LooksLikeYours(IPAddress ip, IEnumerable<string> fixedKeys)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var mine = ip.GetAddressBytes(); var bits = ip.AddressFamily == AddressFamily.InterNetwork ? 24 : 48;
        foreach (var key in fixedKeys)
        {
            var text = key.EndsWith("/64", StringComparison.Ordinal) ? key[..^3] : key;
            if (!IPAddress.TryParse(text, out var other) || other.AddressFamily != ip.AddressFamily) continue;
            var theirs = other.GetAddressBytes(); var same = true;
            for (var i = 0; i < bits / 8 && same; i++) same = mine[i] == theirs[i];
            if (same) return true;
        }
        return false;
    }

    public async Task<HashSet<string>> FixedKeysAsync(CancellationToken ct) => (await db.QueryAsync("select key from fixed_addresses", r => r.GetString(0), ct)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Notes a sign-in at <paramref name="host"/>. Nothing is written for an address on the fixed list, and nothing more than once in ten minutes for the same host and address.</summary>
    public async Task NoteAsync(IPAddress ip, string host, CancellationToken ct)
    {
        if (host.Length is 0 or > 253 || !AddressRules.IsBlockable(ip)) return;
        var key = AddressRules.PrefixKey(ip); var now = clock.GetUtcNow();
        if (_written.TryGetValue((host, key), out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        if (_written.Count > 2000) _written.Clear();
        _written[(host, key)] = now;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        await db.ExecAsync(
            """
            insert into seen_signins (host, key, address, first_seen, last_seen)
            select $1, $2, $3, $4, $4 where not exists (select 1 from fixed_addresses where key = $2)
                and ((select count(*) from seen_signins) < $5 or exists (select 1 from seen_signins where host = $1 and key = $2))   -- the cap is for new keys: a known one still updates
            on conflict (host, key) do update set last_seen = excluded.last_seen, address = excluded.address, count = seen_signins.count + 1
            """, ct, host, key, ip.ToString(), now, MaxRows);
    }

    /// <summary>The address as a key and its rows, for the two writes of the tab.</summary>
    public async Task<Result<FixedView>> AddFixedAsync(string? address, string? note, CancellationToken ct)
    {
        var v = new Validator();
        var ip = AddressRules.Normalize(address);
        if (ip is null || !AddressRules.IsBlockable(ip)) v.Fail("address", Validator.NotValid);
        else if (gateways is not null && Caddy.Proxy.GatewayEntries.IsGateway(ip.ToString(), await gateways.CurrentAsync(ct))) v.Fail("address", Caddy.Proxy.GatewayEntries.RefusedCode);   // a gateway address is never home
        var n = v.OptionalText("note", note, 100);
        if (v.Error is { } e) return e;
        var key = AddressRules.PrefixKey(ip!);
        if (await db.ScalarAsync<long>("select count(*) from fixed_addresses", ct) >= MaxFixed && !await db.ScalarAsync<bool>("select exists (select 1 from fixed_addresses where key = $1)", ct, key)) return Error.Conflict("fixed.full", "The list is full.");
        await db.ExecAsync("insert into fixed_addresses (key, note) values ($1, $2) on conflict (key) do update set note = excluded.note", ct, key, n);
        await db.ExecAsync("update seen_signins set dismissed = true where key = $1", ct, key);   // it is yours now: the row has no more to say
        return new FixedView(key, n, clock.GetUtcNow());
    }

    public async Task<bool> RemoveFixedAsync(string key, CancellationToken ct) => await db.ExecAsync("delete from fixed_addresses where key = $1", ct, key) == 1;

    /// <summary>The row of a sign-in (host and address key) for the block that a person makes from it.</summary>
    public async Task<string?> AddressOfAsync(string host, string key, CancellationToken ct) => await db.ScalarAsync<string?>("select address from seen_signins where host = $1 and key = $2", ct, host, key);

    public async Task DismissAsync(string host, string key, CancellationToken ct) => await db.ExecAsync("update seen_signins set dismissed = true where host = $1 and key = $2", ct, host, key);

    public async Task CleanupAsync(CancellationToken ct) => await db.ExecAsync("delete from seen_signins where last_seen < $1", ct, clock.GetUtcNow().AddDays(-Days));
}
