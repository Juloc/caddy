using Base.Core;
using Caddy.Proxy;

namespace Caddy;

/// <summary>The steps of the apply services that are not an endpoint's own (moved as they were from the 0.x endpoints).</summary>
internal static class ApplyLogic
{
    /// <summary>The preview as 0.x had it: the plan and what only the proxy says, together (the JSON address of scripts keeps it).</summary>
    public static async Task<Result<PreviewResult>> PreviewAsync(Snapshot snapshot, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, CancellationToken ct)
    {
        var plan = await PlanAsync(snapshot, revisions, settingsSource, ct);
        if (!plan.Ok) return plan.Error!;
        var live = await LiveAsync(snapshot, revisions, gateway, settingsSource, ct);
        if (!live.Ok) return live.Error!;
        return new PreviewResult(plan.Value.Digest, plan.Value.Changes, plan.Value.Warnings, live.Value.Diff, live.Value.Drift, live.Value.LiveReadable, live.Value.LiveEmpty);
    }

    /// <summary>What an apply would do, from the data alone: it builds the document (so a wrong entry is found here, with every wrong field) but asks the proxy nothing, so a page can show it at once.</summary>
    public static async Task<Result<ApplyPlan>> PlanAsync(Snapshot snapshot, RevisionStore revisions, IProxySettingsSource settingsSource, CancellationToken ct) =>
        Plan(snapshot, await BuildSettingsAsync(snapshot, settingsSource, ct), await revisions.LiveDataAsync(ct));

    /// <summary>The settings a build of this data takes, as the apply does: with the app's other names among its targets. Looked up here and not with every read of the settings, which the gate does for every request.</summary>
    public static async Task<ProxySettings> BuildSettingsAsync(Snapshot snapshot, IProxySettingsSource settingsSource, CancellationToken ct) =>
        await settingsSource.WithAppAliasesAsync(await settingsSource.ReadAsync(ct), snapshot.Routes, ct);

    /// <summary>The plan from what a service read already over the request's connection.</summary>
    public static Result<ApplyPlan> Plan(Snapshot snapshot, ProxySettings settings, Snapshot? before)
    {
        var built = BuildCache.Build(snapshot, settings);
        if (!built.Ok) return built.Error!;
        return new ApplyPlan(ConfigBuilder.ExpectDigest(snapshot, settings, built.Value.Digest), Changes.Compute(before, snapshot), Changes.Warnings(before, snapshot), Opened: Reachability.Openings(before, snapshot));
    }

    /// <summary>What only the proxy can say (one read of its live configuration): whether it answers, whether it runs something other than the last apply left, whether it runs nothing, and the technical change.</summary>
    public static async Task<Result<ApplyLive>> LiveAsync(Snapshot snapshot, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, CancellationToken ct) =>
        await LiveAsync(snapshot, await BuildSettingsAsync(snapshot, settingsSource, ct), await revisions.LiveAsync(ct), gateway, ct);

    /// <summary>The same with the settings and the live state read already.</summary>
    public static async Task<Result<ApplyLive>> LiveAsync(Snapshot snapshot, ProxySettings settings, LiveState live, IProxyGateway gateway, CancellationToken ct)
    {
        var built = BuildCache.Build(snapshot, settings);
        if (!built.Ok) return built.Error!;
        var read = await gateway.ReadConfigAsync(ct);
        var liveJson = read.Ok && read.Value.Trim() != "null" ? Canonical.Normalize(read.Value) : "null";
        var drift = read.Ok && liveJson != "null" && (live.Digest is not null && Canonical.Digest(liveJson) != live.Digest || live.Adopt);
        var diff = Changes.LineDiff(liveJson == "null" ? "" : Changes.Pretty(liveJson), BuildCache.Pretty(built.Value));
        return new ApplyLive(read.Ok, drift, ProxyStatusService.LiveEmpty(read, live.Digest), diff);
    }

    /// <summary>
    /// The wanted state of "back to this one": the data of that revision, but with the providers as they are now (an old address must not return and get today's
    /// secret), and only when every provider it names still exists.
    /// </summary>
    public static async Task<Result<Snapshot>> BackToData(Guid id, RevisionStore revisions, ProxyStore store, CancellationToken ct)
    {
        if (await revisions.FindAsync(id, ct) is null || await revisions.DataAsync(id, ct) is not { } old) return Error.NotFound();
        return ProxyStore.BackTo(await store.SnapshotAsync(ct), old, await store.DisabledGrantsAsync(ct), await store.SignInChoicesAsync(ct));
    }
}
