using Base.Core;
using Base.Service;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The services of the domains, routes, the apply, the certificates and the history of applies: one class per endpoint of 0.x, with the same rule (a read needs a session, a change the administrator, SEC-03).
//
// stopgap: belongs in base (CODE-07) / Logic over a Tx: the stores below still open their own connections (they are singletons made for 0.x and also used by the background services), so these services are Op.Execute: the framework opens
// no connection and no transaction for them and the page budget does not see their statements. They move to Read and Write over c.Sql and c.Tx together with the page of their area (the providers already have, see ProviderServices.cs).

/// <summary>An Execute service that wrote through its own store says so after its commit (<c>c.Wrote()</c>): the write notifier tells the live view of the proxy to look again (CaddyHost).</summary>
internal static class ProxyTouch
{
    public static Result<T> After<T, TIn>(Call<TIn> c, Result<T> result) { if (result.Ok) c.Wrote(); return result; }
}

[NoTool("a second, plain list of what ReadDomainList already gives")]
public sealed class ReadDomains(ProxyStore store) : Service<PageIn, Page<DomainData>>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read");
    protected override async ValueTask<Result<Page<DomainData>>> Run(Call<PageIn> c) => await store.DomainsPageAsync(c.In.Request, c.Ct);
}

// CreateDomain, UpdateDomain and DeleteDomain moved to DomainServices.cs: they are real write services since the Domains pages (1.0 pilot, group A).

// ReadRoutes, ReadRoute, CreateRoute, UpdateRoute and DeleteRoute moved to RouteServices.cs: they are real read and write services since the pages of the routes (1.0 pilot, group B).

// ---------- status, apply, certificates, history

/// <summary>The status the dev scripts and the overview read: the live configuration (one call to the proxy), the record, what waits, certificates, DDNS.</summary>
[ServiceEndpoint("GET", "/api/proxy/status")]
[Tool(Main = true)]
public sealed class ReadProxyStatus(ProxyStatusService status) : Service<None, ProxyStatus>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read");
    protected override async ValueTask<Result<ProxyStatus>> Run(Call<None> c) => (await status.ComputeAsync(c.Ct)).Status;
}

/// <summary>A preview changes nothing, but it shows the whole live configuration: the administrator.</summary>
[ServiceEndpoint("POST", "/api/proxy/preview")]
[NoTool("part of the apply flow that reaches the live proxy")]
public sealed class PreviewApply(ProxyStore data, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settings) : Service<None, PreviewResult>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    protected override async ValueTask<Result<PreviewResult>> Run(Call<None> c) => await ApplyLogic.PreviewAsync(await data.SnapshotAsync(c.Ct), revisions, gateway, settings, c.Ct);
}

/// <summary>The apply: the steps of section 2 with the rollback; it answers with how it ended (the state is in the answer, not in an error).</summary>
[ServiceEndpoint("POST", "/api/proxy/apply")]
[NoTool("applies the setup to the live proxy; a person decides")]
public sealed class Apply(ApplyEngine engine, CertificateService certificates) : Service<ApplyIn, ApplyOutcome>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous };
    protected override Error? Validate(ApplyIn input) => (input.Reason ?? "").Trim().Length > 500 ? new Error(ErrorKind.Invalid, "invalid", "The input is not valid.", new Dictionary<string, string> { ["reason"] = Validator.TooLong }) : null;
    protected override async ValueTask<Result<ApplyOutcome>> Run(Call<ApplyIn> c) =>
        ProxyTouch.After(c, await engine.ApplyAsync(new ApplyRequest(c.UserId, c.Caller.Name, (c.In.Reason ?? "").Trim(), c.In.Expect, c.In.AcceptDrift ?? false, AfterSealed: AfterApply.Certificates(certificates)), c.Ct));
}

public sealed record CertificateList(IReadOnlyList<CertificateRow> Items);

[Tool(Main = true)]
public sealed class ReadCertificates(CertificateService certificates) : Service<None, CertificateList>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read");
    protected override async ValueTask<Result<CertificateList>> Run(Call<None> c) => new CertificateList(await certificates.ListAsync(c.Ct));
}

/// <summary>TLS handshakes to the proxy (outside), so Execute.</summary>
[NoTool("makes the proxy check its certificates now; a person decides")]
public sealed class CheckCertificates(CertificateService certificates) : Service<None, CertificateList>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    protected override async ValueTask<Result<CertificateList>> Run(Call<None> c)
    {
        await certificates.CheckAllAsync(c.Ct);
        return new CertificateList(await certificates.ListAsync(c.Ct));
    }
}

[ServiceEndpoint("GET", "/api/revisions")]
[Tool(Main = true)]
public sealed class ReadRevisions(RevisionStore revisions) : Service<PageIn, Page<Revision>>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read");
    protected override async ValueTask<Result<Page<Revision>>> Run(Call<PageIn> c) => await revisions.ListAsync(c.In.Request, c.Ct);
}

[ServiceEndpoint("GET", "/api/revisions/{id}")]
[Tool]
public sealed class ReadRevision(RevisionStore revisions) : Service<ById, RevisionView>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read");
    protected override async ValueTask<Result<RevisionView>> Run(Call<ById> c) =>
        await revisions.FindAsync(c.In.Id, c.Ct) is { } r ? new RevisionView(r, await revisions.StepsAsync(c.In.Id, c.Ct)) : Error.NotFound();
}

