using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Services;

// The services behind the DNS tab of a domain (1.0 pilot, group A). What lives in our database (the changes that wait, the history, the DDNS jobs of the domain) is read with Op.Read in one trip and changed with Op.Write; what lives at the provider (the list of
// records, the preview, the apply, the undo) stays Op.Execute in DnsServices.cs, because it must not hold a connection while it waits for the provider and must never be on the path of a page's GET (it is a part, or behind a POST).

/// <summary>A change that waits for "preview and apply": what it is about (the provider's id of the record, null for a new one), its kind and the operations it will send. <see cref="After"/> is the record as it will be (null for a deletion).</summary>
public sealed record StagedItem(Guid Id, string? RecordId, string Kind, IReadOnlyList<RecordOp> Ops, DateTimeOffset At)
{
    public DnsRecord? After => Ops.LastOrDefault(o => o.Kind != RecordOpKind.Delete)?.After;
}

/// <summary>One entry of the history of the DNS changes of a domain.</summary>
public sealed record DnsChangeRow(Guid Id, DateTimeOffset At, string Actor, Guid? DomainId, string DomainName, string Kind, IReadOnlyList<RecordOp> Ops, IReadOnlyList<DnsChange> Changes, string Result, string? ErrorCode, Guid? UndoneBy, bool Dismissed);

internal static class DnsStagedRows
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A waiting change lives 24 hours, the time an applied one can be undone.</summary>
    public static readonly TimeSpan Life = TimeSpan.FromHours(24);

    public const string StagedColumns = "id, record_id, kind, ops::text, created_at";
    public static StagedItem Staged(NpgsqlDataReader r) => new(r.GetGuid(0), r.TextOrNull(1), r.GetString(2), JsonSerializer.Deserialize<List<RecordOp>>(r.GetString(3), Json) ?? [], r.Time(4));

    public const string ChangeColumns = "id, at, actor_name, domain_id, domain_name, kind, ops::text, result, error_code, undone_by, dismissed";
    public static DnsChangeRow Change(NpgsqlDataReader r)
    {
        var ops = JsonSerializer.Deserialize<List<RecordOp>>(r.GetString(6), Json) ?? [];
        return new DnsChangeRow(r.GetGuid(0), r.Time(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.GetString(5), ops, DnsRules.Describe(ops), r.GetString(7), r.TextOrNull(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.GetBoolean(10));
    }
}

public sealed record DnsTab(DomainHead Head, IReadOnlyList<StagedItem> Staged);

/// <summary>The DNS tab's page: the head of the domain and the changes of this person that wait for this domain, in one trip. The records themselves are a part (DnsRecordsPart): reading them is a login at the provider.</summary>
[NoTool("a page's own view of the DNS tab")]
public sealed class ReadDnsTab(TimeProvider clock) : Service<ById, DnsTab>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsTab>> Run(Call<ById> c)
    {
        var now = clock.GetUtcNow();
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        var staged = batch.Add($"select {DnsStagedRows.StagedColumns} from dns_staged where user_id = $1 and domain_id = $2 and created_at > $3 order by created_at, id limit 100", DnsStagedRows.Staged, c.UserId, c.In.Id, now - DnsStagedRows.Life);
        await batch.RunAsync(c.Ct);
        return head.Build(now) is { } built ? new DnsTab(built, staged.Items) : Error.NotFound();
    }
}

public sealed record StagedList(string DomainName, IReadOnlyList<StagedItem> Items);

/// <summary>The changes of this person that wait for a domain (the review and the apply read them again: what is sent is what is stored, never what the page of an earlier request showed).</summary>
[Tool]
public sealed class ReadDnsStaged(TimeProvider clock) : Service<ById, StagedList>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<StagedList>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var name = batch.Add("select name from domains where id = $1", r => r.GetString(0), c.In.Id);
        var items = batch.Add($"select {DnsStagedRows.StagedColumns} from dns_staged where user_id = $1 and domain_id = $2 and created_at > $3 order by created_at, id limit 100", DnsStagedRows.Staged, c.UserId, c.In.Id, clock.GetUtcNow() - DnsStagedRows.Life);
        await batch.RunAsync(c.Ct);
        return name.Items.Count == 0 ? Error.NotFound() : new StagedList(name.Items[0], items.Items);
    }
}

public sealed record DnsTabState(string DomainName, IReadOnlyList<StagedItem> Staged, IReadOnlyList<DnsChangeRow> Changes, IReadOnlyList<DdnsJob> Jobs);

