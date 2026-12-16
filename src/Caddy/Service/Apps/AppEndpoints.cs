using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Core;
using Base.Web;
using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>What a PUT carries: an app only says <c>protected</c>; an installer also says where the route leads (<c>upstream</c>), who may reach it (<c>reach</c>) and whether it may take over a route of the owner on that name (<c>adopt</c>, default false) and, for adopt, which address of the owner's reaches the same container (<c>same_as</c>; ARCHITECTURE.md, section 13).</summary>
public sealed record AskBody(bool? Protected, string? Upstream = null, string? Reach = null, bool? Adopt = null, [property: JsonPropertyName("same_as")] string? SameAs = null);

/// <summary>The check of the door: a key, nothing else. Never the session cookie, never X-Base (SEC-07). It writes the audit row of a call it refuses.</summary>
public sealed class AppDoor(AppStore store, AppLimiter limiter, TimeProvider clock)
{
    public const string PrincipalKey = "apps.principal", LimitedKey = "apps.limited";

    public async ValueTask<bool> CheckAsync(HttpContext ctx)
    {
        var address = Peer(ctx);
        // an address that sent too many wrong keys is not checked for a minute: it passes to the 429 of the endpoint filter
        if (limiter.Blocked(address, out var wait)) { ctx.Items[LimitedKey] = wait; return true; }
        var key = AppKeys.FromHeader(ctx.Request.Headers.Authorization.FirstOrDefault());
        var keyId = AppKeys.KeyIdOf(key);
        var grant = keyId is null ? null : await store.FindByKeyIdAsync(keyId, ctx.RequestAborted);
        // the key of the first setup is JulOS's own and has no id in it: the grant is found by the hash of the key (section 16)
        if (grant is null && key is not null)
        {
            grant = await store.FindSetupByHashAsync(AppKeys.Hash(key), ctx.RequestAborted);
            if (grant is not null) keyId = grant.View.KeyId;
        }
        // the key or, for ten minutes after a rotation, the one before it (both compared in constant time)
        var ok = grant is not null && key is not null && (AppKeys.Matches(key, grant.KeyHash) || grant.PrevKeyUntil > clock.GetUtcNow() && AppKeys.Matches(key, grant.PrevKeyHash));
        if (ok) { ctx.Items[PrincipalKey] = new AppPrincipal(grant!, keyId!, address); return true; }
        var closed = limiter.WrongKey(address);
        if (limiter.AuditUnauthorized())
            await store.AuditAsync(grant?.Id, keyId ?? "", address, Trim($"{ctx.Request.Method} {ctx.Request.Path}"), null, closed ? "unauthorized:blocked" : "unauthorized", CancellationToken.None, touch: false);
        return false;   // 401, whatever was wrong: no word about the key id, the shape or the grant
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    public const string PeerKey = "apps.peer";

    /// <summary>
    /// The address of the one that is connected, never one that a header names: any container on the shared network can send "X-Forwarded-For", and the limits and the audit
    /// of the door must not be steered by it. Program.cs notes the address before the base's forwarded-headers step rewrites it.
    /// </summary>
    public static string Peer(HttpContext ctx) => Base.Accounts.ClientAddress.Key(ctx.Items[PeerKey] as System.Net.IPAddress ?? ctx.Connection.RemoteIpAddress);
}

/// <summary>
/// The door of the apps (<c>/api/apps/v1</c>, ARCHITECTURE.md, section 11); the owner's side of the grants (administrator only) is the services in Service/AppServices.cs. The door lives under
/// <c>/api/apps</c> because that path is answered with 404 on every public host by the proxy's first routes; the owner's page reaches the app through the proxy and so must not.
/// </summary>
internal static class AppEndpoints
{
    public const string Prefix = "/api/apps/v1";
    public const int BodyLimit = 8192;   // the setup door takes a provider's keys and up to ten names; every other call stays far below

    public static ApiDoor Door { get; } = new(Prefix, ctx => ctx.RequestServices.GetRequiredService<AppDoor>().CheckAsync(ctx), BodyLimit);

    private static readonly JsonSerializerOptions DoorJson = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    private static AppPrincipal Who(HttpContext ctx) => (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;

    private static async Task<IResult> Run(HttpContext ctx, Func<AppPrincipal, Task<DoorResult>> act)
    {
        var who = Who(ctx);
        var r = await act(who);
        var call = ctx.GetEndpoint()?.DisplayName is { } n ? n.Split(" => ")[0] : ctx.Request.Method;
        if (r.Label is not null) call = Trim(call + " · " + r.Label);   // the label of a maintenance call is for the audit only (section 15)
        if (r.Audit is not null) await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, call, r.Host, r.Audit, CancellationToken.None);   // (a change was written with the change itself)
        return r.Status switch
        {
            204 => Results.StatusCode(204),
            429 => Error.TooMany(r.RetryAfter).ToHttp(),
            _ => Results.Json(r.Body, DoorJson, statusCode: r.Status),
        };
    }

