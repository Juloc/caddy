using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Protection;

public sealed record BlockBody(string? Address, string? Reason, int? Minutes);
public sealed record TrustedBody(string? Address, string? Note);

/// <summary>Protection (section 10). Reading needs a session; every change needs the administrator. The address the person comes from is the one the request itself came from, as the trusted proxies say.</summary>
internal static class ProtectionEndpoints
{
    public static void MapProtection(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/protection", async (ProtectionService p, HttpContext ctx) => await p.StatusAsync(ctx.RequestAborted));

        app.MapGet("/api/blocks", async (int? limit, string? cursor, BlockService b, HttpContext ctx) =>
        {
            var (active, history) = await b.ListAsync(PageRequest.From(limit, cursor), ctx.RequestAborted);
            return new { active, history };
        });

        app.MapPost("/api/blocks", async (BlockBody body, BlockService b, HttpContext ctx) =>
        {
            var who = ctx.Person();
            return (await b.CreateManualAsync(body.Address, body.Reason, body.Minutes, ctx.Connection.RemoteIpAddress, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/blocks/{id:guid}", async (Guid id, BlockService b, HttpContext ctx) =>
            await b.ReleaseAsync(id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapPost("/api/blocks/{id:guid}/trust", async (Guid id, BlockService b, HttpContext ctx) =>
            await b.TrustAsync(id, "after a block", ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapGet("/api/protection/trusted", async (BlockService b, HttpContext ctx) => new { items = await b.TrustedAsync(ctx.RequestAborted) });

        app.MapPost("/api/protection/trusted", async (TrustedBody body, BlockService b, HttpContext ctx) =>
        {
            var r = await b.AddTrustedAsync(body.Address, body.Note, ctx.RequestAborted);
            return r.Ok ? Results.NoContent() : r.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/protection/trusted/{address}", async (string address, BlockService b, HttpContext ctx) =>
            await b.RemoveTrustedAsync(address, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);
    }
}