/// <summary>What the table of records needs besides the records: the changes that wait, the last fifty changes of the domain (the deleted and the unclear rows) and its DDNS jobs.</summary>
[NoTool("a page's own state of the DNS tab")]
public sealed class ReadDnsTabState(TimeProvider clock) : Service<ById, DnsTabState>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsTabState>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var name = batch.Add("select name from domains where id = $1", r => r.GetString(0), c.In.Id);
        var staged = batch.Add($"select {DnsStagedRows.StagedColumns} from dns_staged where user_id = $1 and domain_id = $2 and created_at > $3 order by created_at, id limit 100", DnsStagedRows.Staged, c.UserId, c.In.Id, clock.GetUtcNow() - DnsStagedRows.Life);
        var changes = batch.Add($"select {DnsStagedRows.ChangeColumns} from dns_changes where domain_id = $1 order by id desc limit 50", DnsStagedRows.Change, c.In.Id);
        var jobs = batch.Add($"select {DdnsStore.Columns} from ddns_jobs j join domains d on d.id = j.domain_id where j.domain_id = $1 order by j.name, j.record_type limit 200", DdnsStore.Read, c.In.Id);
        await batch.RunAsync(c.Ct);
        return name.Items.Count == 0 ? Error.NotFound() : new DnsTabState(name.Items[0], staged.Items, changes.Items, jobs.Items);
    }
}

public sealed record DnsHistory(DomainHead Head, Page<DnsChangeRow> Changes);

/// <summary>The history of the DNS changes of a domain, forty to a page, newest first.</summary>
[Tool]
public sealed class ReadDnsChanges(TimeProvider clock) : Service<DomainPageIn, DnsHistory>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsHistory>> Run(Call<DomainPageIn> c)
    {
        var limit = Math.Clamp(c.In.Limit ?? 40, 1, 100);
        Guid? after = Cursor.TryDecode(c.In.Cursor, out var id) ? id : null;
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        var rows = batch.Add($"select {DnsStagedRows.ChangeColumns} from dns_changes where domain_id = $1 and ($2::uuid is null or id < $2) order by id desc limit $3", DnsStagedRows.Change, c.In.Id, after, limit + 1);
        await batch.RunAsync(c.Ct);
        return head.Build(clock.GetUtcNow()) is { } built ? new DnsHistory(built, Page<DnsChangeRow>.From(rows.Items, limit, x => Cursor.Encode(x.Id))) : Error.NotFound();
    }
}

/// <summary>One change of the history (the page that asks "undo this?" and the page that resolves an unclear one).</summary>
[Tool]
public sealed class ReadDnsChange : Service<ById, DnsChangeRow>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsChangeRow>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync($"select {DnsStagedRows.ChangeColumns} from dns_changes where id = $1", DnsStagedRows.Change, c.Ct, c.In.Id);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

public sealed record DomainDdns(DomainHead Head, Page<DdnsJob> Jobs);

/// <summary>The DDNS jobs of a domain by name and type, twenty-five to a page (each row carries the three small forms of its actions, about two kilobytes).</summary>
[Tool]
public sealed class ReadDomainDdns(TimeProvider clock) : Service<DomainPageIn, DomainDdns>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read");

    public const int PerPage = 25;

    protected override async ValueTask<Result<DomainDdns>> Run(Call<DomainPageIn> c)
    {
        var limit = Math.Clamp(c.In.Limit ?? PerPage, 1, 100);
        var key = Cursor.TryDecode(c.In.Cursor, 2, out var parts) ? (Name: parts[0], Type: parts[1]) : (Name: (string?)null, Type: (string?)null);
        var batch = c.Sql.Batch();
        var head = HeadQuery.Add(batch, c.In.Id);
        var jobs = batch.Add($"select {DdnsStore.Columns} from ddns_jobs j join domains d on d.id = j.domain_id where j.domain_id = $1 and ($2::text is null or (j.name, j.record_type) > ($2, $3)) order by j.name, j.record_type limit $4", DdnsStore.Read, c.In.Id, key.Name, key.Type, limit + 1);
        await batch.RunAsync(c.Ct);
        return head.Build(clock.GetUtcNow()) is { } built ? new DomainDdns(built, Page<DdnsJob>.From(jobs.Items, limit, j => Cursor.Encode(j.Name, j.RecordType))) : Error.NotFound();
    }
}

/// <summary>One DDNS job (the page that edits it).</summary>
[Tool]
public sealed class ReadDdnsJob : Service<ById, DdnsJob>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DdnsJob>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync($"select {DdnsStore.Columns} from ddns_jobs j join domains d on d.id = j.domain_id where j.id = $1", DdnsStore.Read, c.Ct, c.In.Id);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

