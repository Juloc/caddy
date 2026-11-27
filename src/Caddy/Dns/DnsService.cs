using System.Text.Json;
using Base.Core;
using Base.Data;
using Caddy.Gate;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Dns;

public sealed record RecordView(string? Id, string Name, string FullName, string Type, int? Priority, string Destination, bool Editable, bool OwnedByJob, bool CarriesRoute);
public sealed record RecordsResult(string Digest, IReadOnlyList<RecordView> Records, int? Ttl);
public sealed record DnsWarning(string Code, string Subject);
public sealed record DnsPreview(string Digest, IReadOnlyList<DnsChange> Changes, IReadOnlyList<DnsWarning> Warnings, IReadOnlyList<string> ConfirmNames);
public sealed record DnsApplied(string Result, string Digest, Guid ChangeId, IReadOnlyList<string> Differing);
public sealed record DnsChangeView(Guid Id, DateTimeOffset At, string ActorName, string DomainName, string Kind, IReadOnlyList<DnsChange> Changes, string Result, string? ErrorCode, Guid? UndoneBy);

/// <summary>
/// Record changes (ARCHITECTURE.md, section 9): list, preview, apply with a digest and a read-back, history, undo. A wrong record takes a site off the net,
/// so nothing is sent without a preview of the live zone, and what was sent is read back and compared.
/// </summary>
public sealed class DnsService(NpgsqlDataSource db, ProxyStore store, IDnsClient client)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Plain http to a provider is only for the development setup (the host environment, not a setting).</summary>
    private static Task<bool> DevSetupAsync(CancellationToken ct) => Task.FromResult(DevSetup.IsOn);

    public async Task<Result<(DnsAccount Account, DomainData Domain)>> AccountAsync(Guid domainId, CancellationToken ct)
    {
        if (await store.FindDomainAsync(domainId, ct) is not { } domain) return Error.NotFound();
        // a domain that lies inside another domain of this app (os.example.com under example.com, made for its own wildcard certificate) is no zone of its own
        // at the provider: its records are the parent's and are listed and changed there
        if ((await store.DomainsAsync(ct)).Any(d => d.Id != domain.Id && domain.Name.EndsWith("." + d.Name, StringComparison.OrdinalIgnoreCase)))
            return Error.Invalid("dns.in_parent_zone", "The records of this name are in the zone of the domain above it.");
        if (domain.DnsProviderId is not { } pid || await store.FindProviderAsync(pid, ct) is not { } provider) return Error.Invalid("dns.no_provider", "This domain has no DNS provider.");
        if (await store.SecretAsync(pid, ct) is not { } secret) return Error.Invalid("secrets.unreadable", "The stored secret cannot be read.");
        return (new DnsAccount(pid, provider.CustomerNumber, provider.Endpoint, secret.ApiKey, secret.ApiPassword, await DevSetupAsync(ct)), domain);
    }

    private async Task<HashSet<string>> OwnedByJobsAsync(Guid domainId, CancellationToken ct) =>
        [.. (await db.QueryAsync("select name, record_type from ddns_jobs where domain_id = $1", r => $"{r.GetString(0).ToLowerInvariant()}|{r.GetString(1)}", ct, domainId))];

    /// <summary>
    /// The full names (host names) that carry a route of this app anywhere in this zone, with wildcards as patterns: the routes of this domain and of every other
    /// domain row below it (a row "sub.example.com" lives in the zone "example.com").
    /// </summary>
    private async Task<List<string>> RouteHostsAsync(DomainData domain, CancellationToken ct)
    {
        var inZone = (await store.DomainsAsync(ct)).Where(d => d.Id == domain.Id || d.Name.Equals(domain.Name, StringComparison.OrdinalIgnoreCase) || d.Name.EndsWith("." + domain.Name, StringComparison.OrdinalIgnoreCase)).ToDictionary(d => d.Id);
        return [.. (await store.RoutesAsync(ct)).Where(r => r.Enabled && inZone.ContainsKey(r.DomainId)).Select(r => ProxyValidator.HostOf(inZone[r.DomainId], r))];
    }

    /// <summary>Does a route answer on this name? A wildcard record covers every route host below it, a wildcard route host is covered by a record that names it.</summary>
    private static bool CarriesRoute(IEnumerable<string> hosts, string fullName) => hosts.Any(h => GateRules.HostMatches(h, fullName) || GateRules.HostMatches(fullName, h));

    public async Task<Result<RecordsResult>> RecordsAsync(Guid domainId, CancellationToken ct)
    {
        var acct = await AccountAsync(domainId, ct);
        if (!acct.Ok) return acct.Error!;
        var (account, domain) = acct.Value;
        // the list and the zone's time to live in one login
        var got = await client.ExclusiveAsync<(DnsRecord[] Records, ZoneInfo? Zone)>(account, async c =>
        {
            var l = await c.RecordsAsync(account, domain.Name, ct);
            if (!l.Ok) return l.Error!;
            var z = await c.ZoneAsync(account, domain.Name, ct);
            return (l.Value, z.Ok ? z.Value : null);
        }, ct);
        if (!got.Ok) return got.Error!;
        var list = (Records: got.Value.Records, Zone: got.Value.Zone);
        var owned = await OwnedByJobsAsync(domainId, ct); var hosts = await RouteHostsAsync(domain, ct);
        var visible = list.Records.Where(r => !DnsRules.IsHidden(r)).Select(r =>
            new RecordView(r.Id, r.Name, DnsRules.FullName(domain.Name, r.Name), r.Type, r.Priority, r.Destination, DnsRules.IsEditable(r.Type) && !owned.Contains($"{r.Name}|{r.Type}"), owned.Contains($"{r.Name}|{r.Type}"), CarriesRoute(hosts, DnsRules.FullName(domain.Name, r.Name))));
        return new RecordsResult(DnsRules.Digest(list.Records), [.. visible.OrderBy(r => r.Name == "@" ? "" : r.Name, StringComparer.Ordinal).ThenBy(r => r.Type)], list.Zone?.Ttl);
    }

    private sealed record Plan(IReadOnlyList<DnsRecord> Current, IReadOnlyList<DnsRecord> Expected, IReadOnlyList<RecordOp> Ops, IReadOnlyList<DnsChange> Changes, IReadOnlyList<DnsWarning> Warnings, IReadOnlyList<string> Confirm, string Digest);

    private async Task<Result<Plan>> PlanAsync(IDnsClient c, DnsAccount account, DomainData domain, Guid domainId, IReadOnlyList<RecordOp> ops, string? expect, CancellationToken ct)
    {
        var live = await c.RecordsAsync(account, domain.Name, ct);
        if (!live.Ok) return live.Error!;
        // an apply looks at the digest first: a zone that is not the one that was previewed is said so before anything else about the operations
        if (expect is not null && (expect.Length == 0 || expect != DnsRules.Digest(live.Value))) return Error.Conflict("dns.changed_since_preview", "The zone changed after the preview.");
        var planned = DnsRules.Plan(live.Value, ops, await OwnedByJobsAsync(domainId, ct));
        if (!planned.Ok) return planned.Error!;
        ops = planned.Value.Ops;                                   // from here only the checked operations exist: the request's own ids and values are gone
        var hosts = await RouteHostsAsync(domain, ct);
        var known = await db.QueryAsync("select last_value, last_seen_value from ddns_jobs where domain_id = $1", r => (r.TextOrNull(0), r.TextOrNull(1)), ct, domainId);
        var proxyAddresses = known.SelectMany(k => new[] { k.Item1, k.Item2 }).Where(x => x is not null).ToHashSet();
        var warnings = new List<DnsWarning>(); var confirm = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var op in ops)
        {
            var r = op.Before ?? op.After!; var full = DnsRules.FullName(domain.Name, r.Name);
            var carries = CarriesRoute(hosts, full);
            if (carries) warnings.Add(new("dns.route_name", full));
            if (op.Kind == RecordOpKind.Delete && carries) confirm.Add(full);                                    // a name that carries a route
            if (r.Name is "@" or "*" && op.Kind != RecordOpKind.Create) confirm.Add(full);                       // the apex and the wildcard
            if (op.After is { Type: "A" or "AAAA" } a && carries && proxyAddresses.Count > 0 && !proxyAddresses.Contains(a.Destination)) warnings.Add(new("dns.not_this_proxy", full));
        }
        var plan = new Plan(live.Value, planned.Value.Zone, ops, DnsRules.Describe(ops), warnings.DistinctBy(w => (w.Code, w.Subject)).ToList(), [.. confirm], DnsRules.Digest(live.Value));
        return plan;
    }

    public async Task<Result<DnsPreview>> PreviewAsync(Guid domainId, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        var acct = await AccountAsync(domainId, ct);
        if (!acct.Ok) return acct.Error!;
        var (account, domain) = acct.Value;
        return await client.ExclusiveAsync<DnsPreview>(account, async c =>
        {
            var p = await PlanAsync(c, account, domain, domainId, ops, null, ct);
            return p.Ok ? new DnsPreview(p.Value.Digest, p.Value.Changes, p.Value.Warnings, p.Value.Confirm) : p.Error!;
        }, ct);
    }

    public async Task<Result<DnsApplied>> ApplyAsync(Guid domainId, IReadOnlyList<RecordOp> ops, string? expect, IReadOnlyList<string>? confirm, string kind, Guid? undoes, Guid? actorId, string actorName, CancellationToken ct)
    {
        var acct = await AccountAsync(domainId, ct);
        if (!acct.Ok) return acct.Error!;
        var (account, domain) = acct.Value;
        // the whole of read, compare, write and read back is one hold of the account's lock with one login: two applies with the same digest cannot both send
        return await client.ExclusiveAsync(account, c => ApplyLocked(c, account, domain, ops, expect, confirm, kind, undoes, actorId, actorName, ct), ct);
    }

    private async Task<Result<DnsApplied>> ApplyLocked(IDnsClient c, DnsAccount account, DomainData domain, IReadOnlyList<RecordOp> ops, string? expect, IReadOnlyList<string>? confirm, string kind, Guid? undoes, Guid? actorId, string actorName, CancellationToken ct)
    {
        var p = await PlanAsync(c, account, domain, domain.Id, ops, expect ?? "", ct);
        if (!p.Ok) return p.Error!;
        var plan = p.Value;
        if (string.IsNullOrEmpty(expect) || expect != plan.Digest) return Error.Conflict("dns.changed_since_preview", "The zone changed after the preview.");
        var typed = (confirm ?? []).Select(n => n.Trim().ToLowerInvariant()).ToHashSet();
        var missing = plan.Confirm.Where(n => !typed.Contains(n.ToLowerInvariant())).ToList();
        if (missing.Count > 0) return new Error(ErrorKind.Invalid, "dns.confirm_required", "Type the name to confirm.", missing.ToDictionary(n => "confirm." + n, _ => "dns.confirm_required"));

        // from here the provider is written to: from the digest on, what was previewed is what is sent
        ops = plan.Ops;
        // the trace comes first: a crash or a restart in the middle of the send leaves a row in state "sending", never nothing
        var id = Ids.New();
        await db.ExecAsync("insert into dns_changes (id, actor_id, actor_name, provider_id, domain_id, domain_name, kind, ops, before_digest, result) values ($1, $2, $3, $4, $5, $6, $7, $8::text::jsonb, $9, 'sending')",
            CancellationToken.None, id, actorId, actorName, account.ProviderId, domain.Id, domain.Name, kind, JsonSerializer.Serialize(ops, Json), plan.Digest);
        var sent = await c.UpdateAsync(account, domain.Name, ops, CancellationToken.None);
        var result = "failed"; string? code = sent.Ok ? null : sent.Error!.Code; var differing = new List<string>();
        var after = await c.RecordsAsync(account, domain.Name, CancellationToken.None);   // the read-back: what is really there
        if (after.Ok)
        {
            if (DnsRules.SameContent(after.Value, plan.Expected)) result = "applied";
            else
            {
                result = sent.Ok || !DnsRules.SameContent(after.Value, plan.Current) ? "partial" : "failed";   // nothing changed is a failure, something is partial
                var want = plan.Expected.Where(r => !DnsRules.IsHidden(r)).Select(r => $"{r.Name}|{r.Type}|{r.Destination}").ToHashSet(); var have = after.Value.Where(r => !DnsRules.IsHidden(r)).Select(r => $"{r.Name}|{r.Type}|{r.Destination}").ToHashSet();
                differing = [.. want.Except(have).Select(x => "missing " + x), .. have.Except(want).Select(x => "unexpected " + x)];
                code ??= "dns.readback_differs";
            }
        }
        else { result = "unknown"; code = "dns.readback_failed"; }   // we do not know what the provider holds now: never "failed, nothing changed", and the change stays undoable
        // the ids of created records are the provider's: stored with the operations so that an undo can find them
        var stored = ops.Select(o => o.Kind == RecordOpKind.Create && after.Ok ? o with { After = o.After! with { Id = after.Value.FirstOrDefault(r => r.Name.Equals(o.After.Name, StringComparison.OrdinalIgnoreCase) && r.Type == o.After.Type && r.Destination == o.After.Destination)?.Id } } : o).ToList();
        await db.ExecAsync("update dns_changes set ops = $2::text::jsonb, result = $3, error_code = $4 where id = $1", CancellationToken.None, id, JsonSerializer.Serialize(stored, Json), result, code);
        if (undoes is { } original && result == "applied") await db.ExecAsync("update dns_changes set undone_by = $2 where id = $1", CancellationToken.None, original, id);
        return new DnsApplied(result, after.Ok ? DnsRules.Digest(after.Value) : plan.Digest, id, differing);
    }

    private static DnsChangeView View(NpgsqlDataReader r) => new(r.GetGuid(0), r.Time(1), r.GetString(2), r.GetString(3), r.GetString(4),
        DnsRules.Describe(JsonSerializer.Deserialize<List<RecordOp>>(r.GetString(5), Json) ?? []), r.GetString(6), r.TextOrNull(7), r.IsDBNull(8) ? null : r.GetGuid(8));

    public async Task<Page<DnsChangeView>> HistoryAsync(Guid? domainId, PageRequest page, CancellationToken ct)
    {
        Guid? after = Cursor.TryDecode(page.Cursor, out var c) ? c : null;
        var rows = await db.QueryAsync("select id, at, actor_name, domain_name, kind, ops::text, result, error_code, undone_by from dns_changes where ($1::uuid is null or domain_id = $1) and ($2::uuid is null or id < $2) order by id desc limit $3",
            View, ct, domainId, after, page.Limit + 1);
        return Page<DnsChangeView>.From(rows, page.Limit, v => Cursor.Encode(v.Id));
    }

    private sealed record ChangeRow(Guid? Domain, string Ops, string Result, Guid? Undone, string Kind, Guid? Provider);

    private async Task<Result<(Guid DomainId, IReadOnlyList<RecordOp> Reverse)>> UndoOpsAsync(Guid changeId, CancellationToken ct)
    {
        var row = await db.FirstAsync("select domain_id, ops::text, result, undone_by, kind, provider_id from dns_changes where id = $1",
            r => new ChangeRow(r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5)), ct, changeId);
        if (row is null) return Error.NotFound();
        if (row.Domain is not { } domainId || row.Result is not ("applied" or "partial" or "unknown") || row.Undone is not null || row.Kind is "test" or "ddns") return Error.Conflict("dns.not_undoable", "This change cannot be undone.");   // a job's own writes are not undone by hand: the job would write them again
        // only at the provider that made it: a domain that uses another provider now has other records, and the old ids mean nothing there
        if (await store.FindDomainAsync(domainId, ct) is not { DnsProviderId: { } now } || row.Provider != now) return Error.Conflict("dns.not_undoable", "The domain does not use the provider of this change any more.");
        var live = await RecordsRawAsync(domainId, ct);
        if (!live.Ok) return live.Error!;
        var reverse = DnsRules.Reverse(JsonSerializer.Deserialize<List<RecordOp>>(row.Ops, Json) ?? [], live.Value);
        return reverse.Count == 0 ? Error.Conflict("dns.not_undoable", "There is nothing left to undo.") : (domainId, reverse);
    }

    private async Task<Result<DnsRecord[]>> RecordsRawAsync(Guid domainId, CancellationToken ct)
    {
        var acct = await AccountAsync(domainId, ct);
        return acct.Ok ? await client.RecordsAsync(acct.Value.Account, acct.Value.Domain.Name, ct) : acct.Error!;
    }

    public async Task<Result<DnsPreview>> UndoPreviewAsync(Guid changeId, CancellationToken ct)
    {
        var u = await UndoOpsAsync(changeId, ct);
        return u.Ok ? await PreviewAsync(u.Value.DomainId, u.Value.Reverse, ct) : u.Error!;
    }

    public async Task<Result<DnsApplied>> UndoAsync(Guid changeId, string? expect, IReadOnlyList<string>? confirm, Guid? actorId, string actorName, CancellationToken ct)
    {
        var u = await UndoOpsAsync(changeId, ct);
        return u.Ok ? await ApplyAsync(u.Value.DomainId, u.Value.Reverse, expect, confirm, "undo", changeId, actorId, actorName, ct) : u.Error!;
    }
}

public sealed record DnsOpsBody(List<RecordOp>? Ops, string? Expect, List<string>? Confirm);
