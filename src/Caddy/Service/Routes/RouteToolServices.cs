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

    /// <summary>
    /// The host and the target of each change, and nothing that could hold a secret: a proxy route names its upstream host and port, a redirect only the scheme, host and port of its target (never the user info, the path or a query: they can
    /// carry a token), an answer route nothing of its body. A route that is gone is named by its host alone.
    /// </summary>
    public static string Reason(IReadOnlyList<Change> changes, Snapshot after, string what)
    {
        var text = $"tool: {what}, {changes.Count} change{(changes.Count == 1 ? "" : "s")}";
        if (IncludeNames) text += ": " + string.Join("; ", changes.Select(c => c.Id is { } id && after.Routes.FirstOrDefault(r => r.Id == id) is { } r ? $"{c.Subject} -> {Target(r)}" : c.Subject));
        return text.Length <= 500 ? text : text[..500];
    }

    public static string Target(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy => $"{r.UpstreamHost}:{r.UpstreamPort}",
        RouteKinds.Redirect => Uri.TryCreate(r.RedirectTarget, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Host}{(u.IsDefaultPort ? "" : ":" + u.Port)}" : "(redirect)",
        RouteKinds.Answer => "(answer)",
        _ => "(custom)",
    };
}

/// <summary>What a route tool may say: only the three kinds that have no raw Caddy text.</summary>
public sealed record StageRouteIn(Guid? Id = null, string? Domain = null, string? Label = null, string? PathPrefix = null, string? Kind = null, string? UpstreamHost = null, int? UpstreamPort = null,
    bool? UpstreamTls = null, string? RedirectTarget = null, bool? RedirectPermanent = null, int? AnswerStatus = null, string? AnswerBody = null, bool? Enabled = null);

public sealed record StagedPreview(PreviewResult Preview, IReadOnlyList<string> LockedChanged, bool TooMany, IReadOnlyList<string>? ProtectedHosts = null);

public sealed record ToolApplyIn(string Expect, string? Reason = null);

internal static class RouteToolRules
{
    public const int MaxChanges = 20;
    public static readonly string[] Kinds = [RouteKinds.Proxy, RouteKinds.Redirect, RouteKinds.Answer];

    /// <summary>A route of a locked host, a wildcard route that covers one, or any custom route (its text can reach any host) is the owner's.</summary>
    public static Error? Refused(ProxySettings s, string hostPattern, string? kind = null) =>
        kind == RouteKinds.Custom ? Error.Conflict("route.kind_not_for_tools", "A custom route is changed in the page.")
        : LockedRoutes.IsLocked(s, hostPattern) ? Error.Conflict("route.locked", "This host is locked: only the owner changes it, in the page.") : null;

    public static ValueTask<int> Staged(SqlTx tx, Guid routeId, CancellationToken ct) =>
        tx.ExecAsync("insert into tool_staged (route_id) values ($1) on conflict (route_id) do update set at = now()", ct, routeId.ToString());

    public static async Task<DomainData?> DomainAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where id = $1", RouteInput.ReadDomain, ct, id)).FirstOrDefault();

    public static async Task<DomainData?> DomainByNameAsync(SqlTx tx, string name, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RouteInput.DomainColumns} from domains where name = $1", RouteInput.ReadDomain, ct, name.Trim().ToLowerInvariant())).FirstOrDefault();

