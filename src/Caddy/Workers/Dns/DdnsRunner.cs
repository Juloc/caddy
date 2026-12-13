using Base.Core;
using Base.Data;
using Caddy.Proxy;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Caddy.Dns;

public sealed record DdnsJob(Guid Id, Guid DomainId, string DomainName, Guid ProviderId, string Name, string RecordType, int IntervalSeconds, bool Enabled, bool KeepOnMyAddress,
    string State, string? StateDetail, string? LastValue, DateTimeOffset? LastRunAt, DateTimeOffset NextRunAt, string FullName);

/// <summary>
/// The DDNS jobs (ARCHITECTURE.md, section 9): save, run, resume. A job keeps one name (A or AAAA) on the address two services agree on. It touches only the one
/// record it names, only under a domain of this app that uses the same provider (checked at save and at every run), and every write is read back.
/// </summary>
public sealed class DdnsRunner(DdnsStore jobs, ProxyStore store, IDnsClient client, IAddressFinder finder, TimeProvider clock, ILogger<DdnsRunner> log)
{
    public Task<List<DdnsJob>> JobsAsync(CancellationToken ct) => jobs.JobsAsync(ct);
    public Task<DdnsJob?> FindAsync(Guid id, CancellationToken ct) => jobs.FindAsync(id, ct);

    private static Task<bool> DevSetupAsync(CancellationToken ct) => Task.FromResult(DevSetup.IsOn);

    /// <summary>The checks of a job, at save and at every run: its name is a name of the zone that is not the module's (a wildcard first label is allowed), and its domain is enabled and uses a provider.</summary>
    public async Task<Result<(DomainData Domain, DnsAccount Account)>> CheckAsync(Guid domainId, Guid? providerOfJob, string name, string type, CancellationToken ct)
    {
        var v = new Validator();
        // a wildcard is allowed as the whole first label ("*", "*.sub"): its record follows the address like any other (the owner's "*.example.com")
        if (!DnsRules.IsName(name) || name.StartsWith(DnsRules.AcmePrefix, StringComparison.OrdinalIgnoreCase)) v.Fail("name", Validator.NotValid);
        if (type is not ("A" or "AAAA")) v.Fail("recordType", Validator.NotValid);
        if (v.Error is { } e) return e;
        if (await store.FindDomainAsync(domainId, ct) is not { Enabled: true, DnsProviderId: { } pid } domain) return Error.Invalid("ddns.not_under_domain", "This name is not under a domain of this app that uses a DNS provider.");
        if (DnsRules.InParentZone(domain, await store.DomainsAsync(ct))) return Error.Invalid("dns.in_parent_zone", "The records of this name are in the zone of the domain above it.");
        if (providerOfJob is { } expected && expected != pid) return Error.Invalid("ddns.not_under_domain", "The domain no longer uses the provider of this job.");
        if (await store.FindProviderAsync(pid, ct) is not { } provider || await store.SecretAsync(pid, ct) is not { } secret) return Error.Invalid("secrets.unreadable", "The stored secret cannot be read.");
        return (domain, new DnsAccount(pid, provider.CustomerNumber, provider.Endpoint, secret.ApiKey, secret.ApiPassword, await DevSetupAsync(ct)));
    }

    public sealed record FirstLook(string? Address, string? Existing, string Action, string? Detail);

    /// <summary>What the first run would do, shown before a job is made: the address now, what the zone holds under that name, and whether it would create, change, keep or refuse.</summary>
    public async Task<Result<FirstLook>> PreviewAsync(Guid domainId, string name, string type, bool keep, CancellationToken ct)
    {
        ProviderCallLog.Purpose.Value = "ddns";
        var ok = await CheckAsync(domainId, null, name, type, ct);
        if (!ok.Ok) return ok.Error!;
        var dev = await DevSetupAsync(ct); var v6 = type == "AAAA";
        var seen = await finder.FindAsync(v6, dev, ct);
        var d = DdnsLogic.Decide(seen.A, seen.B, v6, null, null, null, [], clock.GetUtcNow(), dev);
        if (d.Step != DdnsStep.Write) return new FirstLook(null, null, "uncertain", seen.Problem ?? d.Detail);
        var live = await client.RecordsAsync(ok.Value.Account, ok.Value.Domain.Name, ct);
        if (!live.Ok) return live.Error!;
        var existing = live.Value.Where(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && r.Type == type).ToList();
        if (existing.Count > 1) return new FirstLook(d.Address, string.Join(", ", existing.Select(e => e.Destination)), "ambiguous", null);
        if (existing.Count == 0) return new FirstLook(d.Address, null, "create", null);
        return new FirstLook(d.Address, existing[0].Destination, existing[0].Destination == d.Address ? "keep" : keep ? "change" : "refuse", null);
    }

