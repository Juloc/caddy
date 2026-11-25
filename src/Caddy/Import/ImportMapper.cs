using System.Text.Json.Nodes;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Import;

public sealed record OldProvider(Guid Id, string Type, string Label, JsonNode? Config);
public sealed record OldDomain(Guid Id, string Name, bool Enabled, string DefaultMode, Guid? DnsProviderId, JsonNode? Config);
public sealed record OldRoute(Guid Id, string Name, Guid? DomainId, string Subdomain, string Host, string Kind, bool Enabled, int SortOrder, string CertificateMode, Guid? AccessGroupId, string? AccessGroupName, JsonNode? Config);
public sealed record OldData(IReadOnlyList<OldProvider> Providers, IReadOnlyList<OldDomain> Domains, IReadOnlyList<OldRoute> Routes, IReadOnlyList<OldBlock> Blocks, int Groups, int Credentials);
public sealed record OldBlock(Guid Id, string Address, string Reason, DateTimeOffset? ExpiresAt);
public sealed record PlannedBlock(Guid OldId, string Address, string Reason, DateTimeOffset? ExpiresAt);

public sealed record PlannedProvider(Guid OldId, string Label, string CustomerNumber);
public sealed record PlannedDomain(Guid OldId, string Name, string CertPlan, bool CoverApex, string Challenge, Guid? OldProviderId, bool Enabled);
public sealed record PlannedRoute(Guid OldId, Guid OldDomainId, RouteData Route);
/// <summary>One line of the report. <see cref="Code"/> is stable and has a text in the browser; <see cref="Subject"/> says which row.</summary>
public sealed record ReportItem(string Code, string Subject, string? Detail = null);
public sealed record ImportPlan(IReadOnlyList<PlannedProvider> Providers, IReadOnlyList<PlannedDomain> Domains, IReadOnlyList<PlannedRoute> Routes, IReadOnlyList<ReportItem> Skipped, IReadOnlyList<ReportItem> Notes, IReadOnlyList<PlannedBlock> Blocks);

