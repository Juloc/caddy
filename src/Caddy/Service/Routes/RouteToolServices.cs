using System.Collections.Concurrent;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The route tools of the chief's AI (docs/ROUTE-TOOLS.md): stage a change (the draft only), look at it, apply it with the guard of the locked hosts and the watch. The stage tools are routine; the three that discard the draft, apply it
// or go back (DiscardStaged, ApplyStaged, RollbackToLastGood) are dangerous since 2026-12-22: each call waits for the owner's button. What protects the server is, besides that, the refusal below, the guard in the apply and its rollback.
// Their history line is the door's own (tool, result, the id of what they made); the revision they apply says the rest.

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
    bool? UpstreamTls = null, string? RedirectTarget = null, bool? RedirectPermanent = null, int? AnswerStatus = null, string? AnswerBody = null, bool? Enabled = null, bool? SignIn = null);

/// <summary><c>Opens</c> are the addresses everybody would reach afterwards and not before (<see cref="Reachability.Openings"/>).</summary>
public sealed record StagedPreview(PreviewResult Preview, IReadOnlyList<string> LockedChanged, bool TooMany, IReadOnlyList<string>? ProtectedHosts = null, IReadOnlyList<string>? Opens = null);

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
        held is null ? i.SignIn ?? true : held.Protected, held?.Id, held?.AbroadPath, held?.World);
}

[Tool(Main = true)]
public sealed class StageRouteCreate(IProxySettingsSource settings) : Service<StageRouteIn, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { GoesOut = true };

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
        if (made.Ok)
        {
            await RouteToolRules.Staged(c.Tx, made.Value.Id, c.Ct);
            await PendingBy.Note(c.Tx, c.Caller, c.Ct, made.Value.Id);
        }
        return made;
    }
}

[Tool(Main = true)]
public sealed class StageRouteUpdate(IProxySettingsSource settings) : Service<StageRouteIn, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { GoesOut = true };
    protected override Error? Validate(StageRouteIn input) => input.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;

    protected override async ValueTask<Result<RouteData>> Run(Call<StageRouteIn> c)
    {
        var i = c.In;
        if (i.Kind is not null && !RouteToolRules.Kinds.Contains(i.Kind)) return Error.Invalid("route.kind_not_for_tools", "A tool makes proxy, redirect and answer routes only.");
        // who reaches a route that exists is the owner's choice in the page
        if (i.SignIn is not null) return Error.Invalid("route.sign_in_not_for_tools", "A tool sets the sign-in only when it creates a route.");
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
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, held.Id);
        return saved.Value.Route;
    }
}

[Tool(Main = true)]
public sealed class StageRouteEnabled(IProxySettingsSource settings) : Service<ActiveChange, RouteData>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { GoesOut = true };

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
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, c.In.Id);
        return done.Value.Route;
    }
}

[Tool(Main = true)]
public sealed class StageRouteDelete(IProxySettingsSource settings) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, c.In.Id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is not null) return Error.Conflict("route.made_by_app", "A route made by an app belongs to the app.");
        var domain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held), held.Kind) is { } locked) return locked;
        await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { c.In.Id }, c.In.Id);
        await RouteToolRules.Staged(c.Tx, c.In.Id, c.Ct);
        await PendingBy.Note(c.Tx, c.Caller, c.Ct, c.In.Id);
        return default(None);
    }
}

