using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Caddy.Proxy;
using Caddy.Shield;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The services of the apply pages: what an apply would do (from the data alone), what only the proxy can say (a part of the page asks it after the page), and the apply itself (a call to the proxy, behind a post). The 0.x services
// PreviewApply, Apply, PreviewBackTo and ApplyBackTo (ProxyServices.cs) stay for the JSON addresses of scripts.

/// <summary>
/// What an apply (or "back to this one") would change: the data against the live revision, in words, with the warnings and the digest the apply is given back. It builds the document, so a wrong entry is found here with every wrong field,
/// but it asks the proxy nothing: a page that shows it needs no call outside.
/// </summary>
[NoTool("part of the apply page; preview_staged covers the preview for a tool")]
public sealed class PlanApply(ShieldService shield, SettingRules rules, DockerGateways gateways, TargetReaches reaches) : Service<PlanIn, ApplyPlan>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyPlan>> Run(Call<PlanIn> c)
    {
        var read = await ApplyReads.RunAsync(c.Sql, shield, rules, gateways, reaches, c.In.Back, c.Ct);
        if (!read.Ok) return read.Error!;
        var plan = ApplyLogic.Plan(read.Value.Wanted, read.Value.Settings, read.Value.Before);
        if (!plan.Ok) return plan.Error!;
        // who made each change and which app made a route: what the window says beside a line
        var batch = c.Sql.Batch();
        var by = batch.Add("select route_id, actor, tool from pending_by order by at", r => (Id: r.GetGuid(0), Who: new Author(r.GetString(1), r.GetBoolean(2))));
        var apps = batch.Add("select id, label from app_grants", r => (Id: r.GetGuid(0), Label: r.GetString(1)));
        await batch.RunAsync(c.Ct);
        var rows = PendingRows.Of(read.Value.Before, read.Value.Wanted, plan.Value.Changes, by.Items.ToLookup(x => x.Id, x => x.Who), apps.Items.ToDictionary(x => x.Id, x => x.Label), plan.Value.Opened);
        return plan.Value with { Rows = rows };
    }
}

/// <summary>One waiting change of a route goes (<c>Id</c> null: every one): the route is again what the proxy runs. A change of a domain or a provider stays, and so does one of a route an app made.</summary>
public sealed record DropIn(Guid? Id = null);

/// <summary>
/// "Verwerfen" in the apply window. Under the apply lock. A new route goes to the bin, a removed one comes back under its own number, a changed or switched one gets the live data again; the choices of who reaches an address stay
/// (an address put behind the sign-in never comes back open, <see cref="ProxyStore.BackTo"/>). The running proxy is not touched.
/// </summary>
[NoTool("a person's decision in the page; a tool has discard_staged, which never drops a change made in the page")]
public sealed class DropPending(RevisionStore revisions, ProxyStore store, IApplyLock applyLock) : Service<DropIn, Changed>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<Changed>> Run(Call<DropIn> c)
    {
        await using var held = await applyLock.TryAcquireAsync(c.Ct);
        if (held is null) return Error.Conflict("apply.busy", "Another apply is running.");
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } rev || live.Adopt) return Error.Conflict("apply.locked_unknown", "The live revision is not known.");
        var back = await ApplyLogic.BackToData(rev, revisions, store, c.Ct);
        if (!back.Ok) return back.Error!;
        var now = await store.SnapshotAsync(c.Ct);
        var changes = Changes.Compute(back.Value, now).Where(x => x.Code.StartsWith("route.", StringComparison.Ordinal) && x.Id is { } id && (c.In.Id is null || c.In.Id == id)).ToList();
        var old = back.Value.Routes.ToDictionary(r => r.Id);
        var saved = now.Routes.ToDictionary(r => r.Id);
        // who made a route is read from the live revision as it was recorded (the way back strips it: an app's route would come back as the owner's own) and from the rows, also those a removal is asked for
        var apps = (await revisions.DataAsync(rev, c.Ct))?.Routes.Where(r => r.MadeBy is not null).Select(r => r.Id).ToHashSet() ?? [];
        apps.UnionWith(await c.Tx.QueryAsync("select id from routes where made_by is not null", r => r.GetGuid(0), c.Ct));
        var done = 0;
        // the new ones go first and the removed ones come back last, so an address that is free again is free when it is taken
        foreach (var change in changes.OrderBy(x => x.Code == "route.added" ? 0 : x.Code == "route.removed" ? 2 : 1))
        {
            var id = change.Id!.Value;
            var was = old.GetValueOrDefault(id);
            var will = saved.GetValueOrDefault(id);
            if (apps.Contains(id)) continue;
            Result<RouteData>? put = null;
            if (was is null) await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { id }, Guid.NewGuid());
            else if (will is null) put = await CreateRoute.Insert(c.Tx, was, c.Ct, id);
            else
            {
                var update = await UpdateRoute.Save(c.Tx, was, c.Ct);
                if (!update.Ok) return update.Error!;
            }
            if (put is { Ok: false }) return put.Value.Error!;
            await c.Tx.ExecAsync("delete from pending_by where route_id = $1", c.Ct, id);
            await c.Tx.ExecAsync("delete from tool_staged where route_id = $1", c.Ct, id.ToString());
            done++;
        }
        return done == 0 ? Error.NotFound() : new Changed(done);
    }
}

