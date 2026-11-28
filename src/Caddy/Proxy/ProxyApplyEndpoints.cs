using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Proxy;

public sealed record ApplyRequestBody(string? Expect, bool? AcceptDrift, string? Reason);
public sealed record BackToBody(string? Expect, bool? AcceptDrift, string? Reason);

public sealed record ProxyStatusPlus(ProxyStatus Status, int Routes, int Domains, int AppRoutes = 0);
public sealed record ProxyStatus(bool Reachable, Guid? LiveRevisionId, DateTimeOffset? AppliedAt, int PendingChanges, bool Drift, string Banner, IReadOnlyList<Change> Changes, CertificateSummary Certificates, int DdnsTrouble);
public sealed record PreviewResult(string Digest, IReadOnlyList<Change> Changes, IReadOnlyList<Warning> Warnings, IReadOnlyList<DiffLine> Diff, bool Drift, bool LiveReadable, bool LiveEmpty = false);
public sealed record RevisionView(Revision Revision, IReadOnlyList<RevisionStep> Steps);

/// <summary>The status of the proxy (what the page "Overview" shows): the live configuration, the record, what waits, certificates, DDNS. Several queries and one call to the proxy.</summary>
public sealed class ProxyStatusService(ProxyStore data, RevisionStore revisions, IProxyGateway gateway, CertificateService certificates, Caddy.Dns.DdnsRunner ddns)
{
    public async Task<ProxyStatusPlus> ComputeAsync(CancellationToken ct)
    {
        var read = await gateway.ReadConfigAsync(ct);
        var live = await revisions.LiveAsync(ct);
        var liveData = await revisions.LiveDataAsync(ct);
        var current = await data.SnapshotAsync(ct);
        var drift = read.Ok && live.Digest is not null && !(read.Value.Trim() == "null") && Canonical.Digest(Canonical.Normalize(read.Value)) != live.Digest;
        var latest = (await revisions.ListAsync(new PageRequest(1, null), ct)).Items.FirstOrDefault();
        var banner = Banner(latest?.State, LiveEmpty(read, live.Digest));
        var applied = live.RevisionId is { } id ? (await revisions.FindAsync(id, ct))?.AppliedAt : null;
        var changes = Changes.Compute(liveData, current);
        var status = new ProxyStatus(read.Ok, live.RevisionId, applied, changes.Count, drift, banner, changes, await certificates.SummaryAsync(ct), (await ddns.JobsAsync(ct)).Count(j => j.State is "uncertain" or "flapping" or "stopped" or "changed_elsewhere" or "error"));
        return new ProxyStatusPlus(status, current.Routes.Count, current.Domains.Count, current.Routes.Count(r => r.MadeBy is not null));
    }

    /// <summary>The proxy answers but runs nothing although a revision is live: a new Caddy without its saved state (a move, a lost volume). Not drift (nothing foreign
    /// runs), but nothing is served either: the overview says so and offers to load the live revision again (found when the owner's server moved, 2026-11-28).</summary>
    public static bool LiveEmpty(Result<string> read, string? liveDigest) => read.Ok && liveDigest is not null && ApplyEngine.IsEmpty(read.Value);

    /// <summary>The state the overview shows above everything: a failed or unknown apply first, then an empty proxy.</summary>
    public static string Banner(string? latestState, bool liveEmpty) => latestState switch { "failed" => "failed", "unknown" => "unknown", _ => liveEmpty ? "empty" : "none" };
}