/// <summary>The draft goes back to the data of the live revision. Under the apply lock, and refused when the draft holds a change no tool made (the owner's work in the page is never dropped by a tool).</summary>
[Tool]
public sealed class DiscardStaged(RevisionStore revisions, ProxyStore store, IApplyLock applyLock) : Service<None, Changed>
{
    // dangerous: it throws the draft away (the owner's rule of 2026-12-22: what discards or overwrites is dangerous)
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };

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
public sealed class PreviewStaged(ProxyStore data, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settings, TargetReaches reaches) : Service<None, StagedPreview>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<StagedPreview>> Run(Call<None> c)
    {
        var snapshot = await data.SnapshotAsync(c.Ct);
        var preview = await ApplyLogic.PreviewAsync(snapshot, revisions, gateway, settings, c.Ct);
        if (!preview.Ok) return preview.Error!;
        var s = await settings.ReadAsync(c.Ct);
        var live = await revisions.LiveDataAsync(c.Ct);
        var moved = live is null ? LockedRoutes.Hosts(s).ToList() : LockedRoutes.Differences(live, snapshot, s);
        var reach = await reaches.ForAsync(GatedHosts.TargetHosts(live, snapshot), c.Ct);
        return new StagedPreview(preview.Value, moved, preview.Value.Changes.Count > RouteToolRules.MaxChanges, GatedHosts.Touched(live, snapshot, reach).Select(h => h.Host).Distinct().ToList(),
            RouteToolApply.Opens(live, snapshot));
    }
}

/// <summary>What the apply of a tool needs from the outside, as functions, so the flow below is the same for both apply tools and can be run with fakes.</summary>
internal sealed record ToolApplyPorts(
    Func<CancellationToken, Task<Snapshot>> Saved,
    Func<CancellationToken, Task<Snapshot?>> Live,
    Func<string, CancellationToken, Task<bool>> AppliedRecently,
    Func<string, string?, CancellationToken, Task<Result<ApplyStarted>>> Start,
    Func<string, Task> Stamp,
    Func<IEnumerable<string>, CancellationToken, Task<TargetReach>> Reach)
{
    public static ToolApplyPorts Of(ApplyRunner runner, Guid? actorId, string actorName, ProxyStore data, RevisionStore revisions, TargetReaches reaches) => new(
        data.SnapshotAsync, revisions.LiveDataAsync, (key, ct) => revisions.AppliedRecentlyAsync(key, ApplyStaged.Gap, ct),
        (reason, expect, ct) => runner.StartToolAsync(actorId, actorName, reason, expect, null, ct), key => revisions.StampAppliedAsync(key, CancellationToken.None), reaches.ForAsync);
}

internal static class RouteToolApply
{
    public const string NeedsOwnerCode = "route.needs_owner";
    public static Error NeedsOwner() => Error.Conflict(NeedsOwnerCode, "This change touches a host with a sign-in or opens an address to everybody. Use apply_staged_with_approval; the owner approves it.");

    public static IReadOnlyList<string> Opens(Snapshot? live, Snapshot saved) => [.. Reachability.Openings(live, saved).Select(o => o.Address)];

    /// <summary>
    /// The apply of both tools. <paramref name="approved"/> is false for the routine tool: it refuses, before anything else, a staged set that is near a gate (<see cref="GatedHosts"/>), and one that opens an address to everybody (<see cref="Reachability.Openings"/>), and applies nothing. The approved tool is
    /// asked only after the owner approved exactly its arguments (the digest of the preview is one of them), and applies that set.
    /// </summary>
    public static async Task<Result<ApplyStarted>> RunAsync(ToolApplyIn input, string key, bool approved, ToolApplyPorts ports, CancellationToken ct)
    {
        var snapshot = await ports.Saved(ct);
        var live = await ports.Live(ct);
        if (!approved && GatedHosts.Touched(live, snapshot, await ports.Reach(GatedHosts.TargetHosts(live, snapshot), ct)).Count > 0) return NeedsOwner();
        var changes = Changes.Compute(live, snapshot);
        if (changes.Count > RouteToolRules.MaxChanges) return Error.Conflict("apply.too_many", $"More than {RouteToolRules.MaxChanges} changes: apply fewer at once.");
        if (await ports.AppliedRecently(key, ct)) return Error.Conflict("apply.too_soon", "An apply by a tool at most every 30 seconds.");
        if (!approved && Opens(live, snapshot).Count > 0) return NeedsOwner();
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

/// <summary>The only routine tool that changes the live proxy for a staged state: the digest of the preview, the guard of the locked hosts, the watch with its own rollback. It refuses a staged set that is near a gate (a host with a sign-in or an access group) or that opens an address to everybody: that goes through <see cref="ApplyStagedWithApproval"/>.</summary>
[Tool(Main = true)]
public sealed class ApplyStaged(ApplyRunner runner, ProxyStore data, RevisionStore revisions, TargetReaches reaches) : Service<ToolApplyIn, ApplyStarted>
{
    // dangerous: it changes the running proxy for every service behind it; the owner sees the same preview as for the approved apply
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true, Preview = typeof(PreviewApplyStagedWithApproval) };
    public static TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(30);

    protected override Error? Validate(ToolApplyIn input) => RouteToolApply.Check(input);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c) =>
        await RouteToolApply.RunAsync(c.In, c.Caller.SessionId.ToString(), false, ToolApplyPorts.Of(runner, c.UserId, c.Caller.Name, data, revisions, reaches), c.Ct);   // the key is the id of the token
}

