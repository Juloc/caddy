using Base.Core;
using Base.Data;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Dns;

public sealed record DomainCheck(string Domain, bool Ok, int? Records, string? Code);
public sealed record ProviderTestResult(bool Ok, string? Code, IReadOnlyList<DomainCheck> Domains);
public sealed record WriteTestResult(bool Ok, string? Code, IReadOnlyList<string> Steps, string? Left);

/// <summary>
/// "Test connection" and "Test writing" (ARCHITECTURE.md, section 9). The connection test proves that the login works and that every domain that uses the provider is a
/// zone of this account that can be read. It does not prove that writing is allowed: that is the separate, explicit write test, which makes one TXT record, reads it back,
/// deletes it, reads back again, and refuses to start when a record of that name is already there.
/// </summary>
public sealed class ProviderChecks(NpgsqlDataSource db, ProxyStore store, IDnsClient client)
{
    public const string TestName = "_caddy-write-test";

    private async Task<DnsAccount?> AccountAsync(Guid providerId, CancellationToken ct)
    {
        if (await store.FindProviderAsync(providerId, ct) is not { } p || await store.SecretAsync(providerId, ct) is not { } secret) return null;
        return new DnsAccount(providerId, p.CustomerNumber, p.Endpoint, secret.ApiKey, secret.ApiPassword, DevSetup.IsOn, p.Kind);
    }

    public async Task<ProviderTestResult?> TestAsync(Guid providerId, CancellationToken ct)
    {
        ProviderCallLog.Purpose.Value = "test";
        if (await store.FindProviderAsync(providerId, ct) is null) return null;
        if (await AccountAsync(providerId, ct) is not { } account) return new(false, "secrets.unreadable", []);
        // the login and every zone are one hold of the account's lock with one login
        var r = await client.ExclusiveAsync<ProviderTestResult>(account, async c =>
        {
            var checks = new List<DomainCheck>();
            var all = await store.DomainsAsync(ct);
            foreach (var d in all.Where(d => d.DnsProviderId == providerId && d.Enabled && !DnsRules.InParentZone(d, all)))   // a row inside another row's zone is no zone of its own
            {
                var zone = await c.ZoneAsync(account, d.Name, ct);
                if (!zone.Ok) { checks.Add(new(d.Name, false, null, zone.Error!.Code)); continue; }
                var records = await c.RecordsAsync(account, d.Name, ct);
                checks.Add(records.Ok ? new(d.Name, true, records.Value.Length, null) : new(d.Name, false, null, records.Error!.Code));
            }
            return new ProviderTestResult(checks.All(x => x.Ok), null, checks);
        }, ct);
        return r.Ok ? r.Value : new(false, r.Error!.Code, []);
    }

    public async Task<Result<WriteTestResult>> TestWriteAsync(Guid providerId, Guid domainId, Guid? actorId, string actorName, CancellationToken ct)
    {
        ProviderCallLog.Purpose.Value = "test";
        if (await store.FindDomainAsync(domainId, ct) is not { Enabled: true } domain || domain.DnsProviderId != providerId) return Error.Invalid("dns.no_provider", "This domain does not use this provider.");
        if (DnsRules.InParentZone(domain, await store.DomainsAsync(ct))) return Error.Invalid("dns.in_parent_zone", "The records of this name are in the zone of the domain above it.");
        if (await AccountAsync(providerId, ct) is not { } account) return Error.Invalid("secrets.unreadable", "The stored secret cannot be read.");
        return await client.ExclusiveAsync<WriteTestResult>(account, c => WriteTestLocked(c, account, domain, providerId, actorId, actorName, ct), ct);
    }

    private async Task<Result<WriteTestResult>> WriteTestLocked(IDnsClient client, DnsAccount account, DomainData domain, Guid providerId, Guid? actorId, string actorName, CancellationToken ct)
    {
        var before = await client.RecordsAsync(account, domain.Name, ct);
        if (!before.Ok) return before.Error!;
        // a record of this name that this run did not make: refuse, whatever it is (it may be somebody's, and the test must never delete what it did not make)
        if (before.Value.Any(r => r.Name.Equals(TestName, StringComparison.OrdinalIgnoreCase))) return Error.Conflict("dns.write_test_exists", "A record named " + TestName + " exists already.");

        var steps = new List<string>(); string? left = null;
        var made = new DnsRecord(null, TestName, "TXT", null, "caddy-write-test-" + Ids.Token(6));
        var ops = new List<RecordOp> { new(RecordOpKind.Create, null, made) };
        async Task<WriteTestResult> End(bool ok, string? code)
        {
            await db.ExecAsync("insert into dns_changes (id, actor_id, actor_name, provider_id, domain_id, domain_name, kind, ops, result, error_code) values ($1, $2, $3, $4, $5, $6, 'test', $7::text::jsonb, $8, $9)",
                CancellationToken.None, Ids.New(), actorId, actorName, providerId, domain.Id, domain.Name, System.Text.Json.JsonSerializer.Serialize(ops, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), ok ? "applied" : "failed", code);
            return new WriteTestResult(ok, code, steps, left);
        }

        var created = await client.UpdateAsync(account, domain.Name, [new RecordOp(RecordOpKind.Create, null, made)], CancellationToken.None);
        var read = await client.RecordsAsync(account, domain.Name, CancellationToken.None);
        var mine = read.Ok ? read.Value.FirstOrDefault(r => r.Name.Equals(TestName, StringComparison.OrdinalIgnoreCase) && r.Destination == made.Destination) : null;
        // when the read after the create failed we do not know whether the record is there: it is said as possibly left
        if (!read.Ok) left = TestName + " (" + made.Destination + ")";
        if (!created.Ok && mine is null) { steps.Add("create:failed"); return await End(false, created.Error!.Code); }
        if (mine is null) { steps.Add("create:not_confirmed"); return await End(false, read.Ok ? "dns.readback_differs" : "dns.readback_failed"); }
        steps.Add("create:ok");
        ops = [new RecordOp(RecordOpKind.Create, null, mine)];

        // only the record this run made (found by its own random value), never another
        var deleted = await client.UpdateAsync(account, domain.Name, [new RecordOp(RecordOpKind.Delete, mine, null)], CancellationToken.None);
        var after = await client.RecordsAsync(account, domain.Name, CancellationToken.None);
        if (after.Ok && !after.Value.Any(r => r.Id == mine.Id)) { steps.Add("delete:ok"); return await End(true, null); }
        steps.Add("delete:failed"); left = TestName + " (" + mine.Destination + ")";   // the record this run made is still there, or not known to be gone
        return await End(false, deleted.Ok ? "dns.readback_differs" : deleted.Error!.Code);
    }
}