/// <summary>
/// The old app's rows to the new data (ARCHITECTURE.md, section 7). Pure: it reads nothing and writes nothing. What is not taken over is said in the report,
/// never dropped silently. A route that was behind a sign-in is imported <b>switched off</b>: access protection does not exist here yet, and a protected route
/// must never become public by an import.
/// </summary>
public static class ImportMapper
{
    public static ImportPlan Map(OldData old)
    {
        var skipped = new List<ReportItem>(); var notes = new List<ReportItem>();

        var providers = new List<PlannedProvider>();
        foreach (var p in old.Providers)
        {
            if (!p.Type.Equals("netcup", StringComparison.OrdinalIgnoreCase)) { skipped.Add(new("provider.unsupported", p.Label, p.Type)); continue; }
            var customer = Str(p.Config?["settings"]?["customer_number"]) ?? Str(p.Config?["customer_number"]);
            if (!ProxyValidator.IsCustomerNumber(customer?.Trim())) { skipped.Add(new("provider.no_customer", p.Label)); continue; }
            providers.Add(new(p.Id, Clip(p.Label, 100), Clip(customer!.Trim(), 50)));
            notes.Add(new("provider.secret_to_enter", p.Label));   // the secrets are never taken: the old ones are encrypted with the old app's keys or are references to its environment
        }

        var domains = new List<PlannedDomain>();
        foreach (var d in old.Domains)
        {
            var name = d.Name.Trim().ToLowerInvariant();
            if (!ProxyValidator.IsDomainName(name)) { skipped.Add(new("domain.invalid", d.Name)); continue; }
            var wildcard = d.DefaultMode == "wildcard" && (d.Config?["certificatePlan"]?["wildcard"]?.GetValue<bool>() ?? true);
            var hasProvider = d.DnsProviderId is { } pid && providers.Any(p => p.OldId == pid);
            if (wildcard && !hasProvider) { notes.Add(new("domain.wildcard_without_provider", name)); wildcard = false; }
            var apex = d.Config?["certificatePlan"]?["baseDomain"]?.GetValue<bool>() ?? true;
            domains.Add(new(d.Id, name, wildcard ? "wildcard" : "single", apex, wildcard || hasProvider ? "dns" : "http", hasProvider ? d.DnsProviderId : null, d.Enabled));
        }

        var routes = new List<PlannedRoute>();
        var byDomain = domains.ToDictionary(d => d.OldId);
        var seen = new HashSet<(Guid, string, string)>();
        foreach (var r in old.Routes.OrderBy(r => r.Host, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.SortOrder))
        {
            if (r.DomainId is not { } did || !byDomain.TryGetValue(did, out var dom)) { skipped.Add(new("route.no_domain", r.Host)); continue; }
            var cfg = r.Config ?? new JsonObject();
            var label = r.Subdomain.Trim().ToLowerInvariant();
            var prefix = Str(cfg["pathPrefix"]) is { Length: > 0 } pp ? pp : "/";
            if (prefix.Length > 1) prefix = prefix.TrimEnd('/');
            var cert = r.CertificateMode switch { "wildcard" => "wildcard", "individual" => "own", _ => "inherit" };
            var note = "";
            var enabled = r.Enabled; var protectedRoute = false;
            if (r.AccessGroupId is not null) { enabled = false; protectedRoute = true; note = $"was protected by the group '{r.AccessGroupName}'"; notes.Add(new("route.was_protected", r.Host, r.AccessGroupName)); }
            if ((Str(cfg["healthPath"]) ?? "").Length > 0) notes.Add(new("route.health_dropped", r.Host));

            RouteData? route = null;
            var baseRoute = new RouteData(r.Id, Guid.Empty, label, prefix, "", r.SortOrder, enabled, cert, null, null, false, false, false, null, false, null, null, null, null, note, protectedRoute);
            switch (r.Kind)
            {
                case "proxy":
                    if (ParseUpstream(Str(cfg["upstream"])) is not { } up) { skipped.Add(new("route.upstream_invalid", r.Host, Str(cfg["upstream"]))); continue; }
                    route = baseRoute with { Kind = RouteKinds.Proxy, UpstreamHost = up.Host, UpstreamPort = up.Port, UpstreamTls = up.Tls, UpstreamTlsSkipVerify = up.Tls && (cfg["skipUpstreamTlsVerification"]?.GetValue<bool>() ?? false), PreserveHost = cfg["preserveHost"]?.GetValue<bool>() ?? false };
                    break;
                case "redirect":
                    route = baseRoute with { Kind = RouteKinds.Redirect, RedirectTarget = Str(cfg["redirectTarget"]), RedirectPermanent = cfg["redirectPermanent"]?.GetValue<bool>() ?? true };
                    break;
                case "static" or "static_response":
                    route = baseRoute with { Kind = RouteKinds.Answer, AnswerStatus = cfg["staticStatusCode"]?.GetValue<int>() ?? 200, AnswerBody = Str(cfg["staticBody"]) ?? "" };
                    break;
                case "static_site":
                    skipped.Add(new("route.static_site", r.Host)); continue;   // a mini-site belongs to the project 'pages'
                case "custom":
                    // imported switched off, with a placeholder "adapted" list: the text goes through the full check when the owner switches the route on (every save re-adapts it)
                    route = baseRoute with { Kind = RouteKinds.Custom, Enabled = false, CustomText = Str(cfg["customSnippet"]) ?? "", CustomAdapted = new JsonArray() };
                    notes.Add(new("route.custom_disabled", r.Host));
                    break;
                default: skipped.Add(new("route.kind_unknown", r.Host, r.Kind)); continue;
            }
            // a wrong row is said, not imported: the same rules as for a route made by hand
            var v = new Base.Core.Validator();
            var checkable = route.Kind == RouteKinds.Custom ? route with { Enabled = true } : route;
            var domainData = new DomainData(Guid.Empty, dom.Name, dom.CertPlan, dom.CoverApex, dom.Challenge, null, true);
            ProxyValidator.CheckRoute(checkable with { CustomAdapted = route.Kind == RouteKinds.Custom ? new JsonArray() : null }, domainData, v);
            if (v.Error is { Fields: { } fields }) { skipped.Add(new("route.invalid", r.Host, string.Join(", ", fields.Select(f => f.Key + "=" + f.Value)))); continue; }
            if (route.Enabled && !seen.Add((did, label, prefix))) { skipped.Add(new("route.duplicate", r.Host + (prefix == "/" ? "" : prefix))); continue; }
            routes.Add(new(r.Id, did, route));
        }

        // blocks: only an exact address can be written to the guard's list (it takes no networks); an old block without an end gets 30 days when it is written
        var blocks = new List<PlannedBlock>();
        foreach (var b in old.Blocks)
        {
            var text = b.Address.Trim();
            var single = text.EndsWith("/32") || text.EndsWith("/128") ? text[..text.IndexOf('/')] : text;
            if (single.Contains('/')) { skipped.Add(new("block.network", text)); continue; }
            if (Caddy.Protection.AddressRules.Normalize(single) is not { } ip || !Caddy.Protection.AddressRules.IsBlockable(ip)) { skipped.Add(new("block.invalid", Clip(text, 60))); continue; }
            if (blocks.Any(x => x.Address == ip.ToString())) continue;
            blocks.Add(new(b.Id, ip.ToString(), Caddy.Protection.BlockList.CleanReason(b.Reason), b.ExpiresAt));
        }
        if (old.Groups > 0) notes.Add(new("groups.later", "", old.Groups.ToString()));
        if (old.Credentials > 0) notes.Add(new("credentials.not_taken", "", old.Credentials.ToString()));   // passwords are never taken: people get accounts of this app
        return new ImportPlan(providers, domains, routes, skipped, notes, blocks);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>"http://host:9000", "https://host", "host:9000", "host": the host, the port and whether the connection to it is HTTPS. Null when it is not one of these.</summary>
    public static (string Host, int Port, bool Tls)? ParseUpstream(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        var tls = false; var port = 80;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { tls = true; port = 443; s = s[8..]; }
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        s = s.TrimEnd('/');
        if (s.Contains('/') || s.Contains('@') || s.Contains('{')) return null;
        string host;
        var colon = s.LastIndexOf(':');
        if (colon > 0 && !s.EndsWith(']') && int.TryParse(s[(colon + 1)..], out var p) && p is > 0 and <= 65535) { host = s[..colon]; port = p; }
        else host = s;
        host = host.Trim('[', ']').ToLowerInvariant();
        return ProxyValidator.IsUpstreamHost(host) ? (host, port, tls) : null;
    }
}