    public static RouteRequest Request(StageRouteIn i, Guid? domainId, RouteData? held) => new(
        domainId ?? held?.DomainId, i.Label ?? held?.Label, i.PathPrefix ?? held?.PathPrefix, i.Kind ?? held?.Kind ?? RouteKinds.Proxy, held?.Position, i.Enabled ?? held?.Enabled, held?.CertSource,
        i.UpstreamHost ?? held?.UpstreamHost, i.UpstreamPort ?? held?.UpstreamPort, i.UpstreamTls ?? held?.UpstreamTls, held?.UpstreamTlsSkipVerify, held?.PreserveHost,
        i.RedirectTarget ?? held?.RedirectTarget, i.RedirectPermanent ?? held?.RedirectPermanent, null, i.AnswerStatus ?? held?.AnswerStatus, i.AnswerBody ?? held?.AnswerBody, held?.Note,
        held?.Protected, held?.Id, held?.AbroadPath);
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
        var made = await CreateRoute.Insert(c.Tx, route!, c.Ct);
        if (made.Ok) await RouteToolRules.Staged(c.Tx, made.Value.Id, c.Ct);
        return made;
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
                var s = await settings.ReadAsync(c.Ct);
        var oldDomain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (oldDomain is not null && RouteToolRules.Refused(s, ProxyValidator.HostOf(oldDomain, held), held.Kind) is { } was) return was;
        var domain = i.Domain is { Length: > 0 } name ? await RouteToolRules.DomainByNameAsync(c.Tx, name, c.Ct) : oldDomain;
        if (domain is null) return Error.NotFound();
        var (route, error) = RouteInput.Build(held.Id, RouteToolRules.Request(i, domain.Id, held), domain, null, held.HomeOnly);
        if (error is not null) return error;
        if (RouteToolRules.Refused(s, ProxyValidator.HostOf(domain, route!), route!.Kind) is { } will) return will;
        var saved = await UpdateRoute.Save(c.Tx, route!, c.Ct);
        if (!saved.Ok) return saved.Error!;
        await RouteToolRules.Staged(c.Tx, held.Id, c.Ct);
        return saved.Value.Route;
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
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held), held.Kind) is { } locked) return locked;
        var done = await UpdateRoute.Switch(c.Tx, c.In.Id, c.In.Enabled, c.Ct);
        if (!done.Ok) return done.Error!;
        await RouteToolRules.Staged(c.Tx, c.In.Id, c.Ct);
        return done.Value.Route;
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
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held), held.Kind) is { } locked) return locked;
        await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { c.In.Id }, c.In.Id);
        await RouteToolRules.Staged(c.Tx, c.In.Id, c.Ct);
        return default(None);
    }
}

/// <summary>The draft goes back to the data of the live revision. Under the apply lock, and refused when the draft holds a change no tool made (the owner's work in the page is never dropped by a tool).</summary>
[Tool]
public sealed class DiscardStaged(RevisionStore revisions, ProxyStore store, IApplyLock applyLock) : Service<None, Changed>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<Changed>> Run(Call<None> c)
    {
        await using var held = await applyLock.TryAcquireAsync(c.Ct);
        if (held is null) return Error.Conflict("apply.busy", "Another apply is running.");
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } id || live.Adopt) return Error.Conflict("apply.locked_unknown", "The live revision is not known.");
        var back = await ApplyLogic.BackToData(id, revisions, store, c.Ct);
        if (!back.Ok) return back.Error!;
        var changes = Changes.Compute(back.Value, await store.SnapshotAsync(c.Ct));
        if (DraftAttribution.Foreign(changes, await revisions.StagedByToolsAsync(c.Ct)) is { Count: > 0 } foreign)
            return Error.Conflict("discard.not_yours", "The draft holds changes made in the page, not by a tool: " + string.Join(", ", foreign.Take(5)));
        var restored = await revisions.RestoreDataAsync(back.Value, c.Ct);
        if (!restored.Ok) return restored.Error!;
        await revisions.ClearStagedAsync(c.Ct);
        return new Changed(changes.Count);
    }
}

/// <summary>What the apply would do, and whether a tool may do it (a locked host differs, or more than twenty changes); a host with a sign-in that the staged set touches is listed: that apply needs the owner's approval.</summary>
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
        return new StagedPreview(preview.Value, moved, preview.Value.Changes.Count > RouteToolRules.MaxChanges, GatedHosts.Touched(live, snapshot).Select(h => h.Host).Distinct().ToList());
    }
}

/// <summary>What the apply of a tool needs from the outside, as functions, so the flow below is the same for both apply tools and can be run with fakes.</summary>
internal sealed record ToolApplyPorts(
    Func<CancellationToken, Task<Snapshot>> Saved,
    Func<CancellationToken, Task<Snapshot?>> Live,
    Func<string, CancellationToken, Task<bool>> AppliedRecently,
    Func<string, string?, CancellationToken, Task<Result<ApplyStarted>>> Start,
    Func<string, Task> Stamp)
{
    public static ToolApplyPorts Of(ApplyRunner runner, Guid? actorId, string actorName, ProxyStore data, RevisionStore revisions) => new(
        data.SnapshotAsync, revisions.LiveDataAsync, (key, ct) => revisions.AppliedRecentlyAsync(key, ApplyStaged.Gap, ct),
        (reason, expect, ct) => runner.StartToolAsync(actorId, actorName, reason, expect, null, ct), key => revisions.StampAppliedAsync(key, CancellationToken.None));
}