// ---------- the changes that wait

/// <summary>A record to add or to change (<see cref="RecordId"/> names the record of the zone that is changed, null for a new one). <see cref="Ack"/> is the person's "I know it may then no longer be reachable" for a record a route answers on.</summary>
public sealed record StageRecordIn(Guid DomainId, string? RecordId, string? Name, string? Type, string? Destination, bool? Ack);

public sealed record StageDeleteIn(Guid DomainId, string? RecordId, bool? Ack);

internal static class Staging
{
    /// <summary>At most this many changes wait per person and domain (an apply sends at most fifty operations, and the page of the tab stays small).</summary>
    public const int MaxWaiting = 40;

    public static string NameOf(string? name) { var n = (name ?? "").Trim().ToLowerInvariant(); return n.Length == 0 ? "@" : n; }

    /// <summary>The record as the person typed it, checked by the rules of the zone (every wrong field at once).</summary>
    public static Error? CheckRecord(string? name, string? type, string? destination)
    {
        var v = new Validator();
        var dest = (destination ?? "").Trim();
        if (dest.Length == 0) v.Fail("destination", Validator.Required);
        DnsRules.CheckRecord(new DnsRecord(null, NameOf(name), type ?? "", null, dest), v);
        return v.Error;
    }

    public static DnsRecord Before(RecordView r) => new(r.Id, r.Name, r.Type, r.Priority, r.Destination);

    /// <summary>The kind and the operations of a change of one record: a new record, a new value (same name and type), or another name or type (the old record goes, a new one is made).</summary>
    public static (string Kind, IReadOnlyList<RecordOp> Ops) Ops(RecordView? existing, string name, string type, string destination)
    {
        var after = new DnsRecord(null, name, type, null, destination);
        if (existing is null) return ("create", [new(RecordOpKind.Create, null, after)]);
        var before = Before(existing);
        return existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && existing.Type == type
            ? ("update", [new(RecordOpKind.Update, before, after with { Id = existing.Id })])
            : ("update", [new(RecordOpKind.Delete, before, null), new(RecordOpKind.Create, null, after)]);
    }

    public static Error NeedsAck() => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["ack"] = "ack_required" });

    public static async ValueTask<Result<Guid?>> ProviderOf(SqlTx tx, Guid domainId, CancellationToken ct)
    {
        var rows = await tx.QueryAsync("select dns_provider_id from domains where id = $1", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, domainId);
        if (rows.Count == 0) return Error.NotFound();
        return rows[0] is null ? Error.Invalid("dns.no_provider", "This domain has no DNS provider.") : rows[0];
    }

    /// <summary>Puts a change on the list of this person for this domain; a change of a record that already waits takes the place of the old one, and rows older than their life are removed.</summary>
    public static async ValueTask<Result<StagedItem>> Put(SqlTx tx, Guid userId, Guid domainId, string? recordId, string kind, IReadOnlyList<RecordOp> ops, DateTimeOffset now, Guid? replaces, CancellationToken ct)
    {
        await tx.ExecAsync("delete from dns_staged where created_at < $1", ct, now - DnsStagedRows.Life);
        await tx.ExecAsync("delete from dns_staged where user_id = $1 and domain_id = $2 and (id = $3 or ($4::text is not null and record_id = $4))", ct, userId, domainId, replaces, recordId);
        var waiting = (await tx.QueryAsync("select count(*) from dns_staged where user_id = $1 and domain_id = $2", r => r.GetInt64(0), ct, userId, domainId))[0];
        if (waiting >= MaxWaiting) return Error.Conflict("dns.too_many_staged", "Too many changes wait: apply or discard them first.");
        var id = Ids.New();
        await tx.ExecAsync("insert into dns_staged (id, user_id, domain_id, record_id, kind, ops, created_at) values ($1, $2, $3, $4, $5, $6::text::jsonb, $7)", ct, id, userId, domainId, recordId, kind, JsonSerializer.Serialize(ops, DnsStagedRows.Json), now);
        return new StagedItem(id, recordId, kind, ops, now);
    }
}

