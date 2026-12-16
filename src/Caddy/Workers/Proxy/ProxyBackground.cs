using Microsoft.Extensions.Hosting;

namespace Caddy.Proxy;

/// <summary>
/// Once, at start: read the live configuration and bring the record up to date (a revision that was loaded but not sealed becomes applied; a running proxy
/// that was never read is adopted), under the apply lock, and again until the proxy answers. Later applies reconcile at their own start. Only a cut-off watch
/// makes it load (it goes back to the earlier revision); otherwise it never changes the proxy.
/// </summary>
public sealed class ProxyBackground(ApplyEngine engine, ILogger<ProxyBackground> log, IRevisionStore? revisions = null, ConfigFreshness? freshness = null, IProxySettingsSource? settings = null, CertificateService? certificates = null, ISnapshotSource? snapshots = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // the database or the proxy may still be starting: tried again every few seconds until the proxy answers (every apply reconciles on its own as well)
        for (var attempt = 1; !stop.IsCancellationRequested; attempt++)
        {
            try
            {
                if (await engine.ReconcileAtStartAsync(stop)) { await ApplyBootAsync(stop); await CheckFreshnessAsync(stop); await CatchUpGatewaysAsync(stop); return; }
                log.LogWarning("The proxy does not answer yet (try {Attempt})", attempt);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "The first read of the proxy failed (try {Attempt})", attempt);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stop);
        }
    }

    /// <summary>
    /// The first start from JulOS (ARCHITECTURE.md, section 16): with a boot upstream set (or the boot routes made), nothing applied or adopted yet and no domain of the owner's, the tables as they are (empty) are applied once, so that a visit by IP address leads to the upstream. Never changes a proxy that
    /// has been configured. True when it applied. Public so a test can run it.
    /// </summary>
    public async Task<bool> ApplyBootAsync(CancellationToken stop)
    {
        if (revisions is null || settings is null || snapshots is null) return false;
        try
        {
            var boot = (await settings.ReadAsync(stop)).BootUpstream;
            if ((await revisions.LiveAsync(stop)).RevisionId is not null) return false;
            // no domain of the owner's, and something to serve: the catch-all upstream, or the .local names of CADDY_BOOT_ROUTES
            var domains = (await snapshots.ReadAsync(stop)).Domains;
            if (domains.Any(d => !ProxyValidator.IsLocalName(d.Name)) || boot is null && domains.Count == 0) return false;
            var code = RevisionReason.Code(RevisionReason.Boot);
            var result = await engine.ApplyAsync(new ApplyRequest(null, code, code, AfterSealed: _ => { certificates?.Trigger(); return Task.CompletedTask; }), stop);
            if (result.Ok && result.Value.State is ApplyState.Applied or ApplyState.NoChanges) return true;
            log.LogWarning("The first apply for the boot upstream did not succeed: {Code}", result.Ok ? result.Value.ErrorCode : result.Error!.Code);
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The first apply for the boot upstream failed");
            return false;
        }
    }

    /// <summary>After an app update the builder may write another document for the same data (a new log, say): found once here, shown on the overview as "apply to take it over" (<see cref="ConfigFreshness"/>). Never changes the proxy.</summary>
    private async Task CheckFreshnessAsync(CancellationToken stop)
    {
        if (revisions is null || freshness is null) return;
        try
        {
            var live = await revisions.LiveAsync(stop);
            if (live.RevisionId is not { } id || live.Adopt || live.Digest is not { } digest) return;
            var behind = ConfigFreshness.Compare(await revisions.DataAsync(id, stop), await revisions.SettingsAsync(id, stop), digest);
            if (behind is { } b) freshness.Set(digest, b);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "Could not tell whether the proxy runs the newest form of the configuration"); }
    }

    /// <summary>
    /// The gateway addresses are facts of this machine (ARCHITECTURE.md, section 13). When the live revision was built with other ones than the current (found at start plus the setting), one apply of the live revision's data and settings with the current gateways brings them into the
    /// running configuration: the same routes, a history line "Gateway addresses updated", through the ordinary apply with all its checks (when the document would not change, nothing is loaded and no line is made). When it fails, the proxy keeps what it runs and the failure is logged like the other automatic applies. Public so a test can run it.
    /// </summary>
    public async Task<GatewayCatchUp> CatchUpGatewaysAsync(CancellationToken stop)
    {
        if (revisions is null || settings is null) return GatewayCatchUp.NotNeeded;
        try
        {
            var live = await revisions.LiveAsync(stop);
            if (live.RevisionId is not { } id || live.Adopt) return GatewayCatchUp.NotNeeded;
            var stored = await revisions.SettingsAsync(id, stop);
            var data = await revisions.DataAsync(id, stop);
            if (stored is null || data is null) return GatewayCatchUp.NotNeeded;
            var current = await settings.GatewaysAsync(stop);
            if (!GatewayEntries.Differs(stored.Gateways, current)) return GatewayCatchUp.NotNeeded;
            var code = RevisionReason.Code(RevisionReason.Gateways);
            var result = await engine.ApplyAsync(new ApplyRequest(null, code, code, Snapshot: data, Kind: "gateways", Settings: stored with { Gateways = current },
                AfterSealed: _ => { certificates?.Trigger(); return Task.CompletedTask; }, ExpectLiveRevision: live.RevisionId, KeepSecretFiles: true), stop);
            if (!result.Ok) { log.LogWarning("The apply of the gateway addresses did not start: {Code}", result.Error!.Code); return GatewayCatchUp.Failed; }
            if (result.Value.State is ApplyState.Applied or ApplyState.NoChanges) return GatewayCatchUp.Applied;
            log.LogWarning("The apply of the gateway addresses ended as {State}: {Code}", result.Value.State, result.Value.ErrorCode);
            return GatewayCatchUp.Failed;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The apply of the gateway addresses failed");
            return GatewayCatchUp.Failed;
        }
    }
}

public enum GatewayCatchUp { NotNeeded, Applied, Failed }