    public static void MapAppDoor(this IEndpointRouteBuilder app)
    {
        var door = app.MapGroup(Prefix);
        // the same for every call: a closed address answers 429 before anything, a key that is not valid never gets here (the door refused it), the rate limit of the key counts every call
        door.AddEndpointFilter(async (inv, next) =>
        {
            var ctx = inv.HttpContext;
            if (ctx.Items[AppDoor.LimitedKey] is int wait) return Error.TooMany(wait).ToHttp();
            if (ctx.Items[AppDoor.PrincipalKey] is not AppPrincipal who) return Error.Unauthorized().ToHttp();
            // a grant of the first setup may call the setup door and nothing else (section 16)
            if (who.Grant.View.IsSetup && !ctx.Request.Path.StartsWithSegments(Prefix + "/setup/domain", StringComparison.OrdinalIgnoreCase))
            {
                await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, Trim(ctx.Request.Method + " " + ctx.Request.Path.Value), null, "forbidden", CancellationToken.None);
                return Error.Forbidden().ToHttp();
            }
            var limiter = ctx.RequestServices.GetRequiredService<AppLimiter>();
            if (!limiter.Request(who.KeyId, out var retry, out var first))
            {
                if (first) await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, Trim(ctx.Request.Method + " " + ctx.Request.Path.Value), null, "rate_limited", CancellationToken.None);
                return Error.TooMany(retry).ToHttp();
            }
            return await next(inv);
        });

        door.MapPut("/routes/{host}", async (string host, HttpContext ctx, AppService apps) =>
        {
            AskBody? body;
            try { body = await JsonSerializer.DeserializeAsync<AskBody>(ctx.Request.Body, DoorJson, ctx.RequestAborted); }
            catch (JsonException) { body = null; }
            if (Who(ctx).Grant.View.IsInstaller) return await Run(ctx, who => apps.PutInstallerAsync(who, host, body is null ? null : new InstallerBody(body.Upstream, body.Reach, body.Protected, body.Adopt, body.SameAs), ctx.RequestAborted));
            if (body?.Protected is not { } wanted)
            {
                var who = Who(ctx);
                await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, "PUT /routes/{host}", null, "invalid", CancellationToken.None);
                return Results.Json(new { state = "refused", reason = AppReasons.InvalidHost }, DoorJson, statusCode: 400);
            }
            return await Run(ctx, who => apps.PutAsync(who, host, wanted, ctx.RequestAborted));
        }).WithDisplayName("PUT /routes/{host}");

        // the first setup from JulOS (section 16): the domain, the provider and the names in one call, then how far each name is
        door.MapPost("/setup/domain", async (HttpContext ctx, SetupService setup) =>
        {
            SetupBody? body;
            try { body = await JsonSerializer.DeserializeAsync<SetupBody>(ctx.Request.Body, DoorJson, ctx.RequestAborted); }
            catch (JsonException) { body = null; }
            return await Run(ctx, who => setup.PostAsync(who, body, ctx.RequestAborted));
        }).WithDisplayName("POST /setup/domain");
        door.MapGet("/setup/domain", (HttpContext ctx, SetupService setup) => Run(ctx, who => setup.GetAsync(who, ctx.RequestAborted))).WithDisplayName("GET /setup/domain");

        door.MapPut("/routes/{host}/maintenance", async (string host, HttpContext ctx, AppService apps) =>
        {
            MaintenanceBody? body;
            try { body = await JsonSerializer.DeserializeAsync<MaintenanceBody>(ctx.Request.Body, DoorJson, ctx.RequestAborted); }
            catch (JsonException) { body = null; }
            return await Run(ctx, who => apps.MaintenanceAsync(who, host, body, ctx.RequestAborted));
        }).WithDisplayName("PUT /routes/{host}/maintenance");

        door.MapGet("/proposal/{app}", (string app, HttpContext ctx, AppService apps) =>
        {
            // optional, for an installer that knows where the app will listen: ?upstream=name:port[&reach=home|internet][&protected=true]
            var q = ctx.Request.Query;
            InstallerBody? asker = q["upstream"].FirstOrDefault() is { Length: > 0 } up ? new(up, q["reach"].FirstOrDefault() ?? InstallerRules.Internet, q["protected"].FirstOrDefault() is "true" ? true : null, true, q["same_as"].FirstOrDefault()) : null;
            return Run(ctx, who => apps.ProposalAsync(who, app, ctx.RequestAborted, asker));
        }).WithDisplayName("GET /proposal/{app}");
        door.MapGet("/routes/{host}", (string host, HttpContext ctx, AppService apps) => Run(ctx, who => apps.GetAsync(who, host, ctx.RequestAborted))).WithDisplayName("GET /routes/{host}");
        door.MapGet("/routes", (HttpContext ctx, AppService apps) => Run(ctx, who => apps.ListAsync(who, ctx.RequestAborted))).WithDisplayName("GET /routes");
        door.MapGet("/grant", (HttpContext ctx, AppService apps) => Run(ctx, who => apps.GrantAsync(who, ctx.RequestAborted))).WithDisplayName("GET /grant");
        door.MapDelete("/routes/{host}", (string host, HttpContext ctx, AppService apps) => Run(ctx, who => apps.DeleteAsync(who, host, ctx.RequestAborted))).WithDisplayName("DELETE /routes/{host}");
        // anything else under the door: not found (an unknown path or method), after the key was checked
        door.Map("/{**rest}", async (HttpContext ctx) =>
        {
            var who = Who(ctx);
            await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, "other", null, "not_found", CancellationToken.None);
            return Error.NotFound().ToHttp();
        });
    }
}