    public async Task<Result<DdnsJob>> CreateAsync(Guid domainId, string name, string type, int intervalSeconds, bool keep, CancellationToken ct)
    {
        name = name.Trim().ToLowerInvariant();
        var ok = await CheckAsync(domainId, null, name, type, ct);
        if (!ok.Ok) return ok.Error!;
        if (intervalSeconds is < 60 or > 86400) return new Validator().Also(x => x.Fail("intervalSeconds", Validator.OutOfRange)).Error!;
        var id = Ids.New();
        try { await jobs.InsertAsync(id, domainId, ok.Value.Account.ProviderId, name, type, intervalSeconds, keep, clock.GetUtcNow(), ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("ddns.exists", "A job for this name exists already."); }
        Poke();
        return (await FindAsync(id, ct))!;
    }

    /// <summary>Changes only what is sent (a missing field stays as it is). Switching "keep on my address" on lets the job overwrite a value somebody else set, so it needs the first-run look again (<paramref name="confirmed"/>).</summary>
    public async Task<Result<DdnsJob?>> UpdateAsync(Guid id, int? interval, bool? enable, bool? keepOnMyAddress, bool confirmed, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } job) return (DdnsJob?)null;
        var intervalSeconds = interval ?? job.IntervalSeconds; var enabled = enable ?? job.Enabled; var keep = keepOnMyAddress ?? job.KeepOnMyAddress;
        if (intervalSeconds is < 60 or > 86400) return new Validator().Also(x => x.Fail("intervalSeconds", Validator.OutOfRange)).Error!;
        if (keep && !job.KeepOnMyAddress && !confirmed) return Error.Invalid("ddns.confirm_required", "Look at what the job would do and confirm it.");
        await jobs.UpdateAsync(id, intervalSeconds, enabled, keep, clock.GetUtcNow(), ct);
        Poke();
        return await FindAsync(id, ct);
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken ct) => jobs.DeleteAsync(id, ct);

    /// <summary>The owner looked at a job that stopped (flapping, changed elsewhere, a refused login) and wants it to go on: it forgets its trouble and runs at once.</summary>
    public async Task<bool> ResumeAsync(Guid id, CancellationToken ct)
    {
        var done = await jobs.ResumeAsync(id, clock.GetUtcNow(), ct);
        Poke();
        return done;
    }

    // ---------- the run
    private readonly SemaphoreSlim _wake = new(0);
    public void Poke() { if (_wake.CurrentCount == 0) _wake.Release(); }
    public Task WaitAsync(TimeSpan max, CancellationToken ct) => _wake.WaitAsync(max, ct);

    /// <summary>When the next job is due (null: none).</summary>
    public Task<DateTimeOffset?> NextDueAsync(CancellationToken ct) => jobs.NextDueAsync(ct);

    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var due = await jobs.DueAsync(clock.GetUtcNow(), ct);
        var lookups = new Dictionary<bool, Task<AddressAnswers>>();   // one question to the services per round and family, not one per job
        foreach (var job in due)
        {
            try { await RunAsync(job, ct, lookups); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "A DDNS run failed");
                await Fail(job, "error", "ddns.run_failed", ct);
            }
        }
        return due.Count;
    }

    private Task Save(DdnsJob job, string state, string? detail, string? last, string? seen, DateTimeOffset? seenAt, bool wrote, bool verified, int errors, TimeSpan next, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return jobs.SaveRunAsync(job.Id, state, detail, last, seen, seenAt, wrote, verified, errors, now, now + next, ct);
    }

    private async Task Fail(DdnsJob job, string state, string code, CancellationToken ct, DdnsRunRow? row = null, bool sentUpdate = false)
    {
        var errors = await jobs.ErrorsAsync(job.Id, ct) + 1;
        // an account that refuses the login is not tried again and again: the job stops and says so
        var stopped = code is "dns.login_failed" or "ddns.not_under_domain";
        // the sighting of the new address is kept (a failure is no reason to look again from the start) and a sent update counts toward the flapping limit, written or not
        await Save(job, stopped ? "stopped" : state, code, job.LastValue, row?.LastSeenValue, row?.LastSeenAt, sentUpdate, false, errors, stopped ? TimeSpan.FromHours(1) : DdnsLogic.Backoff(errors), ct);
    }

    public async Task RunAsync(DdnsJob job, CancellationToken ct, Dictionary<bool, Task<AddressAnswers>>? lookups = null)
    {
        ProviderCallLog.Purpose.Value = "ddns";
        var now = clock.GetUtcNow(); var v6 = job.RecordType == "AAAA";
        var ok = await CheckAsync(job.DomainId, job.ProviderId, job.Name, job.RecordType, ct);   // the same rules as at save, at every run
        if (!ok.Ok) { await Fail(job, "stopped", ok.Error!.Code == "invalid" ? "ddns.not_under_domain" : ok.Error.Code, ct); return; }
        var (domain, account) = ok.Value;
        var row = await jobs.RunRowAsync(job.Id, ct);
        var dev = await DevSetupAsync(ct);
        if (lookups is null) lookups = [];
        if (!lookups.TryGetValue(v6, out var asked)) lookups[v6] = asked = finder.FindAsync(v6, dev, ct);
        var seen = await asked;
        var d = DdnsLogic.Decide(seen.A, seen.B, v6, job.LastValue, row.LastSeenValue, row.LastSeenAt, row.ChangeTimes, now, dev);
        var interval = DdnsLogic.Next(job.IntervalSeconds, Random.Shared.NextDouble());
        if (seen.Problem is { } problem) { await Save(job, "uncertain", problem, job.LastValue, row.LastSeenValue, row.LastSeenAt, false, false, row.Errors, interval, ct); return; }   // the setting is wrong: nothing is asked or changed

        switch (d.Step)
        {
            case DdnsStep.Uncertain:
                await Save(job, "uncertain", d.Detail, job.LastValue, row.LastSeenValue, row.LastSeenAt, false, false, row.Errors, interval, ct); return;   // nothing is changed, the last good value stays
            case DdnsStep.Flapping:
                await Save(job, "flapping", d.Address, job.LastValue, d.SeenValue, d.SeenAt, false, false, row.Errors, interval, ct); return;
            case DdnsStep.Wait:
                await Save(job, "ok", $"seen {d.Address}", job.LastValue, d.SeenValue, d.SeenAt, false, false, row.Errors, interval, ct); return;
        }

        // the address is settled (equal to the last one, or confirmed): the provider is only asked when it must be, or once a day to verify the record
        var verifyDue = row.LastVerify is null || now - row.LastVerify >= TimeSpan.FromHours(24);
        if (d.Step == DdnsStep.Nothing && !verifyDue) { await Save(job, "ok", null, job.LastValue, null, null, false, false, row.Errors, interval, ct); return; }

        // read, compare, write and read back are one hold of the account's lock with one login (a second operation on the account waits)
        var round = await client.ExclusiveAsync<bool>(account, c => Locked(c, job, domain, account, row, d, interval, now, ct), ct);
        if (!round.Ok) await Fail(job, round.Error!.Code is "dns.login_failed" ? "stopped" : "error", round.Error.Code, ct, row);
    }

    private async Task<Result<bool>> Locked(IDnsClient c, DdnsJob job, DomainData domain, DnsAccount account, DdnsRunRow row, DdnsDecision d, TimeSpan interval, DateTimeOffset now, CancellationToken ct)
    {
        var live = await c.RecordsAsync(account, domain.Name, ct);
        if (!live.Ok) { await Fail(job, live.Error!.Code is "dns.login_failed" ? "stopped" : "error", live.Error.Code, ct, row); return true; }
        var found = live.Value.Where(r => r.Name.Equals(job.Name, StringComparison.OrdinalIgnoreCase) && r.Type == job.RecordType).ToList();
        var address = d.Address!;
        if (found.Count > 1) { await Save(job, "changed_elsewhere", "ddns.ambiguous", job.LastValue, null, null, false, false, 0, interval, ct); return true; }

        RecordOp? op = null;
        if (found.Count == 0)
        {
            if (job.LastValue is not null) { await Save(job, "changed_elsewhere", "ddns.record_gone", job.LastValue, null, null, false, false, 0, interval, ct); return true; }   // created only at the first run
            op = new RecordOp(RecordOpKind.Create, null, new DnsRecord(null, job.Name, job.RecordType, null, address));
        }
        else if (found[0].Destination == address) { await Save(job, "ok", null, address, null, null, false, true, 0, interval, ct); return true; }   // already right: nothing to write
        else
        {
            var foreign = job.LastValue is null || found[0].Destination != job.LastValue;   // not what this job set: somebody else's value
            if (foreign && !job.KeepOnMyAddress) { await Save(job, "changed_elsewhere", $"ddns.found {found[0].Destination}", job.LastValue, null, null, false, false, 0, interval, ct); return true; }
            op = new RecordOp(RecordOpKind.Update, found[0], found[0] with { Destination = address });
        }

        var planned = DnsRules.Plan(live.Value, [op]);   // the same rules as a change by hand (the job's own record is not 'owned' for its own write)
        if (!planned.Ok) { await Save(job, "stopped", "ddns.rules", job.LastValue, null, null, false, false, 0, interval, ct); return true; }
        op = planned.Value.Ops[0];
        // a job that was deleted, switched off or moved while this run was busy does not write (one more look, just before the send)
        if (await FindAsync(job.Id, ct) is not { Enabled: true } now2 || now2.DomainId != job.DomainId || now2.ProviderId != job.ProviderId || !(await CheckAsync(job.DomainId, job.ProviderId, job.Name, job.RecordType, ct)).Ok) return true;
        // the trace comes first: a crash in the middle of the send leaves a row in state "sending"
        var changeId = Ids.New();
        await jobs.BeginChangeAsync(changeId, account.ProviderId, domain.Id, domain.Name,
            System.Text.Json.JsonSerializer.Serialize(new[] { op }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), DnsRules.Digest(live.Value), CancellationToken.None);
        var sent = await c.UpdateAsync(account, domain.Name, [op], CancellationToken.None);
        var after = await c.RecordsAsync(account, domain.Name, CancellationToken.None);   // read back
        var good = after.Ok && DnsRules.SameContent(after.Value, planned.Value.Zone);
        var outcome = good ? "applied" : !after.Ok ? "unknown" : sent.Ok ? "partial" : "failed";
        var outcomeCode = good ? null : !after.Ok ? "dns.readback_failed" : sent.Ok ? "dns.readback_differs" : sent.Error!.Code;
        // a failing write is one row of history per attempt, but not without end: beyond 6 failed rows per domain and hour a row of a plain failure is dropped (the job still counts the attempt); a write that may have happened (partial, unknown) always stays
        var failedRecently = good ? 0 : await jobs.FailedChangesSinceAsync(domain.Id, now - TimeSpan.FromHours(1), changeId, CancellationToken.None);
        if (good || outcome != "failed" || failedRecently < DdnsLogic.FlapLimitPerHour) await jobs.FinishChangeAsync(changeId, outcome, outcomeCode, CancellationToken.None);
        else await jobs.DropChangeAsync(changeId, CancellationToken.None);
        if (!good) { await Fail(job, "error", !after.Ok ? "dns.readback_failed" : sent.Ok ? "dns.readback_differs" : sent.Error!.Code, CancellationToken.None, row, sentUpdate: true); return true; }
        await Save(job, "ok", null, address, null, null, true, true, 0, interval, CancellationToken.None);
        return true;
    }
}

public static class ValidatorExt { public static Validator Also(this Validator v, Action<Validator> a) { a(v); return v; } }