/// <summary>
/// Status, preview, apply and the history of applies. Reading needs a session; everything that can change the proxy needs the administrator (SEC-03).
/// A preview has no side effect; an apply runs the steps of section 2 and answers with how it ended (the state is in the body, not in the HTTP status).
/// </summary>
internal static class ProxyApplyEndpoints
{
    public static void MapProxyApply(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/proxy/status", async (ProxyStatusService status, HttpContext ctx) => (await status.ComputeAsync(ctx.RequestAborted)).Status);

        app.MapPost("/api/proxy/preview", async (ProxyStore data, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, HttpContext ctx) =>
            await Preview(await data.SnapshotAsync(ctx.RequestAborted), revisions, gateway, settingsSource, ctx.RequestAborted)
        ).RequireRole(Roles.Admin);   // a preview changes nothing, but it shows the whole live configuration

        app.MapPost("/api/proxy/apply", async (ApplyRequestBody body, ApplyEngine engine, CertificateService certificates, HttpContext ctx) =>
        {
            var who = ctx.Person();
            var reason = (body.Reason ?? "").Trim();
            if (reason.Length > 500) return new Validator().Also(v => v.Fail("reason", Validator.TooLong)).Error!.ToHttp();
            var result = await engine.ApplyAsync(new ApplyRequest(who.UserId, who.UserName, reason, body.Expect, body.AcceptDrift ?? false, AfterSealed: _ => { certificates.Trigger(); return Task.CompletedTask; }), ctx.RequestAborted);
            return result.ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/certificates", async (CertificateService certificates, HttpContext ctx) => new { items = await certificates.ListAsync(ctx.RequestAborted) });

        app.MapPost("/api/certificates/check", async (CertificateService certificates, HttpContext ctx) =>
        {
            await certificates.CheckAllAsync(ctx.RequestAborted);
            return Results.Ok(new { items = await certificates.ListAsync(ctx.RequestAborted) });
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/revisions", async (int? limit, string? cursor, RevisionStore revisions, HttpContext ctx) =>
            await revisions.ListAsync(PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapGet("/api/revisions/{id:guid}", async (Guid id, RevisionStore revisions, HttpContext ctx) =>
            await revisions.FindAsync(id, ctx.RequestAborted) is { } r ? Results.Ok(new RevisionView(r, await revisions.StepsAsync(id, ctx.RequestAborted))) : Error.NotFound().ToHttp());

        // "back to this one": the same preview as for any apply (a route that was open then is open again at once, so it is shown first), then a normal apply as a new revision
        app.MapPost("/api/revisions/{id:guid}/preview", async (Guid id, ProxyStore store, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, HttpContext ctx) =>
        {
            var data = await BackToData(id, revisions, store, ctx.RequestAborted);
            return data.Ok ? await Preview(data.Value, revisions, gateway, settingsSource, ctx.RequestAborted) : data.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapPost("/api/revisions/{id:guid}/back-to", async (Guid id, BackToBody body, RevisionStore revisions, ProxyStore store, ApplyEngine engine, CertificateService certificates, HttpContext ctx) =>
        {
            var ct = ctx.RequestAborted;
            if (string.IsNullOrEmpty(body.Expect)) return Error.Invalid("apply.preview_required", "Look at the preview first.").ToHttp();
            var data = await BackToData(id, revisions, store, ct);
            if (!data.Ok) return data.Error!.ToHttp();
            var who = ctx.Person();
            var snapshot = data.Value;
            var result = await engine.ApplyAsync(new ApplyRequest(who.UserId, who.UserName, (body.Reason ?? "").Trim(), body.Expect, body.AcceptDrift ?? false, false, snapshot, "back_to", id,
                AfterSealed: async c => { if (await revisions.RestoreDataAsync(snapshot, c) is { Ok: false } failed) throw new InvalidOperationException(failed.Error!.Code); certificates.Trigger(); }), ct);
            return result.ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);
    }

    internal static async Task<IResult> Preview(Snapshot snapshot, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, CancellationToken ct)
    {
        var settings = await settingsSource.ReadAsync(ct);
        var built = ConfigBuilder.Build(snapshot, settings);
        if (!built.Ok) return built.Error!.ToHttp();
        var read = await gateway.ReadConfigAsync(ct);
        var live = await revisions.LiveAsync(ct);
        var liveJson = read.Ok && read.Value.Trim() != "null" ? Canonical.Normalize(read.Value) : "null";
        var drift = read.Ok && liveJson != "null" && (live.Digest is not null && Canonical.Digest(liveJson) != live.Digest || live.Adopt);
        var before = await revisions.LiveDataAsync(ct);
        var diff = Changes.LineDiff(liveJson == "null" ? "" : Changes.Pretty(liveJson), Changes.Pretty(built.Value.Json));
        return Results.Ok(new PreviewResult(ConfigBuilder.ExpectDigest(snapshot, settings, built.Value.Digest), Changes.Compute(before, snapshot), Changes.Warnings(before, snapshot), diff, drift, read.Ok, ProxyStatusService.LiveEmpty(read, live.Digest)));
    }

    /// <summary>
    /// The wanted state of "back to this one": the data of that revision, but with the providers as they are now (an old address must not return and get today's
    /// secret), and only when every provider it names still exists.
    /// </summary>
    internal static async Task<Result<Snapshot>> BackToData(Guid id, RevisionStore revisions, ProxyStore store, CancellationToken ct)
    {
        if (await revisions.FindAsync(id, ct) is null || await revisions.DataAsync(id, ct) is not { } old) return Error.NotFound();
        var now = await store.SnapshotAsync(ct);
        if (old.Domains.Any(d => d.DnsProviderId is { } p && now.Providers.All(x => x.Id != p))) return Error.Conflict("back_to.provider_missing", "A DNS provider of that revision no longer exists.");
        return new Snapshot(now.Providers, old.Domains, await store.RestorableRoutesAsync(old.Routes, ct));
    }

    private static Validator Also(this Validator v, Action<Validator> act) { act(v); return v; }
}
