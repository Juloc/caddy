using System.Collections.Concurrent;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The route tools of the chief's AI (docs/ROUTE-TOOLS.md): stage a change (the draft only), look at it, apply it with the guard of the locked hosts and the watch. They are routine tools because the owner frees
// them for the chief's agent key (a dangerous tool can never be freed); what protects the server is not a question per call but the refusal below, the guard in the apply and its rollback. Their history line is the
// door's own (tool, result, the id of what they made); the revision they apply says the rest.

/// <summary>The one place that decides what a tool's apply writes into the history besides its revision: the host and the target of each change, never a secret (the owner's yes of 2026-12-03, a scoped exception to TOOL-05). The strict form is this one flag.</summary>
internal static class RouteToolHistory
{
    public static readonly bool IncludeNames = true;

    public static string Reason(IReadOnlyList<Change> changes, string what)
    {
        var text = $"tool: {what}, {changes.Count} change{(changes.Count == 1 ? "" : "s")}";
        if (IncludeNames) text += ": " + string.Join("; ", changes.Select(c => c.After is { Length: > 0 } to ? $"{c.Subject} -> {to}" : c.Subject));
        return text.Length <= 500 ? text : text[..500];
    }
}

/// <summary>What a route tool may say: only the three kinds that have no raw Caddy text.</summary>
public sealed record StageRouteIn(Guid? Id = null, string? Domain = null, string? Label = null, string? PathPrefix = null, string? Kind = null, string? UpstreamHost = null, int? UpstreamPort = null,
    bool? UpstreamTls = null, string? RedirectTarget = null, bool? RedirectPermanent = null, int? AnswerStatus = null, string? AnswerBody = null, bool? Enabled = null);

public sealed record StagedPreview(PreviewResult Preview, IReadOnlyList<string> LockedChanged, bool TooMany);

public sealed record ToolApplyIn(string Expect, string? Reason = null);

internal static class RouteToolRules
{
    public const int MaxChanges = 20;
    public static readonly string[] Kinds = [RouteKinds.Proxy, RouteKinds.Redirect, RouteKinds.Answer];

    public static Error? Refused(ProxySettings s, string host) =>
        LockedRoutes.IsLocked(s, host) ? Error.Conflict("route.locked", "This host is locked: only the owner changes it, in the page.") : null;

    public static async Task<DomainData?> DomainAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where id = $1", RouteInput.ReadDomain, ct, id)).FirstOrDefault();

    public static async Task<DomainData?> DomainByNameAsync(SqlTx tx, string name, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where name = $1", RouteInput.ReadDomain, ct, name.Trim().ToLowerInvariant())).FirstOrDefault();

    public static RouteRequest Request(StageRouteIn i, Guid? domainId, RouteData? held) => new(
        domainId ?? held?.DomainId, i.Label ?? held?.Label, i.PathPrefix ?? held?.PathPrefix, i.Kind ?? held?.Kind ?? RouteKinds.Proxy, held?.Position, i.Enabled ?? held?.Enabled, held?.CertSource,
        i.UpstreamHost ?? held?.UpstreamHost, i.UpstreamPort ?? held?.UpstreamPort, i.UpstreamTls ?? held?.UpstreamTls, held?.UpstreamTlsSkipVerify, held?.PreserveHost,
        i.RedirectTarget ?? held?.RedirectTarget, i.RedirectPermanent ?? held?.RedirectPermanent, null, i.AnswerStatus ?? held?.AnswerStatus, i.AnswerBody ?? held?.AnswerBody, held?.Note,
        held?.Protected, held?.Id);
}

[Tool]
public sealed class StageRouteCreate(IProxySettingsSource settings) : Service<StageRouteIn, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<RouteData>> Run(Call<StageRouteIn> c)
    {
        var i = c.In;
        if (i.Kind is not null && !RouteToolRules.Kinds.Contains(i.Kind)) return Error.Invalid("route.kind_not_for_tools", "A tool makes proxy, redirect and answer routes only.");
        if (string.IsNullOrWhiteSpace(i.Domain)) return Error.Invalid("invalid", "The domain is missing.");
        var domain = await RouteToolRules.DomainByNameAsync(c.Tx, i.Domain, c.Ct);
        if (domain is null) return Error.NotFound();
        var (route, error) = RouteInput.Build(Guid.Empty, RouteToolRules.Request(i, domain.Id, null), domain, null);
        if (error is not null) return error;
        if (RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, route!)) is { } locked) return locked;
        return await CreateRoute.Insert(c.Tx, route!, c.Ct);
    }
}

