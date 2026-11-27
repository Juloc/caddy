using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Caddy.Proxy;

namespace Caddy.Apps;

public sealed record AskBody(bool? Protected);
public sealed record GrantRequest(string? Name, string? Label, string? UpstreamHost, int? UpstreamPort, bool? UpstreamTls, string? Mode, Guid[]? DomainIds, string?[]? Patterns, bool? AnyName, int? MaxRoutes, int? NewNamesPerDay, int? ChangesPerDay = null);
public sealed record EnabledRequest(bool? Enabled);
public sealed record RotateRequest(bool? Overlap);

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
/// The door of the apps (<c>/api/apps/v1</c>, ARCHITECTURE.md, section 11) and the owner's side of the grants (<c>/api/app-grants</c>, administrator only). The door lives under
/// <c>/api/apps</c> because that path is answered with 404 on every public host by the proxy's first routes; the owner's page reaches the app through the proxy and so must not.
/// </summary>
internal static class AppEndpoints
{
    public const string Prefix = "/api/apps/v1";
    public const int BodyLimit = 1024;

    public static ApiDoor Door { get; } = new(Prefix, ctx => ctx.RequestServices.GetRequiredService<AppDoor>().CheckAsync(ctx), BodyLimit);

    private static readonly JsonSerializerOptions DoorJson = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    private static AppPrincipal Who(HttpContext ctx) => (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;

    private static async Task<IResult> Run(HttpContext ctx, Func<AppPrincipal, Task<DoorResult>> act)
    {
        var who = Who(ctx);
        var r = await act(who);
        var call = ctx.GetEndpoint()?.DisplayName is { } n ? n.Split(" => ")[0] : ctx.Request.Method;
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
            if (body?.Protected is not { } wanted)
            {
                var who = Who(ctx);
                await ctx.RequestServices.GetRequiredService<AppStore>().AuditAsync(who.Grant.Id, who.KeyId, who.Address, "PUT /routes/{host}", null, "invalid", CancellationToken.None);
                return Results.Json(new { state = "refused", reason = AppReasons.InvalidHost }, DoorJson, statusCode: 400);
            }
            return await Run(ctx, who => apps.PutAsync(who, host, wanted, ctx.RequestAborted));
        }).WithDisplayName("PUT /routes/{host}");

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

    // ---------- the owner's side (administrator only)

    internal static (GrantInput?, Error?) Check(GrantRequest b, IReadOnlyList<DomainData> domains, bool creating)
    {
        var v = new Validator();
        var name = creating ? v.Text("name", b.Name, 40).ToLowerInvariant() : "";
        if (creating && v.Ok && !System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,39}$")) v.Fail("name", Validator.NotValid);
        var label = v.Text("label", b.Label, 100);
        var host = creating ? v.Text("upstreamHost", b.UpstreamHost, ProxyValidator.MaxHost).ToLowerInvariant() : "";
        if (creating && v.Ok && !ProxyValidator.IsUpstreamHost(host)) v.Fail("upstreamHost", Validator.NotValid);
        var port = creating ? v.Int("upstreamPort", b.UpstreamPort, 1, 65535) : 0;
        var mode = creating ? v.OneOf("mode", b.Mode, ["public", "protected"]) : "";
        var ids = (b.DomainIds ?? []).Distinct().ToList();
        if (ids.Count == 0) v.Fail("domainIds", Validator.Required);
        else if (ids.Any(i => domains.All(d => d.Id != i))) v.Fail("domainIds", Validator.NotValid);
        var patterns = (b.Patterns ?? []).Select(p => p?.Trim().ToLowerInvariant() ?? "").Distinct().ToList();   // a null in the list is a pattern that is not valid, not a crash
        if (patterns.Count > 50) v.Fail("patterns", Validator.TooLong);
        else if (patterns.Any(p => !AppRules.IsValidPattern(p))) v.Fail("patterns", Validator.NotValid);   // a bare '*' is the separate tick
        var anyName = b.AnyName ?? false;
        if (patterns.Count == 0 && !anyName) v.Fail("patterns", Validator.Required);
        var max = v.Int("maxRoutes", b.MaxRoutes ?? 20, 1, 1000);
        var perDay = v.Int("newNamesPerDay", b.NewNamesPerDay ?? 20, 1, 1000);
        var changes = v.Int("changesPerDay", b.ChangesPerDay ?? 100, 1, 5000);
        return v.Error is { } e ? (null, e) : (new GrantInput(name, label, host, port, creating && (b.UpstreamTls ?? false), mode, ids, patterns, anyName, max, perDay, changes), null);
    }