/// <summary>What an apply page needs, in ONE trip over the request's connection (PERF-02): the saved state (or the data of the revision to go back to), the settings with the shield, the data of the live revision and the live state.</summary>
internal sealed record ApplyRead(Snapshot Wanted, ProxySettings Settings, Snapshot? Before, LiveState Live);

internal static class ApplyReads
{
    public static async Task<Result<ApplyRead>> RunAsync(SqlScope sql, ShieldService shield, SettingRules rules, DockerGateways gateways, TargetReaches reaches, Guid? back, CancellationToken ct)
    {
        var batch = sql.Batch();
        var providers = batch.Add(ProxyStore.ProvidersSql, ProxyStore.ReadProviderData);
        var domains = batch.Add(ProxyStore.DomainsSql, ProxyStore.ReadDomain);
        var routes = batch.Add(ProxyStore.WantedRoutesSql, ProxyStore.ReadRoute);
        var live = batch.Add("select p.live_revision_id, p.live_digest, coalesce(r.kind = 'adopt', false), case when r.kind = 'adopt' then null else r.data::text end from proxy_state p left join revisions r on r.id = p.live_revision_id where p.id = 1",
            r => (Id: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Digest: r.TextOrNull(1), Adopt: r.GetBoolean(2), Data: r.TextOrNull(3)));
        var old = back is { } b ? batch.Add("select data::text from revisions where id = $1", r => r.GetString(0), b) : null;
        var off = back is not null ? batch.Add("select id from app_grants where not enabled", r => r.GetGuid(0)) : null;
        var signIn = back is not null ? batch.Add(ProxyStore.SignInChoicesSql, ProxyStore.ReadSignInChoice) : null;
        var fixedKeys = batch.Add("select key from fixed_addresses", r => r.GetString(0));   // the owner's own addresses: the same settings the apply builds from (ProxySettingsSource.Complete)
        var reads = shield.AddReads(batch);
        await batch.RunAsync(ct);

        var state = live.Items.Count > 0 ? new LiveState(live.Items[0].Id, live.Items[0].Digest, live.Items[0].Adopt) : new LiveState(null, null);
        var before = live.Items.Count > 0 && live.Items[0].Data is { } json && live.Items[0].Id is not null ? System.Text.Json.JsonSerializer.Deserialize<Snapshot>(json, Changes.Json) : null;
        var stored = reads.Stored(rules);
        var settings = ProxySettingsSource.Complete(ProxySettingRules.Read(stored), fixedKeys.Items, gateways) with { Shield = await shield.BuildAsync(ShieldService.ChoiceFrom(stored), reads, ct) };
        var now = new Snapshot(providers.Items, domains.Items, routes.Items);
        async Task<ApplyRead> Read(Snapshot saved) =>   // with the app's other names among these routes' targets, as the apply finds them
            new(saved, ProxySettingsSource.Aliased(settings, await reaches.AppAliasesAsync(saved.Routes.SelectMany(ConfigBuilder.Targets), settings.AppUpstream, ct)), before, state);
        if (old is null) return await Read(now);

        // "back to this one": the same rule as the apply itself (ProxyStore.BackTo)
        if (old.Items.Count == 0 || System.Text.Json.JsonSerializer.Deserialize<Snapshot>(old.Items[0], Changes.Json) is not { } data) return Error.NotFound();
        var wanted = ProxyStore.BackTo(now, data, off!.Items.ToHashSet(), signIn!.Items.ToHashSet());
        if (!wanted.Ok) return wanted.Error!;
        return await Read(wanted.Value);
    }
}

/// <summary>What only the proxy says about an apply (one read of its live configuration): the part of the apply page that arrives after the page, because the proxy answers as slowly as it does.</summary>
[NoTool("the progress of an apply for the page that started it")]
public sealed class ReadApplyLive(IProxyGateway gateway, ShieldService shield, SettingRules rules, DockerGateways gateways, TargetReaches reaches) : Service<PlanIn, ApplyLive>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyLive>> Run(Call<PlanIn> c)
    {
        var read = await ApplyReads.RunAsync(c.Sql, shield, rules, gateways, reaches, c.In.Back, c.Ct);
        if (!read.Ok) return read.Error!;
        await c.Sql.ReleaseAsync();                    // the proxy answers as slowly as it does: the connection goes back to the pool first
        return await ApplyLogic.LiveAsync(read.Value.Wanted, read.Value.Settings, read.Value.Live, gateway, c.Ct);
    }
}

/// <summary>
/// The apply a page asks for: the steps of the engine (lock, read, build, record, load, check, seal, and the rollback) behind a post. It waits only as long as a request should; an apply that takes longer goes on by itself and the answer names its revision
/// (<see cref="ApplyRunner"/>). The person must have seen the plan (<c>Expect</c> is the digest of it): the engine refuses a state that changed since.
/// </summary>
[NoTool("covered by apply_staged and apply_staged_with_approval, which keep the guard of the locked hosts")]
public sealed class StartApply(ApplyRunner runner) : Service<StartApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous };

    protected override Error? Validate(StartApplyIn input) => string.IsNullOrEmpty(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : null;

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<StartApplyIn> c) => await runner.StartAsync(c.UserId, c.Caller.Name, c.In, c.Ct);
}
