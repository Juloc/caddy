using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Base.Core;

namespace Caddy.Proxy;

[JsonConverter(typeof(CamelEnumConverter<ApplyState>))]
public enum ApplyState { Applied, NoChanges, Rejected, RolledBack, Failed, Unknown }

/// <summary>How an apply ended. An error before anything was recorded (busy, no answer, drift to confirm, stale preview) is a plain <see cref="Error"/> instead.</summary>
public sealed record ApplyOutcome(ApplyState State, Guid? RevisionId, string? ErrorCode, string? Detail, IReadOnlyList<string> PendingHosts, IReadOnlyList<RevisionStep> Steps);

public sealed record ApplyRequest(Guid? ActorId, string ActorName, string Reason = "", string? ExpectDigest = null, bool AcceptDrift = false, bool Force = false,
    Snapshot? Snapshot = null, string Kind = "apply", Guid? RestoredFrom = null, Func<CancellationToken, Task>? AfterSealed = null,
    ProxySettings? Settings = null,
    Guid? ExpectLiveRevision = null,   // an apply built from a revision (the apply of an app): refused when another revision became live since (apply.stale_base)
    bool KeepSecretFiles = false,      // an apply of an app never rewrites the secret files: if they would change, it is refused (apply.secrets_changed)
    bool GuardLocked = false,          // the apply of a tool (ROUTE-TOOLS.md): refused when a locked host (proxy.lockedHosts) would differ from the live revision, or when none is set
    bool Watch = false);               // after the seal the locked hosts are probed for a while, and the apply rolls itself back when one stays red
    // an explicit snapshot and settings instead of today's tables: "back to this one" and the apply of an app (ARCHITECTURE.md, section 11)