/// <summary>The same apply for a staged set near a gate or one that opens an address. Dangerous: it is never freed, each call goes to the owner's approval, which shows <see cref="PreviewApplyStagedWithApproval"/> and binds the arguments, the digest of the preview among them.</summary>
[Tool(Main = true)]
public sealed class ApplyStagedWithApproval(ApplyRunner runner, ProxyStore data, RevisionStore revisions, TargetReaches reaches) : Service<ToolApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true, Preview = typeof(PreviewApplyStagedWithApproval) };

    protected override Error? Validate(ToolApplyIn input) => RouteToolApply.Check(input);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c) =>
        await RouteToolApply.RunAsync(c.In, c.Caller.SessionId.ToString(), true, ToolApplyPorts.Of(runner, c.UserId, c.Caller.Name, data, revisions, reaches), c.Ct);
}

/// <summary>What the owner is asked to approve: the staged changes in plain words, the hosts with a sign-in they touch and the addresses everybody would reach afterwards.</summary>
public sealed record ApprovalPreview(IReadOnlyList<string> Changes, IReadOnlyList<string> ProtectedHosts, bool DigestMatches, bool TooMany, string Summary, IReadOnlyList<string> Opens);

internal static class ApprovalPreviewBuilder
{
    public static ApprovalPreview Build(Snapshot? live, Snapshot saved, string currentDigest, string? expect, IReadOnlyList<Change> changes, TargetReach reach)
    {
        var hits = GatedHosts.Touched(live, saved, reach);
        var hosts = hits.Select(h => $"{h.Host}: {h.Why}").Distinct().ToList();
        var opens = RouteToolApply.Opens(live, saved);
        var matches = string.Equals(expect, currentDigest, StringComparison.Ordinal);
        var summary = (changes.Count == 0 ? "Nothing is staged." : $"{changes.Count} change{(changes.Count == 1 ? "" : "s")} will be applied.")
            + (hosts.Count > 0 ? $" It touches {hits.Select(h => h.Host).Distinct().Count()} host(s) with a sign-in or an access group." : " It touches no host with a sign-in.")
            + (opens.Count > 0 ? $" Reachable without a sign-in afterwards: {string.Join(", ", opens)}." : " It opens no address to everybody.")
            + (matches ? "" : " The staged changes are not the ones this call names: the apply will be refused.");
        return new ApprovalPreview(RouteToolApply.Words(changes), hosts, matches, changes.Count > RouteToolRules.MaxChanges, summary, opens);
    }
}

