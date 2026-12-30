using Base.Core;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Services;

// DNS records of a domain and the DDNS jobs (section 9). Everything needs the administrator, except the list of DDNS jobs (a read of the installation's data). stopgap: Op.Execute over the stores that own their connections, see ProxyServices.cs.
// A read of the records is a login at the provider: it is slow and must not hold the request's connection.

/// <summary>The records of a domain, read live at its provider (the address of 0.x: the domain is in the path).</summary>
[ServiceEndpoint("GET", "/api/dns/{id}/records")]
[Tool]
public sealed class ReadDnsRecords(DnsService dns) : Service<ById, RecordsResult>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);
    protected override async ValueTask<Result<RecordsResult>> Run(Call<ById> c) => await dns.RecordsAsync(c.In.Id, c.Ct);
}

[ServiceEndpoint("POST", "/api/dns/{id}/preview")]
[Tool]
public sealed class PreviewDnsChange(DnsService dns) : Service<DnsOpsIn, DnsPreview>
{
    public override ServiceInfo Info => new(Op.Read, "dns.write", Area.Admin);
    protected override Error? Validate(DnsOpsIn input) => input.Ops is { Count: > 0 } ? null : Error.Invalid("dns.no_changes", "There is nothing to change.");
    protected override async ValueTask<Result<DnsPreview>> Run(Call<DnsOpsIn> c) => await dns.PreviewAsync(c.In.Id, c.In.Ops!, c.Ct);
}

[ServiceEndpoint("POST", "/api/dns/{id}/apply")]
[Tool]
public sealed class ApplyDnsChange(DnsService dns, IProxySettingsSource settings) : Service<DnsOpsIn, DnsApplied>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true, Preview = typeof(PreviewDnsChange) };
    protected override Error? Validate(DnsOpsIn input) => input.Ops is { Count: > 0 } ? null : Error.Invalid("dns.no_changes", "There is nothing to change.");
    protected override async ValueTask<Result<DnsApplied>> Run(Call<DnsOpsIn> c)
    {
        // a tool never changes a record of a locked host (LockedDns); the owner's page is not refused
        if (await dns.DomainNameAsync(c.In.Id, c.Ct) is { } domain && await LockedDns.RefusedAsync(settings, c.Caller, domain, c.In.Ops!.SelectMany(o => new[] { o.Before?.Name, o.After?.Name }), c.Ct) is { } locked) return locked;
        return ProxyTouch.After(c, await dns.ApplyAsync(c.In.Id, c.In.Ops!, c.In.Expect, c.In.Confirm, "change", null, c.UserId, c.Caller.Name, c.Ct));
    }
}

[Tool]
public sealed class PreviewDnsUndo(DnsService dns) : Service<ById, DnsPreview>
{
    public override ServiceInfo Info => new(Op.Read, "dns.write", Area.Admin);
    protected override async ValueTask<Result<DnsPreview>> Run(Call<ById> c) => await dns.UndoPreviewAsync(c.In.Id, c.Ct);
}

[Tool]
public sealed class UndoDnsChange(DnsService dns, IProxySettingsSource settings) : Service<DnsOpsIn, DnsApplied>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true, Preview = typeof(PreviewUndoDnsChange) };
    protected override async ValueTask<Result<DnsApplied>> Run(Call<DnsOpsIn> c)
    {
        if (await dns.ChangeNamesAsync(c.In.Id, c.Ct) is { } touched && await LockedDns.RefusedAsync(settings, c.Caller, touched.Domain, touched.Names, c.Ct) is { } locked) return locked;
        return ProxyTouch.After(c, await dns.UndoAsync(c.In.Id, c.In.Expect, c.In.Confirm, c.UserId, c.Caller.Name, c.Ct));
    }
}

/// <summary>What the owner is shown with the approval of undo_dns_change: the same as preview_dns_undo, with the input of undo_dns_change (a preview takes the input of the service it previews).</summary>
[NoTool("shown to the owner with the approval of undo_dns_change; preview_dns_undo is the tool")]
public sealed class PreviewUndoDnsChange(DnsService dns) : Service<DnsOpsIn, DnsPreview>
{
    public override ServiceInfo Info => new(Op.Read, "dns.write", Area.Admin);
    protected override async ValueTask<Result<DnsPreview>> Run(Call<DnsOpsIn> c) => await dns.UndoPreviewAsync(c.In.Id, c.Ct);
}

// ---------- DDNS

public sealed record DdnsJobList(IReadOnlyList<DdnsJob> Items);

[ServiceEndpoint("GET", "/api/ddns-jobs")]
[Tool]
public sealed class ReadDdnsJobs(DdnsRunner runner) : Service<None, DdnsJobList>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read");
    protected override async ValueTask<Result<DdnsJobList>> Run(Call<None> c) => new DdnsJobList(await runner.JobsAsync(c.Ct));
}

/// <summary>Asks the address finder and the provider about the first run (outside).</summary>
[Tool]
public sealed class PreviewDdnsJob(DdnsRunner runner) : Service<DdnsJobBody, DdnsRunner.FirstLook>
{
    public override ServiceInfo Info => new(Op.Read, "dns.write", Area.Admin);
    protected override Error? Validate(DdnsJobBody b) => b.DomainId is null ? Error.Invalid("ddns.not_under_domain", "Choose a domain.") : null;
    protected override async ValueTask<Result<DdnsRunner.FirstLook>> Run(Call<DdnsJobBody> c) =>
        await runner.PreviewAsync(c.In.DomainId!.Value, (c.In.Name ?? "").Trim().ToLowerInvariant(), c.In.RecordType ?? "", c.In.KeepOnMyAddress ?? false, c.Ct);
}

