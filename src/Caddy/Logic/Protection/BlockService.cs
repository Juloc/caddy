using System.Net;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace Caddy.Protection;

public sealed record BlockView(Guid Id, string Address, string Reason, string Source, string? Rule, int[] RuleNumbers, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ReleasedAt, string? ActorName, bool Active, bool Trusted, string? Country = null);
public sealed record TrustedView(string Address, string Note, DateTimeOffset CreatedAt);

/// <summary>
/// The blocks (ARCHITECTURE.md, section 10): by hand, automatic, imported; release; "never block this address again". The table is the truth; the file of the guard module
/// is written from it after every change. A block always has an end. The owner's own addresses can never be blocked, nor the one the current session comes from.
/// </summary>
public sealed class BlockService(NpgsqlDataSource db, SettingsStore settings, TimeProvider clock, ILogger<BlockService> log, OwnerAddresses? owners = null, SignIns? signIns = null, Caddy.Proxy.GatewaySource? gateways = null)
{
    public const string DefaultFile = "/run/caddy/guard/blocklist.txt";
    public const int MaxMinutes = 365 * 24 * 60;
    /// <summary>The end of a block "for ever" (the owner, 2026-11-29): a date no one reaches, so the table, the guard's file and its reader need nothing new.</summary>
    public static readonly DateTimeOffset Forever = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
    public string FilePath { get; init; } = DefaultFile;
    /// <summary>The last problem writing the file (null: it is as meant). Shown on the page and retried every minute.</summary>
    public string? FileError { get; private set; }
    private DateTimeOffset? _nextExpiry; private bool _dirty = true;

    /// <summary>The columns of a block and the reader that goes with them: the one source for the service and the page's services.</summary>
    public const string Columns = "id, address::text, reason, source, rule, rule_numbers, created_at, expires_at, released_at, actor_name, exists (select 1 from block_trusted t where t.address = blocks.address)";
    public static BlockView ReadBlock(NpgsqlDataReader r, DateTimeOffset now) => new(r.GetGuid(0), Host(r.GetString(1)), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetFieldValue<int[]>(5), r.Time(6), r.Time(7), r.IsDBNull(8) ? null : r.Time(8), r.TextOrNull(9),
        r.IsDBNull(8) && r.Time(7) > now, r.GetBoolean(10), Caddy.Shield.CountryLookup.Of(r.GetString(1)));
    private BlockView Read(NpgsqlDataReader r) => ReadBlock(r, clock.GetUtcNow());
    public static string Host(string inet) => inet.Contains('/') ? inet[..inet.IndexOf('/')] : inet;

    /// <summary>
    /// Why an address must never be blocked, whoever asks (a person, a rule, an import): the settings' own list, the never-block list or the owner's fixed list of own addresses (IPv6 by /64). Null when it may be blocked.
    /// The addresses learned from signed-in sessions are not here any more (the owner, 2026-12-04): they are only never rate-limited, see <see cref="ChooseLines"/>.
    /// </summary>
    public async Task<string?> ProtectedReasonAsync(IPAddress ip, ProtectionSettings s, CancellationToken ct)
    {
        if (AddressRules.InNetworks(ip, s.Allowlist) || s.TrustedProxies is { Count: > 0 } tp && AddressRules.InNetworks(ip, tp)) return "block.allowlisted";   // the front proxy is never a client
        if (await IsTrustedAsync(ip, ct)) return "block.trusted";
        if (signIns is not null && (await signIns.FixedKeysAsync(ct)).Contains(AddressRules.PrefixKey(ip))) return "block.fixed";
        return null;
    }

    /// <summary>The keys of the owner's own addresses (see <see cref="OwnerAddresses"/>), for callers that check many addresses.</summary>
    public Task<HashSet<string>> OwnerKeysAsync(CancellationToken ct) => owners is null ? Task.FromResult(new HashSet<string>()) : owners.KeysAsync(ct);

    public async Task<ProtectionSettings> SettingsAsync(CancellationToken ct) => ProtectionSettings.Read(await settings.GetInstanceAsync(ct));

    public async Task<long> ActiveTotalAsync(CancellationToken ct) => await db.ScalarAsync<long>("select count(*) from blocks where released_at is null and expires_at > $1", ct, clock.GetUtcNow());

