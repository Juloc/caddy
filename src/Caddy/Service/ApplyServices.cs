using Base.Core;
using Base.Service;
using Caddy.Proxy;

namespace Caddy.Services;

// The services of the apply pages: what an apply would do (from the data alone), what only the proxy can say (a part of the page asks it after the page), and the apply itself (a call to the proxy, behind a post). The 0.x services
// PreviewApply, Apply, PreviewBackTo and ApplyBackTo (ProxyServices.cs) stay for the JSON addresses of scripts.

/// <summary>
/// What an apply (or "back to this one") would change: the data against the live revision, in words, with the warnings and the digest the apply is given back. It builds the document, so a wrong entry is found here with every wrong field,
/// but it asks the proxy nothing: a page that shows it needs no call outside.
/// </summary>
[NoTool("part of the apply flow that reaches the live proxy")]
public sealed class PlanApply(ProxyStore store, RevisionStore revisions, IProxySettingsSource settings) : Service<PlanIn, ApplyPlan>
{
    // stopgap: belongs in base (CODE-07) / Logic over a Tx: the stores and the settings read on their own connections (the apply uses the same), so this is Execute.
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyPlan>> Run(Call<PlanIn> c)
    {
        var data = c.In.Back is { } back ? await ApplyLogic.BackToData(back, revisions, store, c.Ct) : await store.SnapshotAsync(c.Ct);
        return data.Ok ? await ApplyLogic.PlanAsync(data.Value, revisions, settings, c.Ct) : data.Error!;
    }
}

/// <summary>What only the proxy says about an apply (one read of its live configuration): the part of the apply page that arrives after the page, because the proxy answers as slowly as it does.</summary>
[NoTool("the progress of an apply for the page that started it")]
public sealed class ReadApplyLive(ProxyStore store, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settings) : Service<PlanIn, ApplyLive>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyLive>> Run(Call<PlanIn> c)
    {
        var data = c.In.Back is { } back ? await ApplyLogic.BackToData(back, revisions, store, c.Ct) : await store.SnapshotAsync(c.Ct);
        return data.Ok ? await ApplyLogic.LiveAsync(data.Value, revisions, gateway, settings, c.Ct) : data.Error!;
    }
}

/// <summary>
/// The apply a page asks for: the steps of the engine (lock, read, build, record, load, check, seal, and the rollback) behind a post. It waits only as long as a request should; an apply that takes longer goes on by itself and the answer names its revision
/// (<see cref="ApplyRunner"/>). The person must have seen the plan (<c>Expect</c> is the digest of it): the engine refuses a state that changed since.
/// </summary>
[NoTool("applies the setup to the live proxy; a person decides")]
public sealed class StartApply(ApplyRunner runner) : Service<StartApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous };

    protected override Error? Validate(StartApplyIn input) => string.IsNullOrEmpty(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : null;

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<StartApplyIn> c) => await runner.StartAsync(c.UserId, c.Caller.Name, c.In, c.Ct);
}
