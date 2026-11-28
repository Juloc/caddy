using Base.Accounts;
using Base.Web;
using Base.Web.Auth;
using Base.Web.Settings;

namespace Caddy.Shield;

/// <summary>The lists and countries (ARCHITECTURE.md, section 12). Reading and the refresh need the administrator (the page is part of the protection, which lists addresses).</summary>
internal static class ShieldEndpoints
{
    public static void MapShield(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/shield", async (ShieldService shield, ShieldApplier applier, HttpContext ctx) =>
        {
            var status = await shield.StatusAsync(ctx.RequestAborted);
            return new { status.Lists, status.Country, status.Catalog, status.Continents, status.DevFixtures, applyBlocked = applier.Blocked };
        }).RequireRole(Roles.Admin);

        // "update now": the same fetch as the daily one, at most once an hour per source (without waiting when the development fixtures are used); new data is applied by the applier
        app.MapPost("/api/shield/refresh", async (ShieldService shield, ShieldApplier applier, HttpContext ctx) =>
        {
            var ct = ctx.RequestAborted;
            var lists = await shield.RefreshListsAsync(true, ct);
            var country = await shield.CountriesForceOkAsync(ct) ? await shield.RefreshCountriesAsync(ct) : false;
            if (lists.Count > 0 || country == true) applier.Poke();
            var status = await shield.StatusAsync(ct);
            return new { status.Lists, status.Country, status.Catalog, status.Continents, status.DevFixtures, applyBlocked = applier.Blocked };
        }).RequireRole(Roles.Admin);

        // which country an address is in (the owner can ask about any address; used by the page and the smoke test)
        app.MapGet("/api/shield/country", (string? address) => new { country = CountryLookup.Of(address) }).RequireRole(Roles.Admin);
    }
}