    public async Task<(List<BlockView> Active, Page<BlockView> History)> ListAsync(PageRequest page, CancellationToken ct, int activeLimit = 500)
    {
        var now = clock.GetUtcNow();
        var active = await db.QueryAsync($"select {Columns} from blocks where released_at is null and expires_at > $1 order by expires_at limit $2", Read, ct, now, activeLimit);
        Guid? after = Cursor.TryDecode(page.Cursor, out var id) ? id : null;
        var rows = await db.QueryAsync($"select {Columns} from blocks where not (released_at is null and expires_at > $1) and ($2::uuid is null or id < $2) order by id desc limit $3", Read, ct, now, after, page.Limit + 1);
        return (active, Page<BlockView>.From(rows, page.Limit, b => Cursor.Encode(b.Id)));
    }

    public async Task<List<TrustedView>> TrustedAsync(CancellationToken ct) =>
        await db.QueryAsync("select address::text, note, created_at from block_trusted order by created_at desc", r => new TrustedView(Host(r.GetString(0)), r.GetString(1), r.Time(2)), ct);

    /// <summary>An IPv6 address is trusted when its /64 holds a trusted address (the same key a block is made by); an IPv4 address by its own entry.</summary>
    private async Task<bool> IsTrustedAsync(IPAddress ip, CancellationToken ct) => await db.ScalarAsync<bool>(
        "select exists (select 1 from block_trusted where case when family($1::inet) = 6 then family(address) = 6 and network(set_masklen(address, 64)) = network(set_masklen($1::inet, 64)) else address = $1::inet end)", ct, ip.ToString());

    /// <summary>The keys (IPv4 as it is, IPv6 as its /64) of every block in force: the plain query the rating needs, not the page's list.</summary>
    public async Task<HashSet<string>> ActiveKeysAsync(CancellationToken ct) =>
        (await db.QueryAsync("select address::text from blocks where released_at is null and expires_at > $1", r => AddressRules.KeyOfText(r.GetString(0)), ct, clock.GetUtcNow())).ToHashSet(StringComparer.Ordinal);

    /// <summary>A block by hand. Refused for an invalid, allow-listed or trusted address and for the address the person is using right now; a duration is required, or <paramref name="forever"/> for a block that lasts until it is released.</summary>
    public async Task<Result<BlockView>> CreateManualAsync(string? address, string? reason, int? minutes, IPAddress? caller, Guid? actorId, string actorName, CancellationToken ct, bool forever = false)
    {
        var v = new Validator();
        var ip = AddressRules.Normalize(address);
        if (ip is null || !AddressRules.IsBlockable(ip)) v.Fail("address", Validator.NotValid);
        var why = v.Text("reason", reason, BlockList.MaxReason);
        if (forever) { }
        else if (minutes is null) v.Fail("minutes", Validator.Required);
        else if (minutes < 1 || minutes > MaxMinutes) v.Fail("minutes", Validator.OutOfRange);
        if (v.Error is { } e) return e;
        if (caller is not null && (AddressRules.Normalize(caller.ToString()) ?? caller).Equals(ip)) return Error.Conflict("block.yourself", "This is the address you are using now.");
        if (await ProtectedReasonAsync(ip!, await SettingsAsync(ct), ct) is { } why2) return Error.Conflict(why2, "This address can not be blocked.");
        return await InsertAsync(ip!, why, "manual", null, [], forever ? Forever : clock.GetUtcNow().AddMinutes(minutes!.Value), actorId, actorName, ct);
    }

