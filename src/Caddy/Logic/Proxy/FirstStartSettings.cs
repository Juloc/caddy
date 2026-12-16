using Base.Data;
using RouteData = Caddy.Proxy.RouteData;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Caddy.Proxy;

/// <summary>
/// The two variables of the first start (README, Install): <c>CADDY_BOOT_UPSTREAM</c> (host:port) and <c>CADDY_ACME_ISSUER</c> (<c>internal</c> or <c>acme</c>). Each is written into its setting only when the setting is not set yet, so the owner's
/// later change is never overwritten by a restart. A value that does not pass the setting's own check is ignored with one line in the log.
/// </summary>
public static class FirstStartSettings
{
    public const string BootUpstreamVariable = "CADDY_BOOT_UPSTREAM", AcmeIssuerVariable = "CADDY_ACME_ISSUER", BootRoutesVariable = "CADDY_BOOT_ROUTES";

    /// <summary>The settings the variables ask for, checked: key and JSON value. Pure.</summary>
    public static IReadOnlyList<(string Key, string Json, string Variable)> Wanted(Func<string, string?> variable, Action<string> refused)
    {
        var wanted = new List<(string, string, string)>();
        if (variable(BootUpstreamVariable)?.Trim() is { Length: > 0 } boot)
        {
            if (Caddy.Apps.SetupRules.ParseUpstream(boot) is { } up && CustomRoutes.PlainDial(boot)) wanted.Add((ProxySettingRules.BootUpstream, System.Text.Json.JsonSerializer.Serialize($"{up.Host}:{up.Port}"), BootUpstreamVariable));
            else refused(BootUpstreamVariable);
        }
        if (variable(AcmeIssuerVariable)?.Trim().ToLowerInvariant() is { Length: > 0 } issuer)
        {
            if (issuer is "internal" or "acme") wanted.Add((ProxySettingRules.AcmeIssuer, System.Text.Json.JsonSerializer.Serialize(issuer), AcmeIssuerVariable));
            else refused(AcmeIssuerVariable);
        }
        if (variable(BootRoutesVariable)?.Trim() is { Length: > 0 } routes)
        {
            var entries = Caddy.Apps.SetupRules.ParseBootRoutes(routes, host => refused(BootRoutesVariable + " entry " + host));
            if (entries.Count > 0) wanted.Add((ProxySettingRules.BootRoutes, System.Text.Json.JsonSerializer.Serialize(entries.Select(e => $"{e.Host}={e.Upstream}")), BootRoutesVariable));
        }
        return wanted;
    }

    /// <summary>
    /// The routes of <c>CADDY_BOOT_ROUTES</c> as the owner's own (hand) routes: one domain per name's last two labels (<c>julos.local</c>), plan single, and a route with the label in front of it (none for the domain's own name). The owner sees them on the routes pages and
    /// changes or deletes them like any other. A name that cannot be made (the check of the route or the domain refuses it) is logged and skipped.
    /// </summary>
    public static async Task MakeRoutesAsync(IEnumerable<(string Host, string Upstream)> entries, ProxyStore proxy, ILogger log, CancellationToken ct)
    {
        foreach (var (host, upstream) in entries)
        {
            var labels = host.Split('.');
            var (domainName, label) = (string.Join('.', labels[^2..]), string.Join('.', labels[..^2]));
            var domain = (await proxy.DomainsAsync(ct)).FirstOrDefault(d => d.Name == domainName);
            if (domain is null)
            {
                var made = await proxy.CreateDomainAsync(new DomainData(Guid.Empty, domainName, "single", true, "http", null, true), ct);
                if (!made.Ok) { log.LogWarning("The boot route {Host} was skipped: {Code}", host, made.Error!.Code); continue; }
                domain = made.Value;
            }
            var (up, port) = Caddy.Apps.SetupRules.ParseUpstream(upstream)!.Value;
            var route = new RouteData(Guid.Empty, domain.Id, label, "/", RouteKinds.Proxy, 0, true, "inherit", up, port, false, false, true, null, false, null, null, null, null);
            var v = new Base.Core.Validator();
            ProxyValidator.CheckRoute(route, domain, v);
            if (v.Error is { } bad) { log.LogWarning("The boot route {Host} was skipped: {Code}", host, bad.Code); continue; }
            var created = await proxy.CreateRouteAsync(route, ct);
            if (!created.Ok) log.LogWarning("The boot route {Host} was skipped: {Code}", host, created.Error!.Code);
        }
    }

    /// <summary>Writes what the variables ask for and is not set yet. Never throws.</summary>
    public static async Task ApplyAsync(Func<string, string?> variable, NpgsqlDataSource db, ILogger log, CancellationToken ct = default, ProxyStore? proxy = null)
    {
        try
        {
            foreach (var (key, json, name) in Wanted(variable, n => log.LogWarning("{Variable} is ignored: it is not a valid value.", n)))
                if (await db.ExecAsync("insert into instance_settings (key, value) values ($1, $2::text::jsonb) on conflict (key) do nothing", ct, key, json) == 1)
                {
                    log.LogInformation("{Variable} was written into the setting {Key} (first start).", name, key);
                    // the routes are made once: the setting that has just been written is the sign
                    if (key == ProxySettingRules.BootRoutes && proxy is not null)
                        await MakeRoutesAsync(System.Text.Json.JsonSerializer.Deserialize<string[]>(json)!.Select(e => Caddy.Apps.SetupRules.ParseBootRoute(e)!.Value).Select(r => (r.Host, $"{r.UpstreamHost}:{r.Port}")), proxy, log, ct);
                }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("The first-start variables could not be written ({Kind}).", e.GetType().Name);
        }
    }
}
