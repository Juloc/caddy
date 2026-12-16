using System.Text.Json;
using Base.Core;
using Base.Web;
using Caddy.Dns;

namespace Caddy.Acme;

/// <summary>
/// The door the proxy's module "caddyapp" calls to set (<c>POST</c>) and remove (<c>DELETE</c>) the TXT record of an ACME DNS-01 challenge: <c>/api/acme/dns</c> with a JSON body <c>{name, type, value}</c>.
/// An own door of the base (SEC-07): the session cookie never counts and the proxy proves itself with the token the app wrote to the shared secret folder (constant time). The proxy answers 404 for the prefix on every public host.
/// Nothing else lives under it. See <see cref="AcmeDnsService"/> and ARCHITECTURE.md, section 5.
/// </summary>
internal static class AcmeDnsEndpoints
{
    public static ApiDoor Door { get; } = new(AcmeDnsRules.Prefix, ctx => ValueTask.FromResult(ctx.RequestServices.GetRequiredService<AcmeDnsToken>().Matches(ctx.Request.Headers.Authorization.FirstOrDefault())), 1024);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<IResult> Run(HttpContext ctx, AcmeDnsService service, bool set)
    {
        AcmeDnsCall? call;
        try { call = await JsonSerializer.DeserializeAsync<AcmeDnsCall>(ctx.Request.Body, Json, ctx.RequestAborted); }
        catch (JsonException) { call = null; }
        if (call is null) return Error.Invalid("acme.invalid", "Only the TXT record of an ACME challenge may be set here.").ToHttp();
        var result = set ? await service.SetAsync(call, ctx.RequestAborted) : await service.RemoveAsync(call, ctx.RequestAborted);
        return result.Ok ? Results.Json(new { ok = true }) : result.Error!.ToHttp();
    }

    public static void MapAcmeDns(this IEndpointRouteBuilder app)
    {
        app.MapPost(AcmeDnsRules.Path, (HttpContext ctx, AcmeDnsService service) => Run(ctx, service, set: true));
        app.MapDelete(AcmeDnsRules.Path, (HttpContext ctx, AcmeDnsService service) => Run(ctx, service, set: false));
    }
}