/// <summary>
/// Adds a record or changes one: the change is checked (every wrong field at once) and put on the list of this person for this domain; nothing is sent to the provider. A change of an existing record starts from the list the part showed (a GET never calls the provider),
/// and the preview checks it against the live zone before anything is sent. A record a route answers on needs the person's "I know it may then no longer be reachable".
/// </summary>
[Tool]
public sealed class StageDnsRecord(DnsService dns, TimeProvider clock, IProxySettingsSource settings) : Service<StageRecordIn, StagedItem>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { GoesOut = false };

    protected override Error? Validate(StageRecordIn input) => Staging.CheckRecord(input.Name, input.Type, input.Destination);

    protected override async ValueTask<Result<StagedItem>> Run(Call<StageRecordIn> c)
    {
        var provider = await Staging.ProviderOf(c.Tx, c.In.DomainId, c.Ct);
        if (!provider.Ok) return provider.Error!;
        // a tool never stages a record of a locked host (the old name of a record that is renamed counts too)
        var zone = (await c.Tx.QueryAsync("select name from domains where id = $1", r => r.GetString(0), c.Ct, c.In.DomainId)).FirstOrDefault();
        if (zone is not null && await LockedDns.RefusedAsync(settings, c.Caller, zone, [c.In.Name, c.In.RecordId is { } old ? dns.ListedRecord(c.In.DomainId, old)?.Name : null], c.Ct) is { } locked) return locked;
        RecordView? existing = null;
        if (c.In.RecordId is { } rid)
        {
            existing = dns.ListedRecord(c.In.DomainId, rid);
            if (existing is null) return Error.Conflict("dns.list_stale", "The list of records is out of date: open it again.");
            if (!existing.Editable) return new Validator().Also(v => v.Fail(existing.OwnedByJob ? "name" : "type", existing.OwnedByJob ? "dns.owned_by_job" : "dns.type_readonly")).Error!;
            if (existing.CarriesRoute && c.In.Ack != true) return Staging.NeedsAck();
        }
        var name = Staging.NameOf(c.In.Name);
        var (kind, ops) = Staging.Ops(existing, name, c.In.Type!, c.In.Destination!.Trim());
        return await Staging.Put(c.Tx, c.UserId, c.In.DomainId, existing?.Id, kind, ops, clock.GetUtcNow(), null, c.Ct);
    }
}

/// <summary>Puts the deletion of a record on the list; a record a route answers on needs the person's acknowledgement first.</summary>
[Tool]
public sealed class StageDnsDelete(DnsService dns, TimeProvider clock, IProxySettingsSource settings) : Service<StageDeleteIn, StagedItem>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { GoesOut = false };

    protected override Error? Validate(StageDeleteIn input) => string.IsNullOrEmpty(input.RecordId) ? Error.Invalid("invalid", "The record is missing.") : null;

    protected override async ValueTask<Result<StagedItem>> Run(Call<StageDeleteIn> c)
    {
        var provider = await Staging.ProviderOf(c.Tx, c.In.DomainId, c.Ct);
        if (!provider.Ok) return provider.Error!;
        var existing = dns.ListedRecord(c.In.DomainId, c.In.RecordId!);
        if (existing is null) return Error.Conflict("dns.list_stale", "The list of records is out of date: open it again.");
        var zone = (await c.Tx.QueryAsync("select name from domains where id = $1", r => r.GetString(0), c.Ct, c.In.DomainId)).FirstOrDefault();
        if (zone is not null && await LockedDns.RefusedAsync(settings, c.Caller, zone, [existing.Name], c.Ct) is { } locked) return locked;
        if (!existing.Editable) return Error.Invalid(existing.OwnedByJob ? "dns.owned_by_job" : "dns.type_readonly", "This record is not deleted here.");
        if (existing.CarriesRoute && c.In.Ack != true) return Staging.NeedsAck();
        return await Staging.Put(c.Tx, c.UserId, c.In.DomainId, existing.Id, "delete", [new(RecordOpKind.Delete, Staging.Before(existing), null)], clock.GetUtcNow(), null, c.Ct);
    }
}

/// <summary>Takes one waiting change back (only this person's own).</summary>
[Tool]
public sealed class UnstageDns : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        await c.Tx.ExecAsync("delete from dns_staged where id = $1 and user_id = $2", c.Ct, c.In.Id, c.UserId);
        return default(None);
    }
}

/// <summary>Throws away every change of this person that waits for a domain ("discard", and after an apply: what was sent is no longer waiting).</summary>
[Tool]
public sealed class ClearStagedDns : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        await c.Tx.ExecAsync("delete from dns_staged where user_id = $1 and domain_id = $2", c.Ct, c.UserId, c.In.Id);
        return default(None);
    }
}

