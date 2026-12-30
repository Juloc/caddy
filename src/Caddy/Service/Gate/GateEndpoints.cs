using Base.Core;
using Base.Web;
using Caddy.Proxy;

namespace Caddy.Gate;

/// <summary>
/// The doors of the gate. <c>/api/gate/*</c> is an own door of the base (SEC-07): the session cookie never counts there and the proxy proves itself with the gate
/// secret (constant time). The ticket of the signed-in administrator is a service (IssueGateTicket).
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
            var decision = await gate.CheckAsync(route, h["X-Gate-Host"].FirstOrDefault(), h["X-Forwarded-Uri"].FirstOrDefault(), Cookie(ctx, GateRules.SessionCookie), ctx.RequestAborted, Cookie(ctx, GateRules.NonceCookie),
                new RequestSource(h.Origin.FirstOrDefault(), h["Sec-Fetch-Site"].FirstOrDefault(), h.ContainsKey("Sec-WebSocket-Key") || h["Sec-Fetch-Mode"].FirstOrDefault() == "websocket"));
            switch (decision)
            {
                case GateDecision.Allow allow:
                    ctx.Response.Headers["Remote-User"] = allow.User;
                    return Results.Ok();
                case GateDecision.SignIn si:
                    if (si.Minted) SetCookie(ctx, GateRules.NonceCookie, si.Nonce, GateRules.NonceLifetime);
                    ctx.Response.Headers.CacheControl = "no-store";
                    return Results.Redirect(Cookie(ctx, GateRules.OutCookie) is null ? si.Location : si.Location + "?ask=1");
                case GateDecision.Closed closed:
                    return Results.Text(closed.Code, "text/plain", statusCode: closed.Status);
            }
            return new Error(ErrorKind.Failed, "gate.unknown", "The gate has no answer for this request.").ToHttp();   // CODE-04: never a bare status
        });

        // the hand-off arrives here on the protected host (/__gate/accept is routed to it)
        app.MapGet(Prefix + "/accept", async (string? t, GateService gate, ISettingsReader settings, Caddy.Protection.SignIns signIns, HttpContext ctx) =>
        {
            var appUrl = (await settings.ReadAsync(ctx.RequestAborted)).AppUrl ?? "";
            IResult Denied(string code) => Results.Redirect($"{appUrl}/gate-denied/{Uri.EscapeDataString(code)}");
            var client = Client(ctx);
            if (!gate.HandoffAllowed(client, out var wait)) { ctx.Response.Headers.RetryAfter = wait.ToString(); return Denied("gate.too_many"); }   // a browser lands here: the page says why (CODE-04, I18N-02)
            var result = await gate.AcceptAsync(t, ctx.Request.Headers["X-Gate-Host"].FirstOrDefault(), Cookie(ctx, GateRules.NonceCookie), ctx.RequestAborted);
            if (!result.Ok) { gate.RecordFailure(client); return Denied(result.Error!.Code); }
            SetCookie(ctx, GateRules.SessionCookie, result.Value.SessionToken, GateRules.SessionLifetime);
            ClearCookie(ctx, GateRules.NonceCookie);
            ClearCookie(ctx, GateRules.OutCookie);
            // noted for the tab "Unbekannte Anmeldungen" (an address on the fixed list is skipped there); never a reason to fail the sign-in
            try { if (System.Net.IPAddress.TryParse(client, out var ip) && GateRules.SplitAuthority(ctx.Request.Headers["X-Gate-Host"].FirstOrDefault()) is { } authority) await signIns.NoteAsync(ip, authority.Host, ctx.RequestAborted); }
            catch (Exception e) when (e is Npgsql.NpgsqlException or OperationCanceledException) { }
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Redirect(result.Value.ReturnPath);
        });

        app.MapGet(Prefix + "/out", async (GateService gate, HttpContext ctx) =>
        {
            // a cross-site GET (an image, a link on another page) only gets the redirect; it never signs the person out
            if (GateRules.MayEndSession(ctx.Request.Headers["Sec-Fetch-Site"].FirstOrDefault()))
            {
                await gate.EndAsync(Cookie(ctx, GateRules.SessionCookie), ctx.RequestAborted);
                ClearCookie(ctx, GateRules.SessionCookie);
                SetCookie(ctx, GateRules.OutCookie, "1", GateRules.SessionLifetime);
            }
            return Results.Redirect("/");
        });
    }
}

/// <summary>Reads the proxy settings (a small seam so the gate endpoints do not depend on the store).</summary>
public interface ISettingsReader { Task<ProxySettings> ReadAsync(CancellationToken ct); }

internal sealed class SettingsReader(IProxySettingsSource source) : ISettingsReader
{
    public Task<ProxySettings> ReadAsync(CancellationToken ct) => source.ReadAsync(ct);
}
