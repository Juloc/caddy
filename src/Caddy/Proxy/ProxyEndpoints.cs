using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Caddy.Proxy;

public sealed record WriteTestBody(Guid? DomainId, bool? Confirm);
public sealed record ProviderRequest(string? Label, string? CustomerNumber, string? Endpoint, string? ApiKey, string? ApiPassword)
{
    public override string ToString() => $"ProviderRequest {{ Label = {Label}, CustomerNumber = {CustomerNumber}, Endpoint = {Endpoint}, ApiKey = ***, ApiPassword = *** }}";   // a request body must not print its secrets
}
public sealed record DomainRequest(string? Name, string? CertPlan, bool? CoverApex, string? Challenge, Guid? DnsProviderId, bool? Enabled);
public sealed record RouteRequest(
    Guid? DomainId, string? Label, string? PathPrefix, string? Kind, int? Position, bool? Enabled, string? CertSource,
    string? UpstreamHost, int? UpstreamPort, bool? UpstreamTls, bool? UpstreamTlsSkipVerify, bool? PreserveHost,
    string? RedirectTarget, bool? RedirectPermanent, string? CustomText, int? AnswerStatus, string? AnswerBody, string? Note, bool? Protected = null);

/// <summary>
/// Domains, DNS providers and routes: the pattern of every endpoint (who asks, check the input with a <see cref="Validator"/>, call the store, answer with the value
/// or an <see cref="Error"/>). Reading needs a session; every change needs the administrator (SEC-03). A change only edits the data: the proxy changes at the apply.
/// </summary>
internal static class ProxyEndpoints
{
    public static void MapProxyData(this IEndpointRouteBuilder app)
    {
        // ---------- providers
        app.MapGet("/api/dns-providers", async (int? limit, string? cursor, ProxyStore store, HttpContext ctx) =>
            await store.ProvidersPageAsync(PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapPost("/api/dns-providers", async (ProviderRequest body, ProxyStore store, IProxySettingsSource settings, HttpContext ctx) =>
        {
            var v = new Validator();
            var label = v.Text("label", body.Label, 100);
            var customer = v.Text("customerNumber", body.CustomerNumber, 20); if (!ProxyValidator.IsCustomerNumber(customer)) v.Fail("customerNumber", Validator.NotValid);
            var endpoint = Endpoint(v, body.Endpoint, Caddy.Dns.DevSetup.IsOn);
            var key = v.Text("apiKey", body.ApiKey, 200);
            var password = v.Text("apiPassword", body.ApiPassword, 200);
            if (v.Error is { } error) return error.ToHttp();
            return (await store.CreateProviderAsync(label, customer, endpoint, key, password, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapPut("/api/dns-providers/{id:guid}", async (Guid id, ProviderRequest body, ProxyStore store, IProxySettingsSource settings, HttpContext ctx) =>
        {
            var v = new Validator();
            var label = v.Text("label", body.Label, 100);
            var customer = v.Text("customerNumber", body.CustomerNumber, 20); if (!ProxyValidator.IsCustomerNumber(customer)) v.Fail("customerNumber", Validator.NotValid);
            var endpoint = Endpoint(v, body.Endpoint, Caddy.Dns.DevSetup.IsOn);
            var key = v.OptionalText("apiKey", body.ApiKey, 200);
            var password = v.OptionalText("apiPassword", body.ApiPassword, 200);
            if ((key.Length == 0) != (password.Length == 0)) v.Fail(key.Length == 0 ? "apiKey" : "apiPassword", Validator.Required);
            // the stored secret goes with the address it was given for: another address needs both parts again (otherwise "test" would send the old secret to the new place)
            if (v.Ok && await store.FindProviderAsync(id, ctx.RequestAborted) is { } before && (before.Endpoint != endpoint || before.CustomerNumber != customer) && key.Length == 0)
            { v.Fail("apiKey", "provider.secret_again"); v.Fail("apiPassword", "provider.secret_again"); }
            if (v.Error is { } error) return error.ToHttp();
            var result = await store.UpdateProviderAsync(id, label, customer, endpoint, key, password, ctx.RequestAborted);
            return result.Ok ? (result.Value is { } p ? Results.Ok(p) : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/dns-providers/{id:guid}", async (Guid id, ProxyStore store, HttpContext ctx) =>
        {
            var result = await store.DeleteProviderAsync(id, ctx.RequestAborted);
            return result.Ok ? (result.Value ? Results.NoContent() : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapPost("/api/dns-providers/{id:guid}/test", async (Guid id, Caddy.Dns.ProviderChecks checks, HttpContext ctx) =>
            await checks.TestAsync(id, ctx.RequestAborted) is { } result ? Results.Ok(result) : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);

        // the last calls to the provider account, newest first (no secret in them)
        app.MapGet("/api/dns-providers/{id:guid}/calls", async (Guid id, int? limit, ProxyStore store, Caddy.Dns.ProviderCallLog calls, HttpContext ctx) =>
            await store.FindProviderAsync(id, ctx.RequestAborted) is null ? Error.NotFound().ToHttp() : Results.Ok(new { items = await calls.ListAsync(id, limit ?? 50, ctx.RequestAborted) })).RequireRole(Roles.Admin);

        // writes one TXT record and removes it again: asked for explicitly (the page confirms first), never by itself
        app.MapPost("/api/dns-providers/{id:guid}/test-write", async (Guid id, WriteTestBody body, Caddy.Dns.ProviderChecks checks, HttpContext ctx) =>
        {
            if (body.DomainId is not { } domain) return Error.Invalid("dns.no_provider", "Choose a domain.").ToHttp();
            if (body.Confirm != true) return Error.Invalid("dns.confirm_required", "Confirm that one record is written and removed.").ToHttp();   // the server asks too, not only the page
            var who = ctx.Person();
            return (await checks.TestWriteAsync(id, domain, who.UserId, who.UserName, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        // ---------- domains
        app.MapGet("/api/domains", async (int? limit, string? cursor, ProxyStore store, HttpContext ctx) =>
            await store.DomainsPageAsync(PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapPost("/api/domains", async (DomainRequest body, ProxyStore store, HttpContext ctx) =>
        {
            var (domain, error) = await CheckDomain(Guid.Empty, body, store, ctx.RequestAborted);
            return error is not null ? error.ToHttp() : (await store.CreateDomainAsync(domain!, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapPut("/api/domains/{id:guid}", async (Guid id, DomainRequest body, ProxyStore store, HttpContext ctx) =>
        {
            var (domain, error) = await CheckDomain(id, body, store, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            var result = await store.UpdateDomainAsync(domain!, ctx.RequestAborted);
            return result.Ok ? (result.Value is { } d ? Results.Ok(d) : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/domains/{id:guid}", async (Guid id, ProxyStore store, HttpContext ctx) =>
        {
            var result = await store.DeleteDomainAsync(id, ctx.RequestAborted);
            return result.Ok ? (result.Value ? Results.NoContent() : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        // ---------- routes
        app.MapGet("/api/routes", async (Guid? domain, int? limit, string? cursor, ProxyStore store, HttpContext ctx) =>
            await store.RoutesPageAsync(domain, PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapGet("/api/routes/{id:guid}", async (Guid id, ProxyStore store, HttpContext ctx) =>
            await store.FindRouteAsync(id, ctx.RequestAborted) is { } r ? Results.Ok(r) : Error.NotFound().ToHttp());

        app.MapPost("/api/routes", async (RouteRequest body, ProxyStore store, CustomRouteChecker checker, HttpContext ctx) =>
        {
            var (route, error) = await CheckRoute(Guid.Empty, body, store, checker, ctx.RequestAborted);
            return error is not null ? error.ToHttp() : (await store.CreateRouteAsync(route!, ctx.RequestAborted)).ToHttp(Results.Ok);
        }).RequireRole(Roles.Admin);

        app.MapPut("/api/routes/{id:guid}", async (Guid id, RouteRequest body, ProxyStore store, CustomRouteChecker checker, HttpContext ctx) =>
        {
            var (route, error) = await CheckRoute(id, body, store, checker, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            var result = await store.UpdateRouteAsync(route!, ctx.RequestAborted);
            return result.Ok ? (result.Value is { } r ? Results.Ok(r) : Error.NotFound().ToHttp()) : result.Error!.ToHttp();
        }).RequireRole(Roles.Admin);

        app.MapDelete("/api/routes/{id:guid}", async (Guid id, ProxyStore store, HttpContext ctx) =>
            await store.DeleteRouteAsync(id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()).RequireRole(Roles.Admin);
    }

    /// <summary>Plain http to a provider is only for the development setup, which comes from the host environment and not from a setting.</summary>

    private static string Endpoint(Validator v, string? value, bool internalIssuer)
    {
        var s = v.OptionalText("endpoint", value, 200);
        if (!ProxyValidator.IsProviderEndpoint(s)) v.Fail("endpoint", Validator.NotValid);
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !internalIssuer) v.Fail("endpoint", "provider.endpoint_insecure");   // credentials would travel in the clear
        return s;
    }

    private static async Task<(DomainData?, Error?)> CheckDomain(Guid id, DomainRequest body, ProxyStore store, CancellationToken ct)
    {
        var v = new Validator();
        var name = v.Text("name", body.Name, ProxyValidator.MaxHost).ToLowerInvariant();
        var plan = v.OneOf("certPlan", body.CertPlan, ["single", "wildcard"]);
        var challenge = body.Challenge is null && plan == "single" ? "http" : v.OneOf("challenge", body.Challenge, ["http", "dns"]);
        var domain = new DomainData(id, name, plan, body.CoverApex ?? true, challenge, body.DnsProviderId, body.Enabled ?? true);
        if (v.Ok) ProxyValidator.CheckDomain(domain, [.. (await store.ProvidersPageAsync(new PageRequest(PageRequest.MaxLimit, null), ct)).Items.Select(p => new ProviderData(p.Id, p.Kind, p.Label, p.CustomerNumber, p.Endpoint, p.HasSecret))], v);
        return v.Error is { } e ? (null, e) : (domain, null);
    }

    private static async Task<(RouteData?, Error?)> CheckRoute(Guid id, RouteRequest b, ProxyStore store, CustomRouteChecker checker, CancellationToken ct)
    {
        var v = new Validator();
        var domain = b.DomainId is { } did ? await store.FindDomainAsync(did, ct) : null;
        var kind = v.OneOf("kind", b.Kind, RouteKinds.All);
        var route = new RouteData(id, b.DomainId ?? Guid.Empty, (b.Label ?? "").Trim().ToLowerInvariant(), string.IsNullOrWhiteSpace(b.PathPrefix) ? "/" : b.PathPrefix.Trim(), kind,
            b.Position ?? 0, b.Enabled ?? true, b.CertSource ?? "inherit",
            kind == RouteKinds.Proxy ? b.UpstreamHost?.Trim().ToLowerInvariant() : null, kind == RouteKinds.Proxy ? b.UpstreamPort : null,
            kind == RouteKinds.Proxy && (b.UpstreamTls ?? false), kind == RouteKinds.Proxy && (b.UpstreamTlsSkipVerify ?? false), kind == RouteKinds.Proxy && (b.PreserveHost ?? false),
            kind == RouteKinds.Redirect ? b.RedirectTarget?.Trim() : null, kind == RouteKinds.Redirect && (b.RedirectPermanent ?? false),
            kind == RouteKinds.Custom ? b.CustomText : null, null,
            kind == RouteKinds.Answer ? b.AnswerStatus : null, kind == RouteKinds.Answer ? b.AnswerBody ?? "" : null,
            v.OptionalText("note", b.Note, 500), b.Protected ?? false);
        // a custom text is checked by Caddy's own adapter and then by the allow-lists; only an adapted text is stored (the builder never sees a raw one)
        if (kind == RouteKinds.Custom && v.Ok)
        {
            var adapted = await checker.CheckAsync(route.CustomText, ct);
            if (!adapted.Ok) return (null, adapted.Error);
            route = route with { CustomAdapted = adapted.Value };
        }
        if (kind != RouteKinds.Custom || v.Ok) ProxyValidator.CheckRoute(route, domain, v);
        return v.Error is { } e ? (null, e) : (route, null);
    }
}
