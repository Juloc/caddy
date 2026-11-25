using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Dns;

public sealed record DdnsJobBody(Guid? DomainId, string? Name, string? RecordType, int? IntervalSeconds, bool? KeepOnMyAddress, bool? Enabled, bool? Confirm);

/// <summary>DDNS jobs (section 9). Reading needs a session, everything else the administrator. A job is made only after a preview of its first run was confirmed.</summary>
internal static class DdnsEndpoints
{
    public static void MapDdns(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ddns-jobs", async (DdnsRunner runner, HttpContext ctx) => new { items = await runner.JobsAsync(ctx.RequestAborted) });

        app.MapPost("/api/ddns-jobs/preview", async (DdnsJobBody b, DdnsRunner runner, HttpContext ctx) =>
            b.DomainId is not { } d ? Error.Invalid("ddns.not_under_domain", "Choose a domain.").ToHttp() : (await runner.PreviewAsync(d, (b.Name ?? "").Trim().ToLowerInvariant(), b.RecordType ?? "", b.KeepOnMyAddress ?? false, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);

        app.MapPost("/api/ddns-jobs", async (DdnsJobBody b, DdnsRunner runner, HttpContext ctx) =>
        {
            if (b.Confirm != true) return Error.Invalid("ddns.confirm_required", "Look at the first run and confirm it.").ToHttp();
            if (b.DomainId is not { } d) return Error.Invalid("ddns.not_under_domain", "Choose a domain.").ToHttp();
            return (await runner.CreateAsync(d, b.Name ?? "", b.RecordType ?? "", b.IntervalSeconds ?? 300, b.KeepOnMyAddress ?? false, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapPut("/api/ddns-jobs/{id:guid}", async (Guid id, DdnsJobBody b, DdnsRunner runner, HttpContext ctx) =>
        {
            var r = await runner.UpdateAsync(id, b.IntervalSeconds ?? 300, b.Enabled ?? true, b.KeepOnMyAddress ?? false, ctx.RequestAborted);
            return r.Ok ? (r.Value is { } j ? Results.Ok(j) : Error.NotFound().ToHttp()) : r.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/ddns-jobs/{id:guid}", async (Guid id, DdnsRunner runner, HttpContext ctx) =>
            await runner.DeleteAsync(id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapPost("/api/ddns-jobs/{id:guid}/resume", async (Guid id, DdnsRunner runner, HttpContext ctx) =>
            await runner.ResumeAsync(id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);
    }
}
