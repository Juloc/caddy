using Base.Web;
using Caddy.Gate;
using Caddy.Proxy;

namespace Caddy.Tls;

/// <summary>
/// The one question of the proxy that has no key: <c>GET /api/tls/ask?domain=</c> (Caddy's on-demand permission of type http cannot send a header, so the answer must not depend on a secret). It tells nothing a visitor could not see, 200 or 403 for one name,
/// changes nothing and only the proxy's own address points at it. See <see cref="TlsAsk"/> and ARCHITECTURE.md, section 16.
/// </summary>
internal static class TlsAskEndpoints
{
    public static ApiDoor Door { get; } = new("/api/tls", _ => ValueTask.FromResult(true), 256);

    public static void MapTlsAsk(this IEndpointRouteBuilder app) =>
        app.MapGet(TlsAsk.Path, async (string? domain, ISettingsReader settings, HttpContext ctx) =>
            TlsAsk.Allowed(domain, (await settings.ReadAsync(ctx.RequestAborted)).BootRoutes) ? Results.Text("ok", "text/plain") : Results.Text("no", "text/plain", statusCode: StatusCodes.Status403Forbidden));
}