    /// <summary>Takes the lock of one address for the transaction (released at its end): two writers of the same address take turns, so the check "no active block" and the write belong together.</summary>
    private static Task LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string key, CancellationToken ct) =>
        conn.ExecAsync(tx, "select pg_advisory_xact_lock(hashtextextended($1, 0))", ct, key);

    private static async Task<bool> ActiveInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string address, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select exists (select 1 from blocks where address <<= $1::inet and released_at is null and expires_at > $2)", address, now);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Checks that no block of the address is active and writes one, in one transaction under the address's lock; <c>block.exists</c> when one is.</summary>
    private async Task<Result<BlockView>> InsertAsync(IPAddress ip, string reason, string source, string? rule, int[] numbers, DateTimeOffset expires, Guid? actorId, string actorName, CancellationToken ct, bool sync = true)
    {
        var id = Ids.New(); var address = AddressRules.PrefixKey(ip); var now = clock.GetUtcNow();
        var exists = await db.InTransactionAsync(async (conn, tx) =>
        {
            await LockAsync(conn, tx, address, ct);
            if (await ActiveInAsync(conn, tx, address, now, ct)) return true;
            await conn.ExecAsync(tx, "insert into blocks (id, address, reason, source, rule, rule_numbers, created_at, expires_at, actor_id, actor_name) values ($1, $2::inet, $3, $4, $5, $6, $7, $8, $9, $10)",
                ct, id, address, reason, source, rule, numbers, now, expires, actorId, actorName);
            return false;
        }, ct);
        if (exists) return Error.Conflict("block.exists", "This address is blocked already.");
        _dirty = true;
        if (sync) await SyncFileAsync(ct);
        return (await db.FirstAsync($"select {Columns} from blocks where id = $1", Read, ct, id))!;
    }

    /// <summary>An automatic block (only called when the switch is on): short, with the rule and its numbers as the reason, never for an allow-listed, trusted or blocked address.</summary>
    /// <summary>At most this many automatic blocks are active at once (a flood of addresses must not grow the list without end).</summary>
    public const int MaxAutoActive = 500;

    public async Task<BlockView?> AutoBlockAsync(RuleHit hit, int minutes, CancellationToken ct, bool sync = true)
    {
        if (await db.ScalarAsync<long>("select count(*) from blocks where source = 'auto' and released_at is null and expires_at > $1", ct, clock.GetUtcNow()) >= MaxAutoActive) return null;
        if (AddressRules.Normalize(hit.Client) is not { } ip || !AddressRules.IsBlockable(ip)) return null;
        if (await ProtectedReasonAsync(ip, await SettingsAsync(ct), ct) is not null) return null;
        var r = await InsertAsync(ip, RuleSentences.English(hit), "auto", hit.Rule, [hit.A, hit.B], clock.GetUtcNow().AddMinutes(Math.Clamp(minutes, 1, ProtectionSettings.MaxAutoMinutes)), null, "auto", ct, sync);
        return r.Ok ? r.Value : null;
    }

    public async Task<bool> ReleaseAsync(Guid id, CancellationToken ct)
    {
        var n = await db.ExecAsync("update blocks set released_at = $2 where id = $1 and released_at is null", ct, id, clock.GetUtcNow());
        if (n == 1) { _dirty = true; await SyncFileAsync(ct); }
        return n == 1;
    }

    private sealed record ReopenRow(string Address, DateTimeOffset Released, DateTimeOffset Expires);

    /// <summary>How long after a release "Rückgängig" still works.</summary>
    public static readonly TimeSpan ReopenWithin = TimeSpan.FromMinutes(10);

    /// <summary>
    /// "Rückgängig" of a release: the block runs again until its own end. The same checks as a new block: refused when the address is protected now (<c>block.allowlisted</c>, <c>block.trusted</c>, <c>block.fixed</c>), when an active block of it exists
    /// (<c>block.exists</c>), when the release is older than <see cref="ReopenWithin"/> or the block ended meanwhile (<c>block.reopen_old</c>), and when there is no such released block (NotFound).
    /// </summary>
    public async Task<Result<bool>> ReopenAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var row = await db.FirstAsync("select address::text, released_at, expires_at from blocks where id = $1 and released_at is not null", r => new ReopenRow(r.GetString(0), r.Time(1), r.Time(2)), ct, id);
        if (row is null) return Error.NotFound();
        if (now - row.Released > ReopenWithin || row.Expires <= now) return Error.Conflict("block.reopen_old", "Too late to take the release back.");
        if (!IPAddress.TryParse(Host(row.Address), out var ip)) return Error.NotFound();
        if (await ProtectedReasonAsync(ip, await SettingsAsync(ct), ct) is { } why) return Error.Conflict(why, "This address can not be blocked.");
        var address = AddressRules.PrefixKey(ip);
        var reopened = await db.InTransactionAsync<Result<bool>>(async (conn, tx) =>
        {
            await LockAsync(conn, tx, address, ct);
            if (await ActiveInAsync(conn, tx, address, now, ct)) return Error.Conflict("block.exists", "This address is blocked already.");
            return await conn.ExecAsync(tx, "update blocks set released_at = null where id = $1 and released_at is not null", ct, id) == 1;
        }, ct);
        if (reopened.Ok && reopened.Value) { _dirty = true; await SyncFileAsync(ct); }
        return reopened;
    }

    /// <summary>Releases every block in force and rewrites the file from the table (the command line's way out of a lock-out): the file keeps its "always" and "nolimit" lines. Returns how many were released.</summary>
    public async Task<int> ReleaseAllAsync(CancellationToken ct)
    {
        var n = await db.ExecAsync("update blocks set released_at = $1 where released_at is null and expires_at > $1", ct, clock.GetUtcNow());
        _dirty = true; await SyncFileAsync(ct);
        return n;
    }

    /// <summary>Releases several blocks (the chosen rows of the list): one statement and one rewrite of the file. Returns how many were still active.</summary>
    public async Task<int> ReleaseManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return 0;
        var n = await db.ExecAsync("update blocks set released_at = $2 where id = any($1) and released_at is null", ct, ids.ToArray(), clock.GetUtcNow());
        if (n > 0) { _dirty = true; await SyncFileAsync(ct); }
        return n;
    }

    /// <summary>Release, and never block this address again: no block is written for it, the rating skips it, and the file names it "always", so the limiter lets it through too.</summary>
    public async Task<bool> TrustAsync(Guid id, string note, CancellationToken ct)
    {
        var addr = await db.ScalarAsync<string>("select address::text from blocks where id = $1", ct, id);
        if (addr is null) return false;
        await db.ExecAsync("insert into block_trusted (address, note) values ($1::inet, $2) on conflict (address) do nothing", ct, Host(addr), note);
        await ReleaseAsync(id, ct);
        _dirty = true; await SyncFileAsync(ct);
        return true;
    }

    public async Task<Result> AddTrustedAsync(string? address, string? note, CancellationToken ct)
    {
        var v = new Validator();
        var ip = AddressRules.Normalize(address);
        if (ip is null) v.Fail("address", Validator.NotValid);
        else if (gateways is not null && Caddy.Proxy.GatewayEntries.IsGateway(ip.ToString(), await gateways.CurrentAsync(ct))) v.Fail("address", Caddy.Proxy.GatewayEntries.RefusedCode);   // a gateway address is never exempt
        var n = v.OptionalText("note", note, 100);
        if (v.Error is { } e) return e;
        await db.ExecAsync("insert into block_trusted (address, note) values ($1::inet, $2) on conflict (address) do update set note = excluded.note", ct, ip!.ToString(), n);
        _dirty = true; await SyncFileAsync(ct);
        return Result.Success;
    }

    public async Task<bool> RemoveTrustedAsync(string address, CancellationToken ct)
    {
        if (AddressRules.Normalize(address) is not { } ip || await db.ExecAsync("delete from block_trusted where address = $1::inet", ct, ip.ToString()) != 1) return false;
        _dirty = true; await SyncFileAsync(ct);   // its "always" line goes, and a block of it that is still running is written again
        return true;
    }

    /// <summary>
    /// Writes the module's file from the table: the active blocks, without the allow-listed, the trusted and the owner's addresses, and those last two as "always" lines. Checked by parsing it back; a failure is kept in
    /// <see cref="FileError"/> and tried again by the background service, the previous file stays in the meantime.
    /// </summary>
    private readonly SemaphoreSlim _sync = new(1, 1);

    /// <summary>Raised after every change of the blocks (they all end in the file's rewrite): the live view of protection takes it as "look again".</summary>
    public event Action? Changed;

    public async Task SyncFileAsync(CancellationToken ct)
    {
        await _sync.WaitAsync(ct);   // one writer at a time: the whole of reading the table and writing the file
        try { await SyncLockedAsync(ct); } finally { _sync.Release(); }
        Changed?.Invoke();
    }

    /// <summary>The newest blocks that are in force (the overview shows three).</summary>
    public Task<List<BlockView>> RecentActiveAsync(int n, CancellationToken ct) =>
        db.QueryAsync($"select {Columns} from blocks where released_at is null and expires_at > $1 order by created_at desc limit $2", Read, ct, clock.GetUtcNow(), n);

    private async Task SyncLockedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var s = await SettingsAsync(ct);
        var trusted = (await TrustedAsync(ct)).Select(t => AddressRules.KeyOfText(t.Address)).ToHashSet(StringComparer.Ordinal);
        var ownerKeys = await OwnerKeysAsync(ct);
        var fixedKeys = signIns is null ? [] : await signIns.FixedKeysAsync(ct);
        var rows = await db.QueryAsync("select address::text, expires_at, reason from blocks where released_at is null and expires_at > $1", r => (Address: Host(r.GetString(0)), Expires: r.Time(1), Reason: r.GetString(2)), ct, now);
        // an IPv6 block is written as its /64 key; the fixed list is never written as a block, whatever the table says
        var active = rows.Where(x => AddressRules.Normalize(x.Address) is { } ip && !AddressRules.InNetworks(ip, s.Allowlist) && !(s.TrustedProxies is { Count: > 0 } tp && AddressRules.InNetworks(ip, tp)) && !trusted.Contains(AddressRules.PrefixKey(ip)) && !fixedKeys.Contains(AddressRules.PrefixKey(ip)))
            .Select(x => new BlockLine(AddressRules.KeyOfText(x.Address), x.Expires, x.Reason)).ToList();
        // never banned nor limited by the module (the owner, 2026-11-30: an exception or a signed-in device was still stopped by the rate limiter): the exceptions and the owner's own addresses
        var (always, noLimit) = ChooseLines(trusted, fixedKeys, ownerKeys);
        var error = BlockList.Write(FilePath, active, now, always, noLimit);
        FileError = error;
        if (error is null) { _dirty = false; _nextExpiry = active.Count == 0 ? null : active.Min(l => l.ExpiresAt); _writtenOwners = ownerKeys; }
        else log.LogWarning("The block list could not be written: {Error}", error);
    }

    /// <summary>
    /// Which lines the guard gets for the owner's addresses (the owner's decision of 2026-12-04): (a) the exceptions and the fixed list are <c>always</c> (never blocked, never limited); (b) the addresses learned from signed-in sessions are
    /// <c>nolimit</c> (never limited, but they can be banned), unless they are (a) as well. Pure.
    /// </summary>
    public static (List<string> Always, List<string> NoLimit) ChooseLines(IEnumerable<string> trusted, IEnumerable<string> fixedKeys, IEnumerable<string> learnedKeys)
    {
        var always = trusted.Concat(fixedKeys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxAlways).ToList();
        var noLimit = learnedKeys.Distinct(StringComparer.Ordinal).Except(always, StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxAlways).ToList();
        return (always, noLimit);
    }

    /// <summary>The fixed list: the owner's own addresses, never blocked and never limited. The file is written at once.</summary>
    public async Task<Result> AddFixedAsync(string? address, string? note, CancellationToken ct)
    {
        if (signIns is null) return new Error(ErrorKind.Failed, "fixed.none", "The list is not available.");
        var r = await signIns.AddFixedAsync(address, note, ct);
        if (!r.Ok) return r.Error!;
        _dirty = true; await SyncFileAsync(ct);
        return Result.Success;
    }

    public async Task<bool> RemoveFixedAsync(string key, CancellationToken ct)
    {
        if (signIns is null || !await signIns.RemoveFixedAsync(key, ct)) return false;
        _dirty = true; await SyncFileAsync(ct);
        return true;
    }

    /// <summary>A normal manual block of an address that signed in, from its row on the tab; the row is dismissed.</summary>
    public async Task<Result<BlockView>> BlockSignInAsync(string host, string key, int minutes, Guid? actorId, string actorName, CancellationToken ct)
    {
        if (signIns is null || await signIns.AddressOfAsync(host, key, ct) is not { } address) return Error.NotFound();
        var r = await CreateManualAsync(address, "unknown sign-in at " + host, minutes, null, actorId, actorName, ct);
        if (r.Ok || r.Error!.Code == "block.exists") await signIns.DismissAsync(host, key, ct);
        return r;
    }

    /// <summary>At most this many "always" lines (exceptions and the owner's addresses of 30 days are a handful; a bound keeps the file small whatever the tables hold).</summary>
    public const int MaxAlways = 2000;
    private HashSet<string>? _writtenOwners;

    /// <summary>Called every minute: rewrites the file when a block ran out (the module ignores it anyway), an earlier write failed, or the owner was seen at a new address (a new "always" line within a minute).</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        if (_dirty || FileError is not null || (_nextExpiry is { } t && t <= clock.GetUtcNow()) || _writtenOwners is null || !(await OwnerKeysAsync(ct)).SetEquals(_writtenOwners)) await SyncFileAsync(ct);
    }

    /// <summary>Daily: blocks that ended and events older than 90 days are deleted (an address is personal data).</summary>
    public async Task CleanupAsync(CancellationToken ct)
    {
        var limit = clock.GetUtcNow().AddDays(-90);
        // kept 90 days after the end: the release when there was one, else the planned end
        await db.ExecAsync("delete from blocks where case when released_at is not null then released_at else expires_at end < $1", ct, limit);
        await db.ExecAsync("delete from security_events where at < $1", ct, limit);
        await db.ExecAsync("delete from refused_counts where hour < $1", ct, limit);   // what the lists and countries refused: counts only, kept as long as the events
        if (owners is not null) await owners.CleanupAsync(ct);
        if (signIns is not null) await signIns.CleanupAsync(ct);
    }
}

/// <summary>The sentence a rule's hit becomes (English for the block list file and the log; the page has its own texts in both languages for the same numbers).</summary>
public static class RuleSentences
{
    public static string English(RuleHit h) => h.Rule switch
    {
        "rate" => $"rate: {h.A} requests per minute for {h.B} minutes",
        "errors" => $"errors: {h.B} % of {h.A} requests were 404, 401 or 403 in 15 minutes",
        "scanner" => $"scanner: {h.A} requests to paths that scanners ask for",
        "agent" => $"agent: {h.A} requests with an empty or attack-tool user agent",
        _ => h.Rule,
    };
}