internal static class RouteToolApply
{
    public const string NeedsOwnerCode = "route.needs_owner";
    public static Error NeedsOwner() => Error.Conflict(NeedsOwnerCode, "This change touches a host with a sign-in. Use apply_staged_with_approval; the owner approves it.");

    /// <summary>
    /// The apply of both tools. <paramref name="approved"/> is false for the routine tool: it refuses, before anything else, a staged set that is near a gate (<see cref="GatedHosts"/>) and applies nothing. The approved tool is
    /// asked only after the owner approved exactly its arguments (the digest of the preview is one of them), and applies that set.
    /// </summary>
    public static async Task<Result<ApplyStarted>> RunAsync(ToolApplyIn input, string key, bool approved, ToolApplyPorts ports, CancellationToken ct)
    {
        var snapshot = await ports.Saved(ct);
        var live = await ports.Live(ct);
        if (!approved && GatedHosts.Touched(live, snapshot).Count > 0) return NeedsOwner();
        var changes = Changes.Compute(live, snapshot);
        if (changes.Count > RouteToolRules.MaxChanges) return Error.Conflict("apply.too_many", $"More than {RouteToolRules.MaxChanges} changes: apply fewer at once.");
        if (await ports.AppliedRecently(key, ct)) return Error.Conflict("apply.too_soon", "An apply by a tool at most every 30 seconds.");
        var started = await ports.Start(RouteToolHistory.Reason(changes, snapshot, approved ? "apply (approved)" : "apply"), input.Expect, ct);
        // stamped only when an apply really started: a refusal (a locked host, a stale digest) costs nothing
        if (started.Ok) await ports.Stamp(key);
        return started;
    }

    public static Error? Check(ToolApplyIn input) =>
        string.IsNullOrWhiteSpace(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : (input.Reason ?? "").Length > 200 ? Error.Invalid("invalid", "The reason is too long.") : null;

    /// <summary>The changes in plain words, one line each.</summary>
    public static IReadOnlyList<string> Words(IReadOnlyList<Change> changes) => [.. changes.Select(Word)];

    private static string Word(Change c) => c.Code switch
    {
        "route.added" => $"Add the route {c.Subject}" + (c.After is null ? "" : $" -> {c.After}"),
        "route.removed" => $"Remove the route {c.Subject}" + (c.Before is null ? "" : $" (was {c.Before})"),
        "route.disabled" => $"Switch the route {c.Subject} off",
        "route.enabled" => $"Switch the route {c.Subject} on" + (c.After is null ? "" : $" -> {c.After}"),
        "route.changed" => $"Change the route {c.Subject}" + (c.Fields.Count > 0 ? $" ({string.Join(", ", c.Fields)})" : "") + (c.Before is not null && c.After is not null ? $": {c.Before} -> {c.After}" : ""),
        "domain.added" => $"Add the domain {c.Subject}",
        "domain.removed" => $"Remove the domain {c.Subject}",
        "domain.changed" => $"Change the domain {c.Subject}" + (c.Fields.Count > 0 ? $" ({string.Join(", ", c.Fields)})" : ""),
        "provider.added" => $"Add the provider {c.Subject}",
        "provider.removed" => $"Remove the provider {c.Subject}",
        "provider.changed" => $"Change the provider {c.Subject}",
        _ => $"{c.Code}: {c.Subject}",
    };
}

/// <summary>The only routine tool that changes the live proxy for a staged state: the digest of the preview, the guard of the locked hosts, the watch with its own rollback. It refuses a staged set that is near a gate (a host with a sign-in or an access group): that goes through <see cref="ApplyStagedWithApproval"/>.</summary>
[Tool(Main = true)]
public sealed class ApplyStaged(ApplyRunner runner, ProxyStore data, RevisionStore revisions) : Service<ToolApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    public static TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(30);

    protected override Error? Validate(ToolApplyIn input) => RouteToolApply.Check(input);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c) =>
        await RouteToolApply.RunAsync(c.In, c.Caller.SessionId.ToString(), false, ToolApplyPorts.Of(runner, c.UserId, c.Caller.Name, data, revisions), c.Ct);   // the key is the id of the token
}

