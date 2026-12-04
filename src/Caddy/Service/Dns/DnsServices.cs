using Base.Core;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Services;

// DNS records of a domain and the DDNS jobs (section 9). Everything needs the administrator, except the list of DDNS jobs (a read of the installation's data). stopgap: Op.Execute over the stores that own their connections, see ProxyServices.cs.
// A read of the records is a login at the provider: it is slow and must not hold the request's connection.

/// <summary>The records of a domain, read live at its provider (the address of 0.x: the domain is in the path).</summary>
[ServiceEndpoint("GET", "/api/dns/{id}/records")]
[NoTool("calls the DNS provider with its keys and may cost provider requests")]
public sealed class ReadDnsRecords(DnsService dns) : Service<ById, RecordsResult>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.read", Area.Admin);
    protected override async ValueTask<Result<RecordsResult>> Run(Call<ById> c) => await dns.RecordsAsync(c.In.Id, c.Ct);
}

[ServiceEndpoint("POST", "/api/dns/{id}/preview")]
[NoTool("calls the DNS provider with its keys")]
public sealed class PreviewDnsChange(DnsService dns) : Service<DnsOpsIn, DnsPreview>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);
    protected override Error? Validate(DnsOpsIn input) => input.Ops is { Count: > 0 } ? null : Error.Invalid("dns.no_changes", "There is nothing to change.");
    protected override async ValueTask<Result<DnsPreview>> Run(Call<DnsOpsIn> c) => await dns.PreviewAsync(c.In.Id, c.In.Ops!, c.Ct);
}

[ServiceEndpoint("POST", "/api/dns/{id}/apply")]
[NoTool("changes DNS records at the provider; a person decides")]
public sealed class ApplyDnsChange(DnsService dns) : Service<DnsOpsIn, DnsApplied>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override Error? Validate(DnsOpsIn input) => input.Ops is { Count: > 0 } ? null : Error.Invalid("dns.no_changes", "There is nothing to change.");
    protected override async ValueTask<Result<DnsApplied>> Run(Call<DnsOpsIn> c) =>
        ProxyTouch.After(c, await dns.ApplyAsync(c.In.Id, c.In.Ops!, c.In.Expect, c.In.Confirm, "change", null, c.UserId, c.Caller.Name, c.Ct));
}

[Tool]
public sealed class ReadDnsHistory(DnsService dns) : Service<DnsHistoryQuery, Page<DnsChangeView>>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.read", Area.Admin);
    protected override async ValueTask<Result<Page<DnsChangeView>>> Run(Call<DnsHistoryQuery> c) => await dns.HistoryAsync(c.In.Domain, PageRequest.From(c.In.Limit, c.In.Cursor), c.Ct);
}

[NoTool("calls the DNS provider with its keys")]
public sealed class PreviewDnsUndo(DnsService dns) : Service<ById, DnsPreview>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);
    protected override async ValueTask<Result<DnsPreview>> Run(Call<ById> c) => await dns.UndoPreviewAsync(c.In.Id, c.Ct);
}

[NoTool("changes DNS records at the provider; a person decides")]
public sealed class UndoDnsChange(DnsService dns) : Service<DnsOpsIn, DnsApplied>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<DnsApplied>> Run(Call<DnsOpsIn> c) => ProxyTouch.After(c, await dns.UndoAsync(c.In.Id, c.In.Expect, c.In.Confirm, c.UserId, c.Caller.Name, c.Ct));
}

// ---------- DDNS

public sealed record DdnsJobList(IReadOnlyList<DdnsJob> Items);

[ServiceEndpoint("GET", "/api/ddns-jobs")]
[Tool]
public sealed class ReadDdnsJobs(DdnsRunner runner) : Service<None, DdnsJobList>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.read");
    protected override async ValueTask<Result<DdnsJobList>> Run(Call<None> c) => new DdnsJobList(await runner.JobsAsync(c.Ct));
}

