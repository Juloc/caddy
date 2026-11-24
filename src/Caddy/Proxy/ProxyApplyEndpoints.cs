using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Proxy;

public sealed record ApplyRequestBody(string? Expect, bool? AcceptDrift, string? Reason);
public sealed record BackToBody(bool? AcceptDrift, string? Reason);

public sealed record ProxyStatus(bool Reachable, Guid? LiveRevisionId, DateTimeOffset? AppliedAt, int PendingChanges, bool Drift, string Banner, IReadOnlyList<Change> Changes, CertificateSummary Certificates);
public sealed record PreviewResult(string Digest, IReadOnlyList<Change> Changes, IReadOnlyList<Warning> Warnings, IReadOnlyList<DiffLine> Diff, bool Drift, bool LiveReadable);
public sealed record RevisionView(Revision Revision, IReadOnlyList<RevisionStep> Steps);

/// <summary>
/// Status, preview, apply and the history of applies. Reading needs a session; everything that can change the proxy needs the administrator (SEC-03).
/// A preview has no side effect; an apply runs the steps of section 2 and answers with how it ended (the state is in the body, not in the HTTP status).
/// </summary>
internal static class ProxyApplyEndpoints
{
    public static void MapProxyApply(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/proxy/status", async (ProxyStore data, RevisionStore revisions, IProxyGateway gateway, CertificateService certificates, HttpContext ctx) =>
        {
            var ct = ctx.RequestAborted;
            var read = await gateway.ReadConfigAsync(ct);
            var live = await revisions.LiveAsync(ct);
            var liveData = await revisions.LiveDataAsync(ct);
            var current = await data.SnapshotAsync(ct);
            var drift = read.Ok && live.Digest is not null && !(read.Value.Trim() == "null") && Canonical.Digest(Canonical.Normalize(read.Value)) != live.Digest;
            var latest = (await revisions.ListAsync(new PageRequest(1, null), ct)).Items.FirstOrDefault();
            var banner = latest?.State switch { "failed" => "failed", "unknown" => "unknown", _ => "none" };
            var applied = live.RevisionId is { } id ? (await revisions.FindAsync(id, ct))?.AppliedAt : null;
            var changes = Changes.Compute(liveData, current);
            return new ProxyStatus(read.Ok, live.RevisionId, applied, changes.Count, drift, banner, changes, await certificates.SummaryAsync(ct));
        });

        app.MapPost("/api/proxy/preview", async (ProxyStore data, RevisionStore revisions, IProxyGateway gateway, IProxySettingsSource settingsSource, HttpContext ctx) =>
        {
            var ct = ctx.RequestAborted;
            var snapshot = await data.SnapshotAsync(ct);
            var built = ConfigBuilder.Build(snapshot, await settingsSource.ReadAsync(ct));
            if (!built.Ok) return built.Error!.ToHttp();
            var read = await gateway.ReadConfigAsync(ct);
            var live = await revisions.LiveAsync(ct);
            var liveJson = read.Ok && read.Value.Trim() != "null" ? Canonical.Normalize(read.Value) : "null";
            var drift = read.Ok && live.Digest is not null && liveJson != "null" && Canonical.Digest(liveJson) != live.Digest;
            var before = await revisions.LiveDataAsync(ct);
            var diff = Changes.LineDiff(liveJson == "null" ? "" : Changes.Pretty(liveJson), Changes.Pretty(built.Value.Json));
            return Results.Ok(new PreviewResult(built.Value.Digest, Changes.Compute(before, snapshot), Changes.Warnings(before, snapshot), diff, drift, read.Ok));
        }).RequireRole(Roles.Admin);   // a preview changes nothing, but it shows the whole live configuration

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

        // "back to this one": the data of that revision becomes the wanted state and a normal apply follows, as a new revision
        app.MapPost("/api/revisions/{id:guid}/back-to", async (Guid id, BackToBody body, RevisionStore revisions, ApplyEngine engine, CertificateService certificates, HttpContext ctx) =>
        {
            var ct = ctx.RequestAborted;
            if (await revisions.FindAsync(id, ct) is null || await revisions.DataAsync(id, ct) is not { } data) return Error.NotFound().ToHttp();
            var who = ctx.Person();
            var result = await engine.ApplyAsync(new ApplyRequest(who.UserId, who.UserName, (body.Reason ?? "").Trim(), null, body.AcceptDrift ?? false, false, data, "back_to", id,
                AfterSealed: async c => { if (await revisions.RestoreDataAsync(data, c) is { Ok: false } failed) throw new InvalidOperationException(failed.Error!.Code); certificates.Trigger(); }), ct);
            return result.ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);
    }

    private static Validator Also(this Validator v, Action<Validator> act) { act(v); return v; }
}
