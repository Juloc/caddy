using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Protection;

public sealed record BlockBody(string? Address, string? Reason, int? Minutes, bool? Forever = null);
public sealed record TrustedBody(string? Address, string? Note);

/// <summary>Protection (section 10). Reading needs a session; every change needs the administrator. The address the person comes from is the one the request itself came from, as the trusted proxies say.</summary>
internal static class ProtectionEndpoints
{
    public static void MapProtection(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/protection", async (ProtectionService p, Caddy.Proxy.IProxyGateway gateway, HttpContext ctx) =>
        {
            var status = await p.StatusAsync(ctx.RequestAborted);
            // does the configuration that runs now have the guard at all? (an old apply, or a hand edit, could have removed it: then no block holds and the page must say so)
            var live = await gateway.ReadConfigAsync(ctx.RequestAborted);
            return status with { GuardLive = live.Ok && live.Value.Trim() != "null" ? live.Value.Contains("caddy_ui_guard", StringComparison.Ordinal) : null };
        }).RequireRole(Roles.Admin);   // it lists addresses (personal data)

        app.MapGet("/api/protection/span", async (string? period, ProtectionService p, HttpContext ctx) =>
            await p.SpanAsync(period ?? "", ctx.RequestAborted) is { } v ? Results.Ok(v) : Error.Invalid("protection.period", "Unknown span.").ToHttp()).RequireRole(Roles.Admin);   // like /api/protection

        app.MapGet("/api/blocks", async (int? limit, string? cursor, BlockService b, HttpContext ctx) =>
        {
            var (active, history) = await b.ListAsync(PageRequest.From(limit, cursor), ctx.RequestAborted, activeLimit: 100);
            return new { active, history, activeTotal = await b.ActiveTotalAsync(ctx.RequestAborted) };
        }).RequireRole(Roles.Admin);

        app.MapPost("/api/blocks", async (BlockBody body, BlockService b, HttpContext ctx) =>
        {
            var who = ctx.Person();
            return (await b.CreateManualAsync(body.Address, body.Reason, body.Minutes, ctx.Connection.RemoteIpAddress, who.UserId, who.UserName, ctx.RequestAborted, body.Forever == true)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/blocks/{id:guid}", async (Guid id, BlockService b, HttpContext ctx) =>
            await b.ReleaseAsync(id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapPost("/api/blocks/{id:guid}/trust", async (Guid id, BlockService b, HttpContext ctx) =>
            await b.TrustAsync(id, "after a block", ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        // a load of the configuration creates the guard anew and so clears the blocks the limiter made by itself (they live in the proxy's memory)
        app.MapPost("/api/protection/reload-limiter", async (Caddy.Proxy.IProxyGateway gateway, HttpContext ctx) =>
        {
            var live = await gateway.ReadConfigAsync(ctx.RequestAborted);
            if (!live.Ok) return live.Error!.ToHttp();
            if (live.Value.Trim() == "null") return Error.Conflict("protection.no_config", "The proxy has no configuration to reload.").ToHttp();
            var r = await gateway.LoadAsync(live.Value, force: true, ctx.RequestAborted);
            return r.Outcome == Caddy.Proxy.LoadOutcome.Loaded ? Results.NoContent() : Error.Conflict("protection.reload_failed", "The proxy did not take the configuration again.").ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/protection/trusted", async (BlockService b, HttpContext ctx) => new { items = await b.TrustedAsync(ctx.RequestAborted) }).RequireRole(Roles.Admin);

        app.MapPost("/api/protection/trusted", async (TrustedBody body, BlockService b, HttpContext ctx) =>
        {
            var r = await b.AddTrustedAsync(body.Address, body.Note, ctx.RequestAborted);
            return r.Ok ? Results.NoContent() : r.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/protection/trusted/{address}", async (string address, BlockService b, HttpContext ctx) =>
            await b.RemoveTrustedAsync(address, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);
    }
}
