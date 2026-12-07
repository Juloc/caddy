using System.Collections.Concurrent;
using System.Text.Json.Nodes;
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

public sealed record StagedPreview(PreviewResult Preview, IReadOnlyList<string> LockedChanged, bool TooMany);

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
        held?.Protected, held?.Id);
}

/// <summary>
/// What the base records of a route a tool changed (TOOL-06). <see cref="Shown"/> is what the person reads on "what my AI did": the host and the target as the history names them (never a path, a query or the body of an answer).
/// <see cref="Row"/> is the whole route of a delete, kept in the base's archive so <see cref="RestoreStagedRoute"/> can put it back; a tool never deletes a custom route or one an app made, so those fields are not in it.
/// </summary>
internal static class RouteToolRecord
{
    public const string Entity = "route";

    public static JsonNode Shown(DomainData? d, RouteData r) => new JsonObject
    {
        ["host"] = d is null ? r.Label : ProxyValidator.HostOf(d, r), ["path"] = r.PathPrefix, ["kind"] = r.Kind, ["target"] = RouteToolHistory.Target(r), ["enabled"] = r.Enabled,
    };

    public static JsonNode Row(RouteData r) => new JsonObject
    {
        ["id"] = r.Id.ToString("D"), ["domainId"] = r.DomainId.ToString("D"), ["label"] = r.Label, ["pathPrefix"] = r.PathPrefix, ["kind"] = r.Kind, ["position"] = r.Position, ["enabled"] = r.Enabled,
        ["certSource"] = r.CertSource, ["upstreamHost"] = r.UpstreamHost, ["upstreamPort"] = r.UpstreamPort, ["upstreamTls"] = r.UpstreamTls, ["upstreamTlsSkipVerify"] = r.UpstreamTlsSkipVerify,
        ["preserveHost"] = r.PreserveHost, ["redirectTarget"] = r.RedirectTarget, ["redirectPermanent"] = r.RedirectPermanent, ["answerStatus"] = r.AnswerStatus, ["answerBody"] = r.AnswerBody,
        ["note"] = r.Note, ["protected"] = r.Protected,
    };

    /// <summary>The archived row as a route, or null when it is not one of ours (the text comes back from the base's archive, so it is read as carefully as any input).</summary>
    public static RouteData? Read(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || !Guid.TryParse((string?)o["id"], out var id) || !Guid.TryParse((string?)o["domainId"], out var domain)) return null;
            var kind = (string?)o["kind"];
            if (kind is null || !RouteToolRules.Kinds.Contains(kind)) return null;
            return new RouteData(id, domain, (string?)o["label"] ?? "", (string?)o["pathPrefix"] ?? "/", kind, (int?)o["position"] ?? 0, (bool?)o["enabled"] ?? true, (string?)o["certSource"] ?? "inherit",
                (string?)o["upstreamHost"], (int?)o["upstreamPort"], (bool?)o["upstreamTls"] ?? false, (bool?)o["upstreamTlsSkipVerify"] ?? false, (bool?)o["preserveHost"] ?? false,
                (string?)o["redirectTarget"], (bool?)o["redirectPermanent"] ?? false, null, null, (int?)o["answerStatus"], (string?)o["answerBody"], (string?)o["note"] ?? "", (bool?)o["protected"] ?? false);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }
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
        if (!made.Ok) return made;
        await RouteToolRules.Staged(c.Tx, made.Value.Id, c.Ct);
        if (c.Recording) c.Changed("create", RouteToolRecord.Entity, made.Value.Id.ToString("D"), null, RouteToolRecord.Shown(domain, made.Value));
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
        var (route, error) = RouteInput.Build(held.Id, RouteToolRules.Request(i, domain.Id, held), domain, null);
        if (error is not null) return error;
        if (RouteToolRules.Refused(s, ProxyValidator.HostOf(domain, route!), route!.Kind) is { } will) return will;
        var saved = await UpdateRoute.Save(c.Tx, route!, c.Ct);
        if (!saved.Ok) return saved.Error!;
        await RouteToolRules.Staged(c.Tx, held.Id, c.Ct);
        if (c.Recording) c.Changed("update", RouteToolRecord.Entity, held.Id.ToString("D"), RouteToolRecord.Shown(oldDomain, held), RouteToolRecord.Shown(domain, saved.Value.Route));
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
        if (c.Recording) c.Changed("update", RouteToolRecord.Entity, held.Id.ToString("D"), RouteToolRecord.Shown(domain, held), RouteToolRecord.Shown(domain, done.Value.Route));
        return done.Value.Route;
    }
}