[Tool]
public sealed class StageRouteUpdate(IProxySettingsSource settings) : Service<StageRouteIn, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);
    protected override Error? Validate(StageRouteIn input) => input.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<RouteData>> Run(Call<StageRouteIn> c)
    {
        var i = c.In;
        if (i.Kind is not null && !RouteToolRules.Kinds.Contains(i.Kind)) return Error.Invalid("route.kind_not_for_tools", "A tool makes proxy, redirect and answer routes only.");
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, i.Id!.Value)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is not null) return Error.Conflict("route.made_by_app", "A route made by an app belongs to the app.");
        if (held.Kind == RouteKinds.Custom) return Error.Conflict("route.kind_not_for_tools", "A custom route is changed in the page.");
        var s = await settings.ReadAsync(c.Ct);
        var oldDomain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (oldDomain is not null && RouteToolRules.Refused(s, ProxyValidator.HostOf(oldDomain, held)) is { } was) return was;
        var domain = i.Domain is { Length: > 0 } name ? await RouteToolRules.DomainByNameAsync(c.Tx, name, c.Ct) : oldDomain;
        if (domain is null) return Error.NotFound();
        var (route, error) = RouteInput.Build(held.Id, RouteToolRules.Request(i, domain.Id, held), domain, null);
        if (error is not null) return error;
        if (RouteToolRules.Refused(s, ProxyValidator.HostOf(domain, route!)) is { } will) return will;
        var saved = await UpdateRoute.Save(c.Tx, route!, c.Ct);
        return saved.Ok ? saved.Value.Route : saved.Error!;
    }
}

[Tool]
public sealed class StageRouteEnabled(IProxySettingsSource settings) : Service<ActiveChange, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<RouteData>> Run(Call<ActiveChange> c)
    {
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, c.In.Id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is not null) return Error.Conflict("route.made_by_app", "A route made by an app belongs to the app.");
        var domain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held)) is { } locked) return locked;
        var done = await UpdateRoute.Switch(c.Tx, c.In.Id, c.In.Enabled, c.Ct);
        return done.Ok ? done.Value.Route : done.Error!;
    }
}

[Tool]
public sealed class StageRouteDelete(IProxySettingsSource settings) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, c.In.Id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is not null) return Error.Conflict("route.made_by_app", "A route made by an app belongs to the app.");
        var domain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held)) is { } locked) return locked;
        await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { c.In.Id });
        return default(None);
    }
}

/// <summary>The draft goes back to the data of the live revision: what was staged and not applied is dropped.</summary>
[Tool]
public sealed class DiscardStaged(RevisionStore revisions, ProxyStore store) : Service<None, Changed>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<Changed>> Run(Call<None> c)
    {
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } id || live.Adopt) return Error.Conflict("apply.locked_unknown", "The live revision is not known.");
        var back = await ApplyLogic.BackToData(id, revisions, store, c.Ct);
        if (!back.Ok) return back.Error!;
        var count = Changes.Compute(back.Value, await store.SnapshotAsync(c.Ct)).Count;
        var restored = await revisions.RestoreDataAsync(back.Value, c.Ct);
        return restored.Ok ? new Changed(count) : restored.Error!;
    }
}

/// <summary>What the apply would do, and whether a tool may do it (a locked host differs, or more than twenty changes).</summary>
[Tool(Main = true)]
public sealed class PreviewStaged(ProxyStore data, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settings) : Service<None, StagedPreview>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<StagedPreview>> Run(Call<None> c)
    {
        var snapshot = await data.SnapshotAsync(c.Ct);
        var preview = await ApplyLogic.PreviewAsync(snapshot, revisions, gateway, settings, c.Ct);
        if (!preview.Ok) return preview.Error!;
        var s = await settings.ReadAsync(c.Ct);
        var live = await revisions.LiveDataAsync(c.Ct);
        var moved = live is null ? LockedRoutes.Hosts(s).ToList() : LockedRoutes.Differences(live, snapshot, s);
        return new StagedPreview(preview.Value, moved, preview.Value.Changes.Count > RouteToolRules.MaxChanges);
    }
}

/// <summary>The only tool that changes the live proxy for a staged state: the digest of the preview, the guard of the locked hosts, the watch with its own rollback.</summary>
[Tool(Main = true)]
public sealed class ApplyStaged(ApplyRunner runner, ProxyStore data, RevisionStore revisions, TimeProvider clock) : Service<ToolApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    internal static readonly ConcurrentDictionary<string, DateTimeOffset> Last = new();
    public static TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(30);

    protected override Error? Validate(ToolApplyIn input) =>
        string.IsNullOrWhiteSpace(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : (input.Reason ?? "").Length > 200 ? Error.Invalid("invalid", "The reason is too long.") : null;

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c)
    {
        var snapshot = await data.SnapshotAsync(c.Ct);
        var changes = Changes.Compute(await revisions.LiveDataAsync(c.Ct), snapshot);
        if (changes.Count > RouteToolRules.MaxChanges) return Error.Conflict("apply.too_many", $"More than {RouteToolRules.MaxChanges} changes: apply fewer at once.");
        var now = clock.GetUtcNow();
        if (Last.TryGetValue(c.Caller.Name, out var at) && now - at < Gap) return Error.Conflict("apply.too_soon", "An apply by a tool at most every 30 seconds.");
        Last[c.Caller.Name] = now;
        return await runner.StartToolAsync(c.UserId, c.Caller.Name, RouteToolHistory.Reason(changes, "apply"), c.In.Expect, null, c.Ct);
    }
}

/// <summary>Back to the applied revision before the live one, with the same guard and watch.</summary>
[Tool]
public sealed class RollbackToLastGood(ApplyRunner runner, RevisionStore revisions) : Service<None, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<None> c)
    {
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } id || live.Adopt || await revisions.PreviousAppliedAsync(id, c.Ct) is not { } before) return Error.Conflict("rollback.none", "There is no earlier applied revision.");
        return await runner.StartToolAsync(c.UserId, c.Caller.Name, RouteToolHistory.Reason([], "rollback"), null, before, c.Ct);
    }
}