/// <summary>
/// The steps of an apply (ARCHITECTURE.md, section 2): lock and read live, build, record, load, verify, seal, roll back. The only code that changes the proxy.
/// Every step is recorded; every failure is a state with a code, never an exception. "Nothing changed" means the proxy still serves what it served before.
/// </summary>
public sealed class ApplyEngine(IProxyGateway gateway, IApplyLock applyLock, ISnapshotSource snapshots, IProxySettingsSource settingsSource, ISecretFiles secrets, IRevisionStore revisions, TimeProvider? clock = null)
{
    public const int MaxProbedRoutes = 20;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>How long and how often the live config is read again after a load that gave no answer. Replaced in tests.</summary>
    public TimeSpan UnknownWindow { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan UnknownInterval { get; init; } = TimeSpan.FromSeconds(1);
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>The watch after the seal of a tool's apply: every <see cref="WatchInterval"/> for <see cref="WatchWindow"/>; <see cref="WatchRedRounds"/> red rounds in a row of one locked host (or of the canary) roll back. Replaced in tests.</summary>
    public TimeSpan WatchWindow { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan WatchInterval { get; init; } = TimeSpan.FromSeconds(5);
    public const int WatchRedRounds = 3;
    /// <summary>The error code a revision carries while its watch runs (its detail names the revision to go back to).</summary>
    public const string WatchingMark = "watching";

    private sealed class Steps
    {
        public readonly List<RevisionStep> List = [];
        private readonly TimeProvider _clock;
        public Steps(TimeProvider clock) => _clock = clock;
        public void Add(string name, string state, JsonNode? detail = null) => List.Add(new(List.Count + 1, name, state, detail, _clock.GetUtcNow()));
    }

    private static JsonObject Detail(params (string, object?)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs) o[k] = v is null ? null : JsonValue.Create(v);
        return o;
    }

    /// <summary>The proxy is right and the record is behind, or the proxy was never read: bring the record up to date. Called at start and at the start of every apply. True when it loaded a configuration (an interrupted watch was rolled back): what runs is then not what was read.</summary>
    public async Task<bool> ReconcileAsync(string liveJson, CancellationToken ct)
    {
        if (IsEmpty(liveJson)) return false;
        var digest = Canonical.Digest(Canonical.Normalize(liveJson));
        var live = await revisions.LiveAsync(ct);
        if (live.Digest == digest) return false;
        if (await revisions.FindUnfinishedAsync(digest, ct) is { } unfinished)
        {
            if (unfinished.ErrorCode == WatchingMark)
            {
                // a tool's apply was cut off in its watch (the process stopped): nobody knows the locked hosts still answer, so it goes back to the revision it came from
                return await RollBackInterruptedAsync(unfinished, ct);
            }
            // the proxy runs what that revision loaded, but nobody verified it (the apply was cut off): it is checked now, before it is called applied
            var data = await revisions.DataAsync(unfinished.Id, ct);
            var settings = await settingsSource.ReadAsync(ct);
            var problem = data is null ? ("verify.config_differs", "The data of the revision is gone.") : (await VerifyAsync(new ProxyConfig("", digest), data, settings, ct)).Failure;
            if (problem is { } p) await revisions.SetStateAsync(unfinished.Id, "failed", p.Item1, p.Item2, ct);
            else await revisions.SealAppliedAsync(unfinished.Id, digest, ct);
            return false;
        }
        if (live.RevisionId is null) await revisions.AdoptAsync(await snapshots.ReadAsync(ct), Canonical.Normalize(liveJson), digest, ct);
        return false;
    }

    /// <summary>
    /// The reconcile of the start-up, under the apply lock like every step that may load or change the record. False when the proxy did not answer (the caller tries again);
    /// true when the record was brought up to date, or when an apply holds the lock (it reconciles at its own start).
    /// </summary>
    public async Task<bool> ReconcileAtStartAsync(CancellationToken ct)
    {
        await using var held = await applyLock.TryAcquireAsync(ct);
        if (held is null) return true;
        var read = await gateway.ReadConfigAsync(ct);
        if (!read.Ok) return false;
        await ReconcileAsync(read.Value, ct);
        return true;
    }

    private async Task<bool> RollBackInterruptedAsync(Revision interrupted, CancellationToken ct)
    {
        const string code = "watch.interrupted";
        var before = Guid.TryParse(interrupted.ErrorDetail, out var id) ? id : (Guid?)null;
        var config = before is { } b ? await revisions.ConfigAsync(b, ct) : null;
        if (config is null || (await settingsSource.ReadAsync(ct)) is not { } settings) { await revisions.SetStateAsync(interrupted.Id, "failed", code, "The apply was cut off in its watch and the earlier configuration is gone.", ct); return false; }
        var normal = Canonical.Normalize(config);
        var load = await gateway.LoadAsync(normal, false, ct, settings.AdminSocket);
        var ok = load.Outcome == LoadOutcome.Loaded && await gateway.ReadConfigAsync(ct, settings.AdminSocket) is { Ok: true } again && Canonical.Digest(Canonical.Normalize(again.Value)) == Canonical.Digest(normal) && (!ConfigBuilder.HasCanary(normal) || await gateway.CanaryAsync(settings, ct));
        // the live pointer never moved (the watch comes before the seal), so the earlier revision is still the live one: no seal, which would also clear what a tool staged
        if (ok) await revisions.SetStateAsync(interrupted.Id, "rolled_back", code, "The apply was cut off in its watch and was rolled back.", ct);
        else await revisions.SetStateAsync(interrupted.Id, "failed", code, "The apply was cut off in its watch and the rollback failed.", ct);
        return true;
    }

    /// <summary>No configuration, or only the admin block (what a proxy runs that this app rolled back to from nothing, or a new Caddy without its saved state): there is nothing foreign to adopt.</summary>
    public static bool IsEmpty(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null") return true;
        try { return JsonNode.Parse(json) is JsonObject o && o.All(p => p.Key == "admin"); } catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>The longest an apply may run once it has the lock. Its steps never follow the request that started it: a closed tab must not leave a load without its verify and its rollback.</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>The rollback has a budget of its own, not what is left of <see cref="MaxDuration"/>.</summary>
    public TimeSpan RollbackBudget { get; init; } = TimeSpan.FromSeconds(45);

    private int _applying; private long _version;
    /// <summary>The engine's own state, in memory, for the live streams: an apply is running now; and a number that rises whenever one started or ended.</summary>
    public bool Applying => Volatile.Read(ref _applying) > 0;
    public long Version => Interlocked.Read(ref _version);

    public async Task<Result<ApplyOutcome>> ApplyAsync(ApplyRequest req, CancellationToken requestToken)
    {
        Interlocked.Increment(ref _applying); Interlocked.Increment(ref _version);
        try { return await ApplyCoreAsync(req, requestToken); }
        finally { Interlocked.Decrement(ref _applying); Interlocked.Increment(ref _version); }
    }

    private async Task<Result<ApplyOutcome>> ApplyCoreAsync(ApplyRequest req, CancellationToken requestToken)
    {
        await using var held = await applyLock.TryAcquireAsync(requestToken);
        if (held is null) return Error.Conflict("apply.busy", "Another apply is running.");
        using var own = new CancellationTokenSource(MaxDuration);
        var ct = own.Token;
        var steps = new Steps(_clock);
        steps.Add("lock", "ok");

        // the settings first: the gateway takes the admin socket from them for every call of this apply, so no step reads the database again after the load
        // settings handed in (an apply built from a revision) carry the gateways as they were then: the addresses of this machine are read now
        var settings = req.Settings is { } given ? given with { Gateways = await settingsSource.GatewaysAsync(ct) } : await settingsSource.ReadAsync(ct);
        // 0 read live, compare with the record
        var read = await gateway.ReadConfigAsync(ct, settings.AdminSocket);
        if (!read.Ok) return new Error(ErrorKind.Failed, "proxy.unreachable", "The proxy does not answer.");
        var liveJson = read.Value;
        // the reconcile may roll an interrupted watch back: then what runs is not what was read, and everything below must go by what runs now
        if (await ReconcileAsync(liveJson, ct))
        {
            read = await gateway.ReadConfigAsync(ct, settings.AdminSocket);
            if (!read.Ok) return new Error(ErrorKind.Failed, "proxy.unreachable", "The proxy does not answer.");
            liveJson = read.Value;
        }
        var liveEmpty = IsEmpty(liveJson);
        var liveCanonical = liveEmpty ? "null" : Canonical.Normalize(liveJson);
        var liveDigest = Canonical.Digest(liveCanonical);
        var recorded = await revisions.LiveAsync(ct);
        // built from a revision that is not the live one any more (the owner's apply sealed in between): it would silently take that apply back
        if (req.ExpectLiveRevision is { } expectLive && recorded.RevisionId != expectLive) return Error.Conflict("apply.stale_base", "Another revision became live while this one was built.");
        // the first apply after the first read of a foreign proxy replaces everything that is there: it asks, like a change by hand
        var drift = !liveEmpty && (recorded.Digest is not null && recorded.Digest != liveDigest || recorded.Adopt);
        steps.Add("read_live", "ok", Detail(("digest", liveDigest), ("drift", drift)));
        if (drift && !req.AcceptDrift) return Error.Conflict("apply.drift", "The running configuration is not the one this app applied last.");

        // 1 build
        var readAt = _clock.GetUtcNow();   // who made a change noted from now on still waits after the seal
        var data = req.Snapshot ?? await snapshots.ReadAsync(ct);
        settings = await settingsSource.WithAppAliasesAsync(settings, data.Routes, ct);   // what these routes reach today
        // what this revision changes against the one that is live now: kept with it, so the history can say it in words later
        var changes = Changes.Compute(recorded.RevisionId is { } liveId && !recorded.Adopt ? await revisions.DataAsync(liveId, ct) : null, data);
        var built = ConfigBuilder.Build(data, settings);
        if (!built.Ok)
        {
            steps.Add("build", "failed", Detail(("code", built.Error!.Code)));
            var rejected = await revisions.InsertAsync(new(req.ActorId, req.ActorName, req.Reason, req.Kind, req.RestoredFrom, data, null, "", "rejected", "build.invalid", JsonSerializer.Serialize(built.Error.Fields), changes, settings), ct);
            await revisions.AddStepsAsync(rejected.Id, steps.List, ct);
            return built.Error;
        }
        var candidate = built.Value;
        steps.Add("build", "ok", Detail(("digest", candidate.Digest)));
        if (req.GuardLocked)
        {
            // before anything is recorded or loaded: the hosts the owner reaches the server through are never changed by a tool
            var locked = LockedRoutes.Hosts(settings);
            if (locked.Count == 0) return Error.Conflict("apply.no_locked_hosts", "No locked hosts are set (proxy.lockedHosts): a tool does not apply without them.");
            var liveData = recorded.RevisionId is { } liveRev && !recorded.Adopt ? await revisions.DataAsync(liveRev, ct) : null;
            if (liveData is null) return Error.Conflict("apply.locked_unknown", "The live revision is not known, so the locked hosts cannot be compared.");
            if (LockedRoutes.Differences(liveData, data, settings) is { Count: > 0 } moved) return Error.Conflict("apply.locked", "A locked host would change: " + string.Join(", ", moved));
        }
        if (req.ExpectDigest is not null && req.ExpectDigest != ConfigBuilder.ExpectDigest(data, settings, candidate.Digest)) return Error.Conflict("apply.changed_since_preview", "The data changed after the preview.");
        // the secret files come first: a changed secret does not change the document, but the module reads its files only when a load happens
        var written = await secrets.SyncAsync(data, settings, ct, req.KeepSecretFiles);
        if (!written.Ok && written.Error!.Code == "secrets.would_change") return Error.Conflict("apply.secrets_changed", "The secret files are not what the live revision used: only the owner's apply may change them.");
        if (!written.Ok)
        {
            steps.Add("secrets", "failed", Detail(("code", written.Error!.Code)));
            var refused = await revisions.InsertAsync(new(req.ActorId, req.ActorName, req.Reason, req.Kind, req.RestoredFrom, data, candidate.Json, candidate.Digest, "rejected", written.Error.Code, written.Error.Message, changes, settings), ct);
            await revisions.AddStepsAsync(refused.Id, steps.List, ct);
            return new ApplyOutcome(ApplyState.Rejected, refused.Id, written.Error.Code, written.Error.Message, [], steps.List);
        }
        var sync = written.Value;
        steps.Add("secrets", "ok", Detail(("changed", sync.Changed)));
        if (candidate.Digest == liveDigest && !req.Force && !sync.Changed) return new ApplyOutcome(ApplyState.NoChanges, null, null, null, [], steps.List);

        // 2 record
        var revision = await revisions.InsertAsync(new(req.ActorId, req.ActorName, req.Reason, req.Kind, req.RestoredFrom, data, candidate.Json, candidate.Digest, "applying", null, null, changes, settings), ct);
        steps.Add("record", "ok");
        async Task<ApplyOutcome> End(ApplyState state, string? code, string? detail, IReadOnlyList<string>? pending = null)
        {
            await revisions.AddStepsAsync(revision.Id, steps.List, CancellationToken.None);
            return new ApplyOutcome(state, revision.Id, code, detail, pending ?? [], steps.List);
        }
        async Task Finish(string state, string? code, string? detail) => await revisions.SetStateAsync(revision.Id, state, code, detail, CancellationToken.None);

        // 3 load
        var load = await gateway.LoadAsync(candidate.Json, req.Force || sync.Changed, ct, settings.AdminSocket);
        if (load.Outcome == LoadOutcome.Unknown && candidate.Digest == liveDigest)
        {
            // a forced reload of the same document: looking at the live config cannot tell whether the load happened (it reads the same either way), so the load is repeated once
            steps.Add("load", "retry", Detail(("message", load.Message)));
            load = await gateway.LoadAsync(candidate.Json, true, ct, settings.AdminSocket);
            if (load.Outcome == LoadOutcome.Unknown)
            {
                steps.Add("load", "failed", Detail(("outcome", "unknown")));
                await Finish("unknown", "proxy.unknown", "The reload got no answer, twice.");
                return await End(ApplyState.Unknown, "proxy.unknown", "The live configuration is not known.");
            }
        }
        if (load.Outcome == LoadOutcome.Rejected)
        {
            steps.Add("load", "failed", Detail(("message", load.Message)));
            await sync.Restore(CancellationToken.None);   // the running configuration names the files it named before
            await Finish("rejected", "proxy.rejected", load.Message);
            return await End(ApplyState.Rejected, "proxy.rejected", load.Message);
        }
        if (load.Outcome == LoadOutcome.Unknown)
        {
            // 3b: the call timed out or the socket dropped: look again, never assume
            var seen = await WaitForOutcomeAsync(candidate.Digest, liveDigest, settings.AdminSocket, ct);
            steps.Add("load", seen == Seen.Candidate ? "ok" : "failed", Detail(("outcome", seen.ToString())));
            if (seen == Seen.Old) { await sync.Restore(CancellationToken.None); await Finish("rejected", "proxy.rejected", "The load was not applied."); return await End(ApplyState.Rejected, "proxy.rejected", "The load did not take effect."); }
            if (seen == Seen.Nothing) { await Finish("unknown", "proxy.unknown", "The live configuration could not be read."); return await End(ApplyState.Unknown, "proxy.unknown", "The live configuration is not known."); }
        }
        else steps.Add("load", "ok");

        // what runs now, to go back to: the state before this load
        var back = liveEmpty ? Canonical.Write(new JsonObject { ["admin"] = new JsonObject { ["listen"] = settings.AdminListen } }) : liveCanonical;
        var backDigest = liveEmpty ? Canonical.Digest(back) : liveDigest;
        // the way back runs on its own short budget: a verify or a watch that used up the apply's time, or threw, must not take the rollback with it
        async Task<(bool Restored, string? Message)> RollBack()
        {
            using var budget = new CancellationTokenSource(RollbackBudget);
            var rt = budget.Token;
            var restore = await gateway.LoadAsync(back, false, rt, settings.AdminSocket);
            var restored = restore.Outcome == LoadOutcome.Loaded
                && await gateway.ReadConfigAsync(rt, settings.AdminSocket) is { Ok: true } again && again.Value.Trim() != "null" && Canonical.Digest(Canonical.Normalize(again.Value)) == backDigest
                && (!ConfigBuilder.HasCanary(back) || await gateway.CanaryAsync(settings, rt));   // a configuration without the canary (nothing before the first apply) cannot be asked for it
            return (restored, restore.Message);
        }
        // 4 verify, then the watch of a tool's apply. Whatever goes wrong in here, an error included, ends in the rollback below.
        // The watch comes BEFORE the seal: until the window has passed the revision stays "applying" (marked "watching", with the revision to go back to), so a process that dies
        // in the window leaves a revision the next start rolls back (ReconcileAsync), and a probe that throws is a red round. The live pointer moves only when the window passed.
        VerifyResult problem; string? failCode = null, failDetail = null;
        try
        {
            problem = await VerifyAsync(candidate, data, settings, ct);
            if (problem.Failure is { } f) { failCode = f.Code; failDetail = f.Detail; steps.Add("verify", "failed", Detail(("code", f.Code), ("detail", f.Detail))); }
            else
            {
                steps.Add("verify", "ok", Detail(("pending", problem.Pending.Count)));
                if (req.Watch && LockedRoutes.Hosts(settings) is { Count: > 0 } watched)
                {
                    await revisions.SetStateAsync(revision.Id, "applying", WatchingMark, recorded.RevisionId?.ToString() ?? "", CancellationToken.None);
                    if (await WatchAsync(settings, watched, ct) is { } bad) { failCode = "watch.host_down"; failDetail = bad; steps.Add("watch", "failed", Detail(("host", bad))); }
                    else steps.Add("watch", "ok");
                }
            }
        }
        catch (Exception e)
        {
            problem = new(("verify.error", e.Message), []);
            failCode = "verify.error"; failDetail = e.Message;
            steps.Add("verify", "failed", Detail(("code", failCode), ("detail", failDetail)));
        }
        if (failCode is null)
        {
            // 5 seal
            try
            {
                await revisions.SealAppliedAsync(revision.Id, candidate.Digest, CancellationToken.None, readAt);
                steps.Add("seal", "ok");
                await sync.CommitStale(CancellationToken.None);   // only now are the files nobody names any more deleted
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // the proxy is right and the record is behind: the next start or apply reads the live config and finishes this revision (section 2, step 5)
                steps.Add("seal", "failed", Detail(("message", e.Message)));
            }
            if (req.AfterSealed is { } after)
            {
                try { await after(CancellationToken.None); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // the proxy runs the change but what had to follow (for example the tables of "back to this one") did not: said, not hidden
                    steps.Add("after", "failed", Detail(("message", e.Message)));
                    return await End(ApplyState.Applied, "apply.after_failed", e.Message, problem.Pending);
                }
            }
            return await End(ApplyState.Applied, null, null, problem.Pending);
        }

        // 6 roll back to exactly what ran before
        var (ok, why) = await RollBack();
        if (ok)
        {
            steps.Add("rollback", "ok");
            await sync.Restore(CancellationToken.None);
            await Finish("rolled_back", failCode, failDetail);   // the live pointer never moved: the old revision is still the live one
            return await End(ApplyState.RolledBack, failCode, failDetail);
        }
        steps.Add("rollback", "failed", Detail(("message", why)));
        await Finish("failed", "rollback.failed", failDetail);
        return await End(ApplyState.Failed, "rollback.failed", failDetail);
    }

    /// <summary>
    /// The watch of a tool's apply: the locked hosts (and the canary) are asked every interval for the window. Returns the first host that was red for <see cref="WatchRedRounds"/> rounds in a row ("canary" for the canary), or null.
    /// Red = no handshake or a 5xx (a sign-in redirect is fine). One red round is a restarting upstream, three are a cut-off.
    /// </summary>
    private async Task<string?> WatchAsync(ProxySettings settings, IReadOnlyCollection<string> hosts, CancellationToken ct)
    {
        var rounds = Math.Max(1, (int)(WatchWindow / (WatchInterval <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : WatchInterval)));
        var red = new Dictionary<string, int>();
        for (var i = 0; i < rounds; i++)
        {
            if (i > 0) await Delay(WatchInterval, ct);
            foreach (var host in hosts.Append("canary"))
            {
                bool green;
                try
                {
                    if (host == "canary") green = await gateway.CanaryAsync(settings, ct);
                    else { var p = await gateway.ProbeAsync(settings, host, "/", ct); green = p.Handshake && p.Status is { } st && st < 500; }
                }
                catch (Exception e) when (e is not OperationCanceledException) { green = false; }   // a probe that throws is a host that does not answer
                red[host] = green ? 0 : red.GetValueOrDefault(host) + 1;
                if (red[host] >= WatchRedRounds) return host;
            }
        }
        return null;
    }

    private enum Seen { Candidate, Old, Nothing }

    private async Task<Seen> WaitForOutcomeAsync(string candidateDigest, string oldDigest, string adminSocket, CancellationToken ct)
    {
        var end = _clock.GetUtcNow() + UnknownWindow;
        while (true)
        {
            var read = await gateway.ReadConfigAsync(ct, adminSocket);
            if (read.Ok)
            {
                var digest = Canonical.Digest(IsEmpty(read.Value) ? "null" : Canonical.Normalize(read.Value));
                if (digest == candidateDigest) return Seen.Candidate;
                if (digest == oldDigest) return Seen.Old;
            }
            if (_clock.GetUtcNow() >= end) return Seen.Nothing;
            await Delay(UnknownInterval, ct);
        }
    }

    private sealed record VerifyResult((string Code, string Detail)? Failure, IReadOnlyList<string> Pending);

    /// <summary>
    /// (a) the live config is the candidate, (b) the canary answers, (c) redirect and fixed-answer routes answer as built, when a handshake was possible.
    /// A certificate that is still being ordered is "pending" and never causes a rollback; a stopped upstream is not a configuration error either.
    /// </summary>
    private async Task<VerifyResult> VerifyAsync(ProxyConfig candidate, Snapshot data, ProxySettings settings, CancellationToken ct)
    {
        var read = await gateway.ReadConfigAsync(ct, settings.AdminSocket);
        if (!read.Ok || IsEmpty(read.Value) || Canonical.Digest(Canonical.Normalize(read.Value)) != candidate.Digest)
            return new(("verify.config_differs", "The proxy does not run the configuration that was loaded."), []);
        if (!await gateway.CanaryAsync(settings, ct))
            return new(("verify.canary", "The proxy does not answer its canary."), []);
        if (settings.CanaryHost is { Length: > 0 } own)
        {
            var health = await gateway.ProbeAsync(settings, own, "/api/health", ct);
            if (health.Handshake && health.Status != 200) return new(("verify.own_host", own), []);
        }

        var domains = data.Domains.ToDictionary(d => d.Id);
        var pending = new List<string>();
        // every protected route first and without a limit (a protection that does not hold is the worst failure), then up to 20 redirects and fixed answers
        var live = data.Routes.Where(r => r.Enabled && domains.TryGetValue(r.DomainId, out var dd) && dd.Enabled).ToList();
        foreach (var r in live.Where(r => r.Protected).Concat(live.Where(r => !r.Protected && r.Kind is RouteKinds.Redirect or RouteKinds.Answer).Take(MaxProbedRoutes)))
        {
            var d = domains[r.DomainId];
            var host = ProxyValidator.IsWildcardLabel(r.Label) ? ProxyValidator.HostOf(d, r with { Label = r.Label.Replace("*", "probe") }) : ProxyValidator.HostOf(d, r);
            var path = r.PathPrefix;
            var probe = await gateway.ProbeAsync(settings, host, path, ct);
            if (!probe.Handshake) { pending.Add(host); continue; }
            if (r.Protected)
            {
                // without a gate session a protected route sends the browser to sign in at the app, whatever it is behind
                if (probe.Status != 302 || probe.Location is not { } to || settings.AppUrl is null || !to.StartsWith(settings.AppUrl + "/gate", StringComparison.Ordinal))
                    return new(("verify.route", $"{host}: protected, but {probe.Status} {probe.Location}"), pending);
            }
            else if (r.Kind == RouteKinds.Answer)
            {
                if (probe.Status != r.AnswerStatus) return new(("verify.route", $"{host}: status {probe.Status}, expected {r.AnswerStatus}"), pending);
            }
            else
            {
                var expectedStatus = r.RedirectPermanent ? 301 : 302;
                var expectedLocation = r.RedirectTarget!.Replace("{uri}", path, StringComparison.Ordinal);
                if (probe.Status != expectedStatus || probe.Location != expectedLocation)
                    return new(("verify.route", $"{host}: {probe.Status} {probe.Location}, expected {expectedStatus} {expectedLocation}"), pending);
            }
        }
        return new(null, pending);
    }
}