[Tool]
public sealed class StageRouteDelete(IProxySettingsSource settings) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin) { Restore = typeof(RestoreStagedRoute) };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var held = (await c.Tx.QueryAsync($"select {ProxyStore.RouteColumns} from routes where id = $1 for update", ProxyStore.ReadRoute, c.Ct, c.In.Id)).FirstOrDefault();
        if (held is null) return Error.NotFound();
        if (held.MadeBy is not null) return Error.Conflict("route.made_by_app", "A route made by an app belongs to the app.");
        var domain = await RouteToolRules.DomainAsync(c.Tx, held.DomainId, c.Ct);
        if (domain is not null && RouteToolRules.Refused(await settings.ReadAsync(c.Ct), ProxyValidator.HostOf(domain, held), held.Kind) is { } locked) return locked;
        await c.Tx.QueryAsync(RouteInput.DeleteSql, r => r.GetInt64(0), c.Ct, (object)new[] { c.In.Id });
        await RouteToolRules.Staged(c.Tx, c.In.Id, c.Ct);
        c.Archive(RouteToolRecord.Entity, held.Id.ToString("D"), RouteToolRecord.Row(held));   // the base keeps the route and records the delete itself (TOOL-06); a page's call archives nothing
        return default(None);
    }
}

/// <summary>
/// Puts a route back that a tool deleted (TOOL-06): the person's own act on the page "what my AI did", with their session and their permission. The route comes back into the draft with its old id, checked as any route is;
/// nothing runs until the person applies. Refused when its domain is gone, when a route with that id exists again, or when another route took its host and path.
/// </summary>
[NoTool("puts back a route a tool deleted: only the person does that, from the page of what the AI did")]
public sealed class RestoreStagedRoute : Service<AiArchived, None>
{
    public override ServiceInfo Info => new(Op.Write, "proxy.write", Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<AiArchived> c)
    {
        if (c.In.Entity != RouteToolRecord.Entity || RouteToolRecord.Read(c.In.Json) is not { } row) return Error.Invalid("route.restore_unreadable", "The kept route cannot be read.");
        if (await RouteToolRules.DomainAsync(c.Tx, row.DomainId, c.Ct) is not { } domain) return Error.Conflict("route.restore_domain_gone", "The domain of this route is gone.");
        if ((await c.Tx.QueryAsync("select 1 from routes where id = $1", r => r.GetInt32(0), c.Ct, row.Id)).Count > 0) return Error.Conflict("route.restore_exists", "This route exists again.");
        var (route, error) = RouteInput.Build(row.Id, RouteToolRules.Request(new StageRouteIn(), row.DomainId, row), domain, null);
        if (error is not null) return error;
        var made = await CreateRoute.Insert(c.Tx, route!, c.Ct, row.Id);
        return made.Ok ? default(None) : made.Error!;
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
public sealed class ApplyStaged(ApplyRunner runner, ProxyStore data, RevisionStore revisions) : Service<ToolApplyIn, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);
    public static TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(30);

    protected override Error? Validate(ToolApplyIn input) =>
        string.IsNullOrWhiteSpace(input.Expect) ? Error.Invalid("apply.preview_required", "Look at the preview first.") : (input.Reason ?? "").Length > 200 ? Error.Invalid("invalid", "The reason is too long.") : null;

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<ToolApplyIn> c)
    {
        var snapshot = await data.SnapshotAsync(c.Ct);
        var changes = Changes.Compute(await revisions.LiveDataAsync(c.Ct), snapshot);
        if (changes.Count > RouteToolRules.MaxChanges) return Error.Conflict("apply.too_many", $"More than {RouteToolRules.MaxChanges} changes: apply fewer at once.");
        var key = c.Caller.SessionId.ToString();   // the id of the token
        if (await revisions.AppliedRecentlyAsync(key, Gap, c.Ct)) return Error.Conflict("apply.too_soon", "An apply by a tool at most every 30 seconds.");
        var started = await runner.StartToolAsync(c.UserId, c.Caller.Name, RouteToolHistory.Reason(changes, snapshot, "apply"), c.In.Expect, null, c.Ct);
        // stamped only when an apply really started: a refusal (a locked host, a stale digest) costs nothing
        if (started.Ok) await revisions.StampAppliedAsync(key, CancellationToken.None);
        return started;
    }
}

/// <summary>Back to the last good state: the plain applied revision before the one the live one was built on or restored from (see <see cref="RollbackTarget"/>), with the same guard and watch.</summary>
[Tool]
public sealed class RollbackToLastGood(ApplyRunner runner, RevisionStore revisions, ProxyStore data) : Service<None, ApplyStarted>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.apply", Area.Admin);

    protected override async ValueTask<Result<ApplyStarted>> Run(Call<None> c)
    {
        var live = await revisions.LiveAsync(c.Ct);
        if (live.RevisionId is not { } id || live.Adopt || await revisions.FindAsync(id, c.Ct) is not { } liveRevision) return Error.Conflict("rollback.none", "There is no earlier applied revision.");
        if (RollbackTarget.Pick(liveRevision, await revisions.AppliedAsync(50, c.Ct)) is not { } before) return Error.Conflict("rollback.none", "There is no earlier applied revision.");
        var changes = Changes.Compute(await revisions.LiveDataAsync(c.Ct), (await revisions.DataAsync(before, c.Ct)) ?? await data.SnapshotAsync(c.Ct));
        return await runner.StartToolAsync(c.UserId, c.Caller.Name, RouteToolHistory.Reason(changes, await revisions.DataAsync(before, c.Ct) ?? new Snapshot([], [], []), "rollback"), null, before, c.Ct);
    }
}