    public static void MapAppGrants(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/app-grants", async (AppStore store, AppService apps, AppApplier applier, RevisionStore revisions, HttpContext ctx) =>
        {
            var waiting = await apps.WaitingAsync(ctx.RequestAborted);
            var items = (await store.GrantsAsync(ctx.RequestAborted)).Select(g => g with { Waiting = waiting.GetValueOrDefault(g.Id) }).ToList();
            return Results.Ok(new { items, blocked = applier.IsBlocked((await revisions.LiveAsync(ctx.RequestAborted)).RevisionId) && waiting.Count > 0 });
        }).RequireRole(Roles.Admin);

        app.MapGet("/api/app-grants/{id:guid}", async (Guid id, AppStore store, AppService apps, HttpContext ctx) =>
            await store.FindAsync(id, ctx.RequestAborted) is { } g
                ? Results.Ok(new { grant = g, routes = await apps.DetailAsync(id, ctx.RequestAborted), audit = await store.AuditOfAsync(id, 20, ctx.RequestAborted) })
                : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapPost("/api/app-grants", async (GrantRequest body, AppStore store, ProxyStore proxy, HttpContext ctx) =>
        {
            var (input, error) = Check(body, await proxy.DomainsAsync(ctx.RequestAborted), true);
            if (error is not null) return error.ToHttp();
            var made = await store.CreateAsync(input!, ctx.RequestAborted);
            return made.ToHttp(m => Results.Ok(new { grant = m.Grant, key = m.Key }));   // the one time the whole key is shown
        }).RequireRole(Roles.Admin);

        app.MapPut("/api/app-grants/{id:guid}", async (Guid id, GrantRequest body, AppStore store, ProxyStore proxy, HttpContext ctx) =>
        {
            var (input, error) = Check(body, await proxy.DomainsAsync(ctx.RequestAborted), false);
            if (error is not null) return error.ToHttp();
            var result = await store.UpdateAsync(id, input!, ctx.RequestAborted);
            return result.Ok ? (result.Value is { } g ? Results.Ok(g) : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapPost("/api/app-grants/{id:guid}/enabled", async (Guid id, EnabledRequest body, AppStore store, AppApplier applier, HttpContext ctx) =>
        {
            if (body.Enabled is not { } on) return new Validator().Also(v => v.Fail("enabled", Validator.Required)).Error!.ToHttp();
            if (!await store.SetEnabledAsync(id, on, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            applier.Poke(urgent: !on);   // switched off: the routes leave the proxy at once, not at the owner's next apply
            return Results.Ok(await store.FindAsync(id, ctx.RequestAborted));
        }).RequireRole(Roles.Admin);

        // {"overlap": false} for a key that was stolen: the old one stops at once instead of after ten minutes
        app.MapPost("/api/app-grants/{id:guid}/rotate-key", async (Guid id, RotateRequest? body, AppStore store, HttpContext ctx) =>
            await store.RotateKeyAsync(id, body?.Overlap ?? true, ctx.RequestAborted) is { } key ? Results.Ok(new { key, overlapMinutes = (body?.Overlap ?? true) ? (int)AppStore.KeyOverlap.TotalMinutes : 0 }) : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        app.MapDelete("/api/app-grants/{id:guid}", async (Guid id, AppStore store, HttpContext ctx) =>
        {
            var result = await store.DeleteAsync(id, ctx.RequestAborted);
            return result.Ok ? (result.Value ? Results.NoContent() : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);
    }

    private static Validator Also(this Validator v, Action<Validator> act) { act(v); return v; }
}