/// <summary>A read that says what apply_staged_with_approval would do with exactly these arguments.</summary>
[NoTool("shown to the owner with the approval of apply_staged_with_approval")]
public sealed class PreviewApplyStagedWithApproval(ProxyStore data, RevisionStore revisions, IProxySettingsSource settings, TargetReaches reaches) : Service<ToolApplyIn, ApprovalPreview>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApprovalPreview>> Run(Call<ToolApplyIn> c)
    {
        var saved = await data.SnapshotAsync(c.Ct);
        var live = await revisions.LiveDataAsync(c.Ct);
        var plan = ApplyLogic.Plan(saved, await ApplyLogic.BuildSettingsAsync(saved, settings, c.Ct), live);
        if (!plan.Ok) return plan.Error!;
        return ApprovalPreviewBuilder.Build(live, saved, plan.Value.Digest, c.In.Expect, plan.Value.Changes, await reaches.ForAsync(GatedHosts.TargetHosts(live, saved), c.Ct));
    }
}

/// <summary>What a rollback of a tool needs from the outside, as functions, so the flow is the same for both rollback tools and can be run with fakes.</summary>
internal sealed record ToolRollbackPorts(
    Func<CancellationToken, Task<LiveState>> Live,
    Func<Guid, CancellationToken, Task<Revision?>> Find,
    Func<CancellationToken, Task<IReadOnlyList<Revision>>> Applied,
    Func<Guid, CancellationToken, Task<Snapshot?>> Data,
    Func<Guid, string, CancellationToken, Task<Result<ApplyStarted>>> Start,
    Func<IEnumerable<string>, CancellationToken, Task<TargetReach>> Reach)
{
    public static ToolRollbackPorts Of(ApplyRunner runner, Guid? actorId, string actorName, RevisionStore revisions, TargetReaches reaches) => new(
        revisions.LiveAsync, revisions.FindAsync, async ct => await revisions.AppliedAsync(50, ct), revisions.DataAsync,
        (before, reason, ct) => runner.StartToolAsync(actorId, actorName, reason, null, before, ct), reaches.ForAsync);
}

/// <summary>Where a rollback would go: the revision, its data and the live data it replaces.</summary>
internal sealed record RollbackPlan(Revision Target, Snapshot Back, Snapshot? Live, IReadOnlyList<Change> Changes, TargetReach Reach);

public sealed record RollbackApprovalIn(Guid? Revision = null);

public sealed record RollbackPreview(Guid Revision, DateTimeOffset Made, string RevisionReason, IReadOnlyList<string> Changes, IReadOnlyList<string> ProtectedHosts, bool RevisionMatches, string Summary);

internal static class RouteToolRollback
{
    private static Error None() => Error.Conflict("rollback.none", "There is no earlier applied revision.");

    public static async Task<Result<RollbackPlan>> PlanAsync(ToolRollbackPorts ports, CancellationToken ct)
    {
        var live = await ports.Live(ct);
        if (live.RevisionId is not { } id || live.Adopt || await ports.Find(id, ct) is not { } liveRevision) return None();
        if (RollbackTarget.Pick(liveRevision, await ports.Applied(ct)) is not { } before) return None();
        if (await ports.Find(before, ct) is not { } target) return None();
        if (await ports.Data(before, ct) is not { } back) return None();   // read once: a revision without its data cannot be rolled back to
        var liveData = await ports.Data(id, ct);
        return new RollbackPlan(target, back, liveData, Changes.Compute(liveData, back), await ports.Reach(GatedHosts.TargetHosts(liveData, back), ct));
    }

    /// <summary>
    /// The rollback of both tools. The routine tool refuses, before anything is loaded, a rollback whose difference touches a host with a sign-in or an access group (<see cref="GatedHosts"/>, live data and the revision both counted).
    /// The approved tool runs only the revision the owner was shown: when the last good revision is another one now, it is refused.
    /// </summary>
    public static async Task<Result<ApplyStarted>> RunAsync(Guid? approvedRevision, bool approved, ToolRollbackPorts ports, CancellationToken ct)
    {
        var plan = await PlanAsync(ports, ct);
        if (!plan.Ok) return plan.Error!;
        var p = plan.Value;
        if (!approved && GatedHosts.Touched(p.Live, p.Back, p.Reach).Count > 0)
            return Error.Conflict(RouteToolApply.NeedsOwnerCode, $"This change touches a host with a sign-in. Use rollback_to_last_good_with_approval with revision {p.Target.Id}; the owner approves it.");
        if (approved && approvedRevision != p.Target.Id) return Error.Conflict("rollback.changed_since_preview", "The last good revision is not the one the preview named.");
        return await ports.Start(p.Target.Id, RouteToolHistory.Reason(p.Changes, p.Back, approved ? "rollback (approved)" : "rollback"), ct);
    }

