using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Caddy.Proxy;
using Caddy.Shield;

namespace Caddy.Services;

// The services of the apply pages: what an apply would do (from the data alone), what only the proxy can say (a part of the page asks it after the page), and the apply itself (a call to the proxy, behind a post). The 0.x services
// PreviewApply, Apply, PreviewBackTo and ApplyBackTo (ProxyServices.cs) stay for the JSON addresses of scripts.

/// <summary>
/// What an apply (or "back to this one") would change: the data against the live revision, in words, with the warnings and the digest the apply is given back. It builds the document, so a wrong entry is found here with every wrong field,
/// but it asks the proxy nothing: a page that shows it needs no call outside.
/// </summary>
[NoTool("part of the apply flow that reaches the live proxy")]
public sealed class PlanApply(ShieldService shield, SettingRules rules) : Service<PlanIn, ApplyPlan>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyPlan>> Run(Call<PlanIn> c)
    {
        var read = await ApplyReads.RunAsync(c.Sql, shield, rules, c.In.Back, c.Ct);
        return read.Ok ? ApplyLogic.Plan(read.Value.Wanted, read.Value.Settings, read.Value.Before) : read.Error!;
    }
}

/// <summary>What an apply page needs, in ONE trip over the request's connection (PERF-02): the saved state (or the data of the revision to go back to), the settings with the shield, the data of the live revision and the live state.</summary>
internal sealed record ApplyRead(Snapshot Wanted, ProxySettings Settings, Snapshot? Before, LiveState Live);

internal static class ApplyReads
{
    public static async Task<Result<ApplyRead>> RunAsync(SqlScope sql, ShieldService shield, SettingRules rules, Guid? back, CancellationToken ct)
    {
        var batch = sql.Batch();
        var providers = batch.Add("select id, kind, label, customer_number, endpoint, length(secret_box) > 0 from dns_providers order by label",
            r => new ProviderData(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)));
        var domains = batch.Add($"select {ProxyStore.DomainColumns} from domains order by name", ProxyStore.ReadDomain);
        var routes = batch.Add($"select {ProxyStore.RouteColumns} from routes where not removal_asked and (made_by is null or exists (select 1 from app_grants g where g.id = routes.made_by and g.enabled)) order by domain_id, label, path_prefix, position, id", ProxyStore.ReadRoute);
        var live = batch.Add("select p.live_revision_id, p.live_digest, coalesce(r.kind = 'adopt', false), case when r.kind = 'adopt' then null else r.data::text end from proxy_state p left join revisions r on r.id = p.live_revision_id where p.id = 1",
            r => (Id: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Digest: r.TextOrNull(1), Adopt: r.GetBoolean(2), Data: r.TextOrNull(3)));
        var old = back is { } b ? batch.Add("select data::text from revisions where id = $1", r => r.GetString(0), b) : null;
        var off = back is not null ? batch.Add("select id from app_grants where not enabled", r => r.GetGuid(0)) : null;
        var reads = shield.AddReads(batch);
        await batch.RunAsync(ct);

        var state = live.Items.Count > 0 ? new LiveState(live.Items[0].Id, live.Items[0].Digest, live.Items[0].Adopt) : new LiveState(null, null);
        var before = live.Items.Count > 0 && live.Items[0].Data is { } json && live.Items[0].Id is not null ? System.Text.Json.JsonSerializer.Deserialize<Snapshot>(json, Changes.Json) : null;
        var stored = reads.Stored(rules);
        var settings = ProxySettingRules.Read(stored) with { Shield = await shield.BuildAsync(ShieldService.ChoiceFrom(stored), reads, ct) };
        var now = new Snapshot(providers.Items, domains.Items, routes.Items);
        if (old is null) return new ApplyRead(now, settings, before, state);

        // "back to this one": the data of that revision, with the providers as they are now and only when every provider it names still exists
        if (old.Items.Count == 0 || System.Text.Json.JsonSerializer.Deserialize<Snapshot>(old.Items[0], Changes.Json) is not { } data) return Error.NotFound();
        if (data.Domains.Any(d => d.DnsProviderId is { } p && now.Providers.All(x => x.Id != p))) return Error.Conflict("back_to.provider_missing", "A DNS provider of that revision no longer exists.");
        var disabled = off!.Items.ToHashSet();
        var restorable = data.Routes.Where(r => r.MadeBy is not { } g || !disabled.Contains(g)).Select(r => r with { MadeBy = null }).ToList();
        return new ApplyRead(new Snapshot(now.Providers, data.Domains, restorable), settings, before, state);
    }
}

/// <summary>What only the proxy says about an apply (one read of its live configuration): the part of the apply page that arrives after the page, because the proxy answers as slowly as it does.</summary>
[NoTool("the progress of an apply for the page that started it")]
public sealed class ReadApplyLive(IProxyGateway gateway, ShieldService shield, SettingRules rules) : Service<PlanIn, ApplyLive>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyLive>> Run(Call<PlanIn> c)
    {
        var read = await ApplyReads.RunAsync(c.Sql, shield, rules, c.In.Back, c.Ct);
        if (!read.Ok) return read.Error!;
        await c.Sql.ReleaseAsync();                    // the proxy answers as slowly as it does: the connection goes back to the pool first
        return await ApplyLogic.LiveAsync(read.Value.Wanted, read.Value.Settings, read.Value.Live, gateway, c.Ct);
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