/// <summary>"Back to this one": the same preview as for any apply (a route that was open then is open again at once, so it is shown first).</summary>
[ServiceEndpoint("POST", "/api/revisions/{id}/preview")]
[NoTool("part of the apply flow that reaches the live proxy")]
public sealed class PreviewBackTo(ProxyStore store, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settings) : Service<ById, PreviewResult>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    protected override async ValueTask<Result<PreviewResult>> Run(Call<ById> c)
    {
        var data = await ApplyLogic.BackToData(c.In.Id, revisions, store, c.Ct);
        return data.Ok ? await ApplyLogic.PreviewAsync(data.Value, revisions, gateway, settings, c.Ct) : data.Error!;
    }
}

[ServiceEndpoint("POST", "/api/revisions/{id}/back-to")]
[NoTool("applies the setup to the live proxy; a person decides")]
public sealed class ApplyBackTo(RevisionStore revisions, ProxyStore store, ApplyEngine engine, CertificateService certificates) : Service<BackToIn, ApplyOutcome>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous };
    protected override Error? Validate(BackToIn input) => string.IsNullOrEmpty(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : null;
    protected override async ValueTask<Result<ApplyOutcome>> Run(Call<BackToIn> c)
    {
        var data = await ApplyLogic.BackToData(c.In.Id, revisions, store, c.Ct);
        if (!data.Ok) return data.Error!;
        var snapshot = data.Value;
        return ProxyTouch.After(c, await engine.ApplyAsync(new ApplyRequest(c.UserId, c.Caller.Name, (c.In.Reason ?? "").Trim(), c.In.Expect, c.In.AcceptDrift ?? false, false, snapshot, "back_to", c.In.Id,
            AfterSealed: AfterApply.Restored(revisions, snapshot, certificates)), c.Ct));
    }
}

/// <summary>Every certificate of every domain, from the stored checks (the checks open their own connections, so Execute like the other proxy reads), with the domain each belongs to and, where the proxy's log knows it, the last attempt.</summary>
[NoTool("the list of all certificates for its page; the domain's certificates are ReadDomainCerts")]
public sealed class ReadAllCertificates(CertificateService certificates, ProxyStore store, ICertificateEvents events) : Service<CertificatesIn, CertificateOverview>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read", Area.Admin);

    protected override async ValueTask<Result<CertificateOverview>> Run(Call<CertificatesIn> c)
    {
        const int PerPage = 25;
        var snapshot = await store.SnapshotAsync(c.Ct);
        var rows = await certificates.ListAsync(c.Ct, snapshot);
        var domains = snapshot.Domains.Select(d => d.Name).OrderByDescending(n => n.Length).ToList();
        string DomainOf(string subject)
        {
            var name = subject.StartsWith("*.", StringComparison.Ordinal) ? subject[2..] : subject;
            return domains.FirstOrDefault(d => name.Equals(d, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)) ?? "";
        }
        var names = snapshot.Domains.Select(d => d.Name).Order(StringComparer.Ordinal).ToList();
        var asked = (c.In.Domain ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var only = names.Where(n => asked.Contains(n, StringComparer.OrdinalIgnoreCase)).ToHashSet(StringComparer.Ordinal);        // a name that is none of the domains filters nothing
        var q = (c.In.Q ?? "").Trim();
        var kept = rows.Where(r => (only.Count == 0 || only.Contains(DomainOf(r.Subject))) && (q.Length == 0 || r.Subject.Contains(q, StringComparison.OrdinalIgnoreCase)));
        // by expiry: what has run out or runs out soon, then what is missing, then the rest by its days
        static int Urgency(CertificateRow r) => r.State switch { CertificateRules.Expired or CertificateRules.Critical or CertificateRules.Warning => 0, CertificateRules.Missing => 1, _ => 2 };
        var inOrder = c.In.Sort switch
        {
            "name" => kept.OrderBy(r => r.Subject.StartsWith("*.", StringComparison.Ordinal) ? r.Subject[2..] : r.Subject, StringComparer.Ordinal).ThenBy(r => r.Subject, StringComparer.Ordinal),
            "checked" => kept.OrderBy(r => r.CheckedAt ?? DateTimeOffset.MinValue).ThenBy(r => r.Subject, StringComparer.Ordinal),
            _ => kept.OrderBy(Urgency).ThenBy(r => r.DaysLeft ?? int.MaxValue).ThenBy(r => r.Subject, StringComparer.Ordinal),
        };
        var ordered = inOrder.ToList();
        if (c.In.Descending) ordered.Reverse();
        var from = int.TryParse(c.In.Cursor, out var n) && n > 0 ? Math.Min(n, ordered.Count) : 0;
        var page = ordered.Skip(from).Take(PerPage).ToList();
        var attempts = new Dictionary<string, CertificateAttempt>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in page) if (events.Last(r.Subject) is { } e) attempts[r.Subject] = CertificateAttempt.From(e);   // the proxy's own log (memory, no query)
        var lines = page.Select(r => new CertificateLine(r, DomainOf(r.Subject), attempts.TryGetValue(r.Subject, out var a) ? a : null)).ToList();
        return new CertificateOverview(lines, attempts.Count > 0, from + PerPage < ordered.Count ? from + PerPage : null, ordered.Count, names);
    }
}