    public static RollbackPreview Preview(RollbackPlan p, Guid? named)
    {
        var hits = GatedHosts.Touched(p.Live, p.Back, p.Reach);
        var matches = named == p.Target.Id;
        var summary = $"The proxy goes back to the revision of {p.Target.CreatedAt:yyyy-MM-dd HH:mm} UTC; {p.Changes.Count} change{(p.Changes.Count == 1 ? "" : "s")}."
            + (hits.Count > 0 ? $" It touches {hits.Select(h => h.Host).Distinct().Count()} host(s) with a sign-in or an access group." : " It touches no host with a sign-in.")
            + (matches ? "" : " The revision named in this call is not the last good one: the rollback will be refused.");
        var reason = p.Target.Reason.Length <= 200 ? p.Target.Reason : p.Target.Reason[..200];
        return new RollbackPreview(p.Target.Id, p.Target.CreatedAt, reason, RouteToolApply.Words(p.Changes), [.. hits.Select(h => $"{h.Host}: {h.Why}").Distinct()], matches, summary);
    }
}

/// <summary>Back to the last good state: the plain applied revision before the one the live one was built on or restored from (see <see cref="RollbackTarget"/>), with the same guard and watch. Refused (route.needs_owner) when the way back touches a host with a sign-in or an access group: that goes through <see cref="RollbackToLastGoodWithApproval"/>.</summary>
[Tool]
public sealed class RollbackToLastGood(ApplyRunner runner, RevisionStore revisions, TargetReaches reaches) : Service<None, ApplyStarted>
{
    // dangerous: it overwrites the running state with an earlier one
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<None> c) =>
        await RouteToolRollback.RunAsync(null, false, ToolRollbackPorts.Of(runner, c.UserId, c.Caller.Name, revisions, reaches), c.Ct);
}

/// <summary>The same rollback for a way back that touches a gate. Dangerous: never freed, each call goes to the owner's approval, which shows <see cref="PreviewRollbackToLastGoodWithApproval"/> and binds the revision named; only that revision is loaded.</summary>
[Tool]
public sealed class RollbackToLastGoodWithApproval(ApplyRunner runner, RevisionStore revisions, TargetReaches reaches) : Service<RollbackApprovalIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true, Preview = typeof(PreviewRollbackToLastGoodWithApproval) };
    protected override Error? Validate(RollbackApprovalIn input) => input.Revision is null ? Error.Invalid("rollback.revision_required", "Name the revision from the refusal or the preview.") : null;

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<RollbackApprovalIn> c) =>
        await RouteToolRollback.RunAsync(c.In.Revision, true, ToolRollbackPorts.Of(runner, c.UserId, c.Caller.Name, revisions, reaches), c.Ct);
}

/// <summary>A read that says which revision the rollback would load, the changes in words and the hosts with a sign-in they touch.</summary>
[NoTool("shown to the owner with the approval of rollback_to_last_good_with_approval")]
public sealed class PreviewRollbackToLastGoodWithApproval(RevisionStore revisions, TargetReaches reaches) : Service<RollbackApprovalIn, RollbackPreview>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<RollbackPreview>> Run(Call<RollbackApprovalIn> c)
    {
        var plan = await RouteToolRollback.PlanAsync(ToolRollbackPorts.Of(null!, null, "", revisions, reaches), c.Ct);
        return plan.Ok ? RouteToolRollback.Preview(plan.Value, c.In.Revision) : plan.Error!;
    }
}