/// <summary>A job is made only after a preview of its first run was confirmed.</summary>
[Tool]
public sealed class CreateDdnsJob(DdnsRunner runner, DnsService dns, IProxySettingsSource settings) : Service<DdnsJobBody, DdnsJob>
{
    // dangerous: it takes a DNS record under its care and may overwrite it; the Confirm of the input is never the confirmation (the owner's approval of the call is)
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(DdnsJobBody b) =>
        b.Confirm != true ? Error.Invalid("ddns.confirm_required", "Look at the first run and confirm it.") : b.DomainId is null ? Error.Invalid("ddns.not_under_domain", "Choose a domain.") : null;
    protected override async ValueTask<Result<DdnsJob>> Run(Call<DdnsJobBody> c)
    {
        if (await dns.DomainNameAsync(c.In.DomainId!.Value, c.Ct) is { } domain && await LockedDns.RefusedAsync(settings, c.Caller, domain, [c.In.Name], c.Ct) is { } locked) return locked;
        return await runner.CreateAsync(c.In.DomainId!.Value, c.In.Name ?? "", c.In.RecordType ?? "", c.In.IntervalSeconds ?? 300, c.In.KeepOnMyAddress ?? false, c.Ct);
    }
}

/// <summary>
/// Changes only what is sent (a missing field stays as it is): how often, whether the job is on, whether it keeps the name on this address. Switching "keep on my address" on lets the job overwrite a value somebody else set, so it needs the first-run look again (the
/// confirmation). A write in a transaction of its own since the DDNS pages (the runner is woken after the commit, see CaddyHost: it looks for the next due job again).
/// </summary>
[Tool]
public sealed class UpdateDdnsJob(TimeProvider clock, IProxySettingsSource settings) : Service<DdnsJobBody, DdnsJob>
{
    // dangerous: it changes how a DNS record is kept; the Confirm of the input is never the confirmation (the owner's approval of the call is)
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(DdnsJobBody b) => b.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<DdnsJob>> Run(Call<DdnsJobBody> c)
    {
        var b = c.In;
        var held = await c.Tx.QueryAsync($"select {DdnsStore.Columns} from ddns_jobs j join domains d on d.id = j.domain_id where j.id = $1", DdnsStore.Read, c.Ct, b.Id!.Value);
        if (held.Count == 0) return Error.NotFound();
        var job = held[0];
        if (await LockedDns.RefusedAsync(settings, c.Caller, job.DomainName, [job.Name], c.Ct) is { } locked) return locked;
        var interval = b.IntervalSeconds ?? job.IntervalSeconds; var enabled = b.Enabled ?? job.Enabled; var keep = b.KeepOnMyAddress ?? job.KeepOnMyAddress;
        if (interval is < 60 or > 86400) return Error.Invalid("invalid", "The input is not valid.") with { Fields = new Dictionary<string, string> { ["intervalSeconds"] = Validator.OutOfRange } };
        if (keep && !job.KeepOnMyAddress && b.Confirm != true) return Error.Invalid("ddns.confirm_required", "Look at what the job would do and confirm it.");
        await c.Tx.ExecAsync("update ddns_jobs set interval_seconds = $2, enabled = $3, keep_on_my_address = $4, next_run_at = least(next_run_at, $5) where id = $1", c.Ct, job.Id, interval, enabled, keep, clock.GetUtcNow());
        return job with { IntervalSeconds = interval, Enabled = enabled, KeepOnMyAddress = keep };
    }
}

[Tool]
public sealed class DeleteDdnsJob : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };
    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await c.Tx.ExecAsync("delete from ddns_jobs where id = $1", c.Ct, c.In.Id) == 1 ? default(None) : Error.NotFound();
}

/// <summary>The owner looked at a job that stopped (flapping, changed elsewhere, a refused login) and wants it to go on: it forgets its trouble and runs at once.</summary>
[Tool]
public sealed class ResumeDdnsJob(TimeProvider clock, IProxySettingsSource settings) : Service<ById, None>
{
    // dangerous: the job runs at once and writes the record
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };
    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var held = await c.Tx.QueryAsync("select d.name, j.name from ddns_jobs j join domains d on d.id = j.domain_id where j.id = $1", r => (Domain: r.GetString(0), Name: r.GetString(1)), c.Ct, c.In.Id);
        if (held.Count == 1 && await LockedDns.RefusedAsync(settings, c.Caller, held[0].Domain, [held[0].Name], c.Ct) is { } locked) return locked;
        return await Reset(c);
    }

    private async ValueTask<Result<None>> Reset(Call<ById> c) =>
        await c.Tx.ExecAsync("update ddns_jobs set state = 'new', state_detail = null, consecutive_errors = 0, change_times = '{}', last_seen_value = null, last_seen_at = null, next_run_at = $2 where id = $1", c.Ct, c.In.Id, clock.GetUtcNow()) == 1 ? default(None) : Error.NotFound();
}
