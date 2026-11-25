using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Dns;

/// <summary>Record changes of a domain (section 9). Reading the records and the history needs a session; everything that sends something to the provider needs the administrator.</summary>
internal static class DnsEndpoints
{
    public static void MapDns(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dns/{domainId:guid}/records", async (Guid domainId, DnsService dns, HttpContext ctx) =>
            (await dns.RecordsAsync(domainId, ctx.RequestAborted)).ToHttp(Results.Ok));

        app.MapPost("/api/dns/{domainId:guid}/preview", async (Guid domainId, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
            body.Ops is not { Count: > 0 } ops ? Error.Invalid("dns.no_changes", "There is nothing to change.").ToHttp() : (await dns.PreviewAsync(domainId, ops, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);

        app.MapPost("/api/dns/{domainId:guid}/apply", async (Guid domainId, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
        {
            if (body.Ops is not { Count: > 0 } ops) return Error.Invalid("dns.no_changes", "There is nothing to change.").ToHttp();
            var who = ctx.Person();
            return (await dns.ApplyAsync(domainId, ops, body.Expect, body.Confirm, "change", null, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/dns/changes", async (Guid? domain, int? limit, string? cursor, DnsService dns, HttpContext ctx) =>
            await dns.HistoryAsync(domain, PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapPost("/api/dns/changes/{id:guid}/undo-preview", async (Guid id, DnsService dns, HttpContext ctx) =>
            (await dns.UndoPreviewAsync(id, ctx.RequestAborted)).ToHttp(Results.Ok)).RequireRole(Roles.Admin);

        app.MapPost("/api/dns/changes/{id:guid}/undo", async (Guid id, DnsOpsBody body, DnsService dns, HttpContext ctx) =>
        {
            var who = ctx.Person();
            return (await dns.UndoAsync(id, body.Expect, body.Confirm, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);
    }
}