/// <summary>The same apply for a staged set near a gate. Dangerous: it is never freed, each call goes to the owner's approval, which shows <see cref="PreviewApplyStagedWithApproval"/> and binds the arguments, the digest of the preview among them.</summary>
[Tool(Main = true)]
public sealed class ApplyStagedWithApproval(ApplyRunner runner, ProxyStore data, RevisionStore revisions) : Service<ToolApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, Preview = typeof(PreviewApplyStagedWithApproval) };

    protected override Error? Validate(ToolApplyIn input) => RouteToolApply.Check(input);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c) =>
        await RouteToolApply.RunAsync(c.In, c.Caller.SessionId.ToString(), true, ToolApplyPorts.Of(runner, c.UserId, c.Caller.Name, data, revisions), c.Ct);
}

/// <summary>What the owner is asked to approve: the staged changes in plain words and the hosts with a sign-in they touch.</summary>
public sealed record ApprovalPreview(IReadOnlyList<string> Changes, IReadOnlyList<string> ProtectedHosts, bool DigestMatches, bool TooMany, string Summary);

internal static class ApprovalPreviewBuilder
{
    public static ApprovalPreview Build(Snapshot? live, Snapshot saved, string currentDigest, string? expect, IReadOnlyList<Change> changes)
    {
        var hits = GatedHosts.Touched(live, saved);
        var hosts = hits.Select(h => $"{h.Host}: {h.Why}").Distinct().ToList();
        var matches = string.Equals(expect, currentDigest, StringComparison.Ordinal);
        var summary = (changes.Count == 0 ? "Nothing is staged." : $"{changes.Count} change{(changes.Count == 1 ? "" : "s")} will be applied.")
            + (hosts.Count > 0 ? $" It touches {hits.Select(h => h.Host).Distinct().Count()} host(s) with a sign-in or an access group." : " It touches no host with a sign-in.")
            + (matches ? "" : " The staged changes are not the ones this call names: the apply will be refused.");
        return new ApprovalPreview(RouteToolApply.Words(changes), hosts, matches, changes.Count > RouteToolRules.MaxChanges, summary);
    }
}

/// <summary>A read that says what apply_staged_with_approval would do with exactly these arguments.</summary>
[NoTool("shown to the owner with the approval of apply_staged_with_approval")]
public sealed class PreviewApplyStagedWithApproval(ProxyStore data, RevisionStore revisions, IProxySettingsSource settings) : Service<ToolApplyIn, ApprovalPreview>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApprovalPreview>> Run(Call<ToolApplyIn> c)
    {
        var saved = await data.SnapshotAsync(c.Ct);
        var live = await revisions.LiveDataAsync(c.Ct);
        var plan = ApplyLogic.Plan(saved, await settings.ReadAsync(c.Ct), live);
        if (!plan.Ok) return plan.Error!;
        return ApprovalPreviewBuilder.Build(live, saved, plan.Value.Digest, c.In.Expect, plan.Value.Changes);
    }
}

/// <summary>Back to the last good state: the plain applied revision before the one the live one was built on or restored from (see <see cref="RollbackTarget"/>), with the same guard and watch.</summary>
[Tool]
public sealed class RollbackToLastGood(ApplyRunner runner, RevisionStore revisions) : Service<None, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<None> c)
    {
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } id || live.Adopt || await revisions.FindAsync(id, c.Ct) is not { } liveRevision) return Error.Conflict("rollback.none", "There is no earlier applied revision.");
        if (RollbackTarget.Pick(liveRevision, await revisions.AppliedAsync(50, c.Ct)) is not { } before) return Error.Conflict("rollback.none", "There is no earlier applied revision.");
        if (await revisions.DataAsync(before, c.Ct) is not { } back) return Error.Conflict("rollback.none", "There is no earlier applied revision.");   // read once: a revision without its data cannot be rolled back to
        var changes = Changes.Compute(await revisions.LiveDataAsync(c.Ct), back);
        return await runner.StartToolAsync(c.UserId, c.Caller.Name, RouteToolHistory.Reason(changes, back, "rollback"), null, before, c.Ct);
    }
}
