using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Caddy.Proxy;

namespace Caddy.Gate;

public sealed record TicketRequest(string? Host, string? Return, string? Nonce);

/// <summary>
/// The doors of the gate. <c>/api/gate/*</c> is an own door of the base (SEC-07): the session cookie never counts there and the proxy proves itself with the gate
/// secret (constant time). <c>/api/access/ticket</c> is an ordinary endpoint behind the session guard: the signed-in administrator asks for a ticket.
/// </summary>
internal static class GateEndpoints
{
    public const string Prefix = "/api/gate";

    public static ApiDoor Door { get; } = new(Prefix, ctx => ctx.RequestServices.GetRequiredService<GateService>().DoorAsync(ctx), 4096);

    private static string Client(HttpContext ctx) => System.Net.IPAddress.TryParse(ctx.Request.Headers["X-Gate-Client"].FirstOrDefault(), out var ip) ? ip.ToString() : "unknown";
    private static string? Cookie(HttpContext ctx, string name) => GateRules.CookieValue(ctx.Request.Headers.Cookie.Select(c => c ?? ""), name);

    internal static void SetCookie(HttpContext ctx, string name, string value, TimeSpan life) =>
        ctx.Response.Cookies.Append(name, value, new CookieOptions
        {
            // __Host-: Secure, Path=/, no Domain, so one protected host cannot read another's cookie. Lax (not Strict): a link from another site must still reach a
            // protected page; with Strict the cookie would be withheld on exactly that first request (DECISIONS.md).
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = life, IsEssential = true,
        });

    internal static void ClearCookie(HttpContext ctx, string name) =>
        ctx.Response.Cookies.Append(name, "", new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.Zero, IsEssential = true });

    public static void MapGate(this IEndpointRouteBuilder app)
    {
        // asked by the proxy before the upstream of a protected route (the shape of Caddy's forward_auth)
        app.MapGet(Prefix + "/check", async (string? route, GateService gate, HttpContext ctx) =>
        {
            var h = ctx.Request.Headers;
            var decision = await gate.CheckAsync(route, h["X-Gate-Host"].FirstOrDefault(), h["X-Forwarded-Uri"].FirstOrDefault(), Cookie(ctx, GateRules.SessionCookie), ctx.RequestAborted);
            switch (decision)
            {
                case GateDecision.Allow allow:
                    ctx.Response.Headers["Remote-User"] = allow.User;
                    return Results.Ok();
                case GateDecision.SignIn si:
                    SetCookie(ctx, GateRules.NonceCookie, si.Nonce, GateRules.NonceLifetime);
                    ctx.Response.Headers.CacheControl = "no-store";
                    return Results.Redirect(si.Location);
                case GateDecision.Closed closed:
                    return Results.Text(closed.Code, "text/plain", statusCode: closed.Status);
            }
            return new Error(ErrorKind.Failed, "gate.unknown", "The gate has no answer for this request.").ToHttp();   // CODE-04: never a bare status
        });

        // the hand-off arrives here on the protected host (/__gate/accept is routed to it)
        app.MapGet(Prefix + "/accept", async (string? t, GateService gate, ISettingsReader settings, HttpContext ctx) =>
        {
            var appUrl = (await settings.ReadAsync(ctx.RequestAborted)).AppUrl ?? "";
            IResult Denied(string code) => Results.Redirect($"{appUrl}/#/gate-denied/{Uri.EscapeDataString(code)}");
            var client = Client(ctx);
            if (!gate.HandoffAllowed(client, out var wait)) { ctx.Response.Headers.RetryAfter = wait.ToString(); return Denied("gate.too_many"); }   // a browser lands here: the page says why (CODE-04, I18N-02)
            var result = await gate.AcceptAsync(t, ctx.Request.Headers["X-Gate-Host"].FirstOrDefault(), Cookie(ctx, GateRules.NonceCookie), ctx.RequestAborted);
            if (!result.Ok) { gate.RecordFailure(client); return Denied(result.Error!.Code); }
            SetCookie(ctx, GateRules.SessionCookie, result.Value.SessionToken, GateRules.SessionLifetime);
            ClearCookie(ctx, GateRules.NonceCookie);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Redirect(result.Value.ReturnPath);
        });

        app.MapGet(Prefix + "/out", async (GateService gate, HttpContext ctx) =>
        {
            await gate.EndAsync(Cookie(ctx, GateRules.SessionCookie), ctx.RequestAborted);
            ClearCookie(ctx, GateRules.SessionCookie);
            return Results.Redirect("/");
        });

        // an ordinary endpoint: the signed-in administrator (session, X-Base, Origin as everywhere) asks for a ticket for a protected host
        app.MapPost("/api/access/ticket", async (TicketRequest body, GateService gate, HttpContext ctx) =>
        {
            var who = ctx.Person();
            return (await gate.IssueTicketAsync(who.UserId, who.Id, body.Host, body.Return, body.Nonce, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);
    }
}

/// <summary>Reads the proxy settings (a small seam so the gate endpoints do not depend on the store).</summary>
public interface ISettingsReader { Task<ProxySettings> ReadAsync(CancellationToken ct); }

internal sealed class SettingsReader(IProxySettingsSource source) : ISettingsReader
{
    public Task<ProxySettings> ReadAsync(CancellationToken ct) => source.ReadAsync(ct);
}
