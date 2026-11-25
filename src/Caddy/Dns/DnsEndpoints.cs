using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Dns;

/// <summary>Record changes of a domain (section 9). Everything here needs the administrator: what is sent to the provider, and also reading the records and the history (a read is a login at the provider, and the history shows what was changed).</summary>
internal static class DnsEndpoints
{
    public static void MapDns(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dns/{domainId:guid}/records", async (Guid domainId, DnsService dns, HttpContext ctx) =>
            (await dns.RecordsAsync(domainId, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);   // every read costs a login at the provider

        app.MapPost("/api/dns/{domainId:guid}/preview", async (Guid domainId, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
            body.Ops is not { Count: > 0 } ops ? Error.Invalid("dns.no_changes", "There is nothing to change.").ToHttp() : (await dns.PreviewAsync(domainId, ops, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);

        app.MapPost("/api/dns/{domainId:guid}/apply", async (Guid domainId, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
        {
            if (body.Ops is not { Count: > 0 } ops) return Error.Invalid("dns.no_changes", "There is nothing to change.").ToHttp();
            var who = ctx.Person();
            return (await dns.ApplyAsync(domainId, ops, body.Expect, body.Confirm, "change", null, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/dns/changes", async (Guid? domain, int? limit, string? cursor, DnsService dns, HttpContext ctx) =>
            await dns.HistoryAsync(domain, PageRequest.From(limit, cursor), ctx.RequestAborted)).RequireRole(Roles.Admin);

        app.MapPost("/api/dns/changes/{id:guid}/undo-preview", async (Guid id, DnsService dns, HttpContext ctx) =>
            (await dns.UndoPreviewAsync(id, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);

        app.MapPost("/api/dns/changes/{id:guid}/undo", async (Guid id, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
        {
            var who = ctx.Person();
            return (await dns.UndoAsync(id, body.Expect, body.Confirm, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);
    }
}