/// <summary>
/// "Send again" for a change the provider did not confirm: the same change goes on the list again (a new record, or the new value of the record that has this name and type now), so it is previewed and applied like any other, never sent behind the person's back.
/// </summary>
[Tool]
public sealed class RestageDnsChange(DnsService dns, TimeProvider clock, IProxySettingsSource settings) : Service<ById, StagedList>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { GoesOut = false };

    protected override async ValueTask<Result<StagedList>> Run(Call<ById> c)
    {
        var rows = await c.Tx.QueryAsync($"select {DnsStagedRows.ChangeColumns} from dns_changes where id = $1", DnsStagedRows.Change, c.Ct, c.In.Id);
        if (rows.Count == 0) return Error.NotFound();
        var change = rows[0];
        if (change.DomainId is not { } domainId || change.Result != "unknown" || change.UndoneBy is not null) return Error.Conflict("dns.not_undoable", "This change cannot be sent again.");
        var provider = await Staging.ProviderOf(c.Tx, domainId, c.Ct);
        if (!provider.Ok) return provider.Error!;
        if (await LockedDns.RefusedAsync(settings, c.Caller, change.DomainName, change.Ops.Select(o => o.After?.Name), c.Ct) is { } locked) return locked;
        if (dns.Listed(domainId) is not { } listed) return Error.Conflict("dns.list_stale", "The list of records is out of date: open it again.");
        var put = new List<StagedItem>();
        foreach (var op in change.Ops.Where(o => o.Kind != RecordOpKind.Delete && o.After is not null))
        {
            var after = op.After!;
            var existing = listed.FirstOrDefault(r => r.Name.Equals(after.Name, StringComparison.OrdinalIgnoreCase) && r.Type == after.Type);
            if (existing is { Editable: false }) continue;
            var (kind, ops) = Staging.Ops(existing, after.Name.ToLowerInvariant(), after.Type, after.Destination);
            var made = await Staging.Put(c.Tx, c.UserId, domainId, existing?.Id, kind, ops, clock.GetUtcNow(), null, c.Ct);
            if (!made.Ok) return made.Error!;
            put.Add(made.Value);
        }
        return new StagedList(change.DomainName, put);
    }
}

/// <summary>"Forget": the note on a record whose change was not confirmed goes away; nothing changes at the record.</summary>
[Tool]
public sealed class DismissDnsChange : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c) =>
        await c.Tx.ExecAsync("update dns_changes set dismissed = true where id = $1", c.Ct, c.In.Id) == 1 ? default(None) : Error.NotFound();
}

// ---------- the list at the provider

public sealed record DnsListed(RecordsResult Zone, DateTimeOffset At);

public sealed record DnsListIn(Guid Id, bool? Refresh);

/// <summary>
/// The records of a domain, read at the provider (a login: slow), or the list of the last minute. The whole list stays in the process; the part cuts a page out of it. Execute: it must not hold a connection while the provider answers.
/// A page asks it only for "Read again"; loading a page takes <see cref="ReadDnsHeld"/>.
/// </summary>
[Tool]
public sealed class ReadDnsListed(DnsService dns) : Service<DnsListIn, DnsListed>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsListed>> Run(Call<DnsListIn> c)
    {
        var got = await dns.RecordsCachedAsync(c.In.Id, c.In.Refresh == true, c.Ct);
        return got.Ok ? new DnsListed(got.Value.Result, got.Value.At) : got.Error!;
    }
}

public sealed record DnsHeld(DnsListed? List);

/// <summary>The last list of a domain as it is held in memory, however old, or none: what the domain page shows while it loads. Never calls the provider.</summary>
[NoTool("covered by read_dns_listed")]
public sealed class ReadDnsHeld(DnsService dns) : Service<ById, DnsHeld>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<DnsHeld>> Run(Call<ById> c) =>
        new DnsHeld(await dns.HeldAsync(c.In.Id, c.Ct) is { } held ? new DnsListed(held.Result, held.At) : null);
}

/// <summary>One record of the last list (at most five minutes old) and the time to live of the zone: what the page that edits or deletes a record starts from. In memory only: no connection, no call to the provider.</summary>
public sealed record ListedRecordOut(RecordView? Record, int Ttl);

[Tool]
public sealed class ReadListedRecord(DnsService dns) : Service<StageDeleteIn, ListedRecordOut>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override ValueTask<Result<ListedRecordOut>> Run(Call<StageDeleteIn> c) =>
        ValueTask.FromResult<Result<ListedRecordOut>>(new ListedRecordOut(string.IsNullOrEmpty(c.In.RecordId) ? null : dns.ListedRecord(c.In.DomainId, c.In.RecordId), dns.ListedTtl(c.In.DomainId)));
}