/// <summary>Asks the address finder and the provider about the first run (outside).</summary>
[NoTool("calls the DNS provider and outside address services")]
public sealed class PreviewDdnsJob(DdnsRunner runner) : Service<DdnsJobBody, DdnsRunner.FirstLook>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);
    protected override Error? Validate(DdnsJobBody b) => b.DomainId is null ? Error.Invalid("ddns.not_under_domain", "Choose a domain.") : null;
    protected override async ValueTask<Result<DdnsRunner.FirstLook>> Run(Call<DdnsJobBody> c) =>
        await runner.PreviewAsync(c.In.DomainId!.Value, (c.In.Name ?? "").Trim().ToLowerInvariant(), c.In.RecordType ?? "", c.In.KeepOnMyAddress ?? false, c.Ct);
}

/// <summary>A job is made only after a preview of its first run was confirmed.</summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class CreateDdnsJob(DdnsRunner runner) : Service<DdnsJobBody, DdnsJob>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);
    protected override Error? Validate(DdnsJobBody b) =>
        b.Confirm != true ? Error.Invalid("ddns.confirm_required", "Look at the first run and confirm it.") : b.DomainId is null ? Error.Invalid("ddns.not_under_domain", "Choose a domain.") : null;
    protected override async ValueTask<Result<DdnsJob>> Run(Call<DdnsJobBody> c) =>
        await runner.CreateAsync(c.In.DomainId!.Value, c.In.Name ?? "", c.In.RecordType ?? "", c.In.IntervalSeconds ?? 300, c.In.KeepOnMyAddress ?? false, c.Ct);
}

/// <summary>
/// Changes only what is sent (a missing field stays as it is): how often, whether the job is on, whether it keeps the name on this address. Switching "keep on my address" on lets the job overwrite a value somebody else set, so it needs the first-run look again (the
/// confirmation). A write in a transaction of its own since the DDNS pages (the runner is woken after the commit, see CaddyHost: it looks for the next due job again).
/// </summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class UpdateDdnsJob(TimeProvider clock) : Service<DdnsJobBody, DdnsJob>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin);
    protected override Error? Validate(DdnsJobBody b) => b.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<DdnsJob>> Run(Call<DdnsJobBody> c)
    {
        var b = c.In;
        var held = await c.Tx.QueryAsync($"select {DnsStagedRows.JobColumns} from ddns_jobs j join domains d on d.id = j.domain_id where j.id = $1", DnsStagedRows.Job, c.Ct, b.Id!.Value);
        if (held.Count == 0) return Error.NotFound();
        var job = held[0];
        var interval = b.IntervalSeconds ?? job.IntervalSeconds; var enabled = b.Enabled ?? job.Enabled; var keep = b.KeepOnMyAddress ?? job.KeepOnMyAddress;
        if (interval is < 60 or > 86400) return Error.Invalid("invalid", "The input is not valid.") with { Fields = new Dictionary<string, string> { ["intervalSeconds"] = Validator.OutOfRange } };
        if (keep && !job.KeepOnMyAddress && b.Confirm != true) return Error.Invalid("ddns.confirm_required", "Look at what the job would do and confirm it.");
        await c.Tx.ExecAsync("update ddns_jobs set interval_seconds = $2, enabled = $3, keep_on_my_address = $4, next_run_at = least(next_run_at, $5) where id = $1", c.Ct, job.Id, interval, enabled, keep, clock.GetUtcNow());
        return job with { IntervalSeconds = interval, Enabled = enabled, KeepOnMyAddress = keep };
    }
}

[NoTool("deletes; a person decides")]
public sealed class DeleteDdnsJob : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await c.Tx.ExecAsync("delete from ddns_jobs where id = $1", c.Ct, c.In.Id) == 1 ? default(None) : Error.NotFound();
}

/// <summary>The owner looked at a job that stopped (flapping, changed elsewhere, a refused login) and wants it to go on: it forgets its trouble and runs at once.</summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class ResumeDdnsJob(TimeProvider clock) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<ById> c) =>
        await c.Tx.ExecAsync("update ddns_jobs set state = 'new', state_detail = null, consecutive_errors = 0, change_times = '{}', last_seen_value = null, last_seen_at = null, next_run_at = $2 where id = $1", c.Ct, c.In.Id, clock.GetUtcNow()) == 1 ? default(None) : Error.NotFound();
}
