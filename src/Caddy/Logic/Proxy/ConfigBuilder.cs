using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Proxy;

/// <summary>
/// Data to configuration: a pure function (no clock, no database, no network). The same data gives the same bytes, always (ARCHITECTURE.md, section 2).
/// Values are put into typed JSON nodes, so there is no quoting to get wrong and no line a value could add: a host with quotes or braces is refused by
/// the validator, and cannot change the structure anyway.
/// </summary>
public static class ConfigBuilder
{
    public const string StagingCa = "https://acme-staging-v02.api.letsencrypt.org/directory";
    /// <summary>How long Caddy waits before it checks a new TXT record at Netcup, and how long it keeps checking (section 5; the old installation's values).</summary>
    public const string NetcupPropagationDelay = "10m", NetcupPropagationTimeout = "15m";
    /// <summary>The one kind whose challenge records the proxy sets itself (its own Go module, with the keys in files). Every other kind is done by the app: the proxy's module "caddyapp" asks it (ARCHITECTURE.md, section 5).</summary>
    public const string NetcupKind = "netcup";
    /// <summary>The name of the proxy's module that asks the app (<c>caddy/appdns</c>).</summary>
    public const string AppDnsModule = "caddyapp";
    /// <summary>The wait for a TXT record that a provider API has set (the app answers after the provider took it): short, not the minutes of a name server that is slow to serve a new record.</summary>
    public const string AppDnsPropagationDelay = "20s", AppDnsPropagationTimeout = "3m";
    /// <summary>How long an open WebSocket or stream of a proxy route lives on after an apply replaced the configuration it came through.</summary>
    public const string StreamCloseDelay = "1h";
    /// <summary>Whether a document names the canary server (a rollback target may not: nothing before the first apply, or an adopted configuration).</summary>
    public static bool HasCanary(string json)
    {
        try { return JsonNode.Parse(json)?["apps"]?["http"]?["servers"] is JsonObject servers && servers.ContainsKey(CanaryServer); }
        catch (System.Text.Json.JsonException) { return false; }
    }

    public const string MainServer = "main", CanaryServer = "canary", AccessLogger = "main";

    /// <summary>The name of the environment placeholder (and of the secret file) that holds one secret of a provider.</summary>
    public static string SecretName(Guid providerId, string part) => $"DNSP_{providerId:N}_{part}";

    /// <summary>
    /// The digest an owner's preview and apply agree on: the configuration without the routes that apps made. An app may add or change a route between the owner's preview and apply;
    /// that must not make the apply fail with "the data changed after the preview". <paramref name="fallback"/> when the reduced data cannot be built.
    /// </summary>
    public static string ExpectDigest(Snapshot data, ProxySettings settings, string fallback)
    {
        // the ranges of the block lists and countries are refreshed by the app by itself: they are not part of what a preview and an apply must agree on (section 12)
        var noApps = data.Routes.All(r => r.MadeBy is null);
        // a wait page mark (section 15) is set and cleared by the door of the apps and by the expiry, on any route: it is no part of what an owner's preview and apply agree on
        var marked = data.Routes.Any(r => r.Maintenance || r.MaintenanceDetails is not null);
        if (marked) data = data with { Routes = [.. data.Routes.Select(r => r with { Maintenance = false, MaintenanceDetails = null })] };
        var shielded = settings.Shield is { } sh && (sh.ListRanges.Count > 0 || sh.CountryRanges.Count > 0 || sh.Never.Count > 0);
        if (noApps && !shielded && !marked) return fallback;
        var d = noApps ? data : data with { Routes = [.. data.Routes.Where(r => r.MadeBy is null)] };
        var s = shielded ? settings with { Shield = settings.Shield!.Placeholder() } : settings;
        return BuildCache.Build(d, s) is { Ok: true } built ? built.Value.Digest : fallback;
    }

    public static Result<ProxyConfig> Build(Snapshot data, ProxySettings settings)
    {
        if (ProxyValidator.Validate(data, settings.CustomHandlers) is { } error) return error;
        if (Caddy.Shield.Shield.Validate(settings.Shield) is { } shieldError) return shieldError;
        // a protected route needs the address people sign in at: without it the gate could only send them nowhere
        var enabledDomains = data.Domains.Where(d => d.Enabled).Select(d => d.Id).ToHashSet();
        if (string.IsNullOrEmpty(settings.AppUrl) && data.Routes.Where(r => r.Enabled && r.Protected && enabledDomains.Contains(r.DomainId)).ToList() is { Count: > 0 } open)
        {
            var v = new Base.Core.Validator();
            foreach (var r in open) v.Fail($"routes.{r.Id:N}.protected", "gate.not_configured");
            return v.Error!;
        }
        // the app's own host cannot be protected: the sign-in is served there, so the gate would lock everybody out of it
        if (!string.IsNullOrEmpty(settings.AppUrl) && Uri.TryCreate(settings.AppUrl, UriKind.Absolute, out var appUri))
        {
            var own = new Base.Core.Validator(); var on = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
            foreach (var r in data.Routes.Where(r => r.Enabled && r.Protected && on.ContainsKey(r.DomainId)))
                if (Gate.GateRules.HostMatches(ProxyValidator.HostOf(on[r.DomainId], r), appUri.Host)) own.Fail($"routes.{r.Id:N}.protected", "gate.own_host");
            if (own.Error is { } locked) return locked;
        }

        // values Caddy would expand or dial must be plain: the settings are checked again here, whatever stored them
        if (settings.AcmeEmail is { } mail && !ProxyValidator.IsEmail(mail)) return Error.Invalid("settings.invalid", "The e-mail address is not valid.");
        if (!Protection.ProtectionSettings.PairOk(settings.GuardWindow, settings.GuardBlock)) return Error.Invalid("guard.pair", "The block lasts too long for this window.");
        if (settings.GuardEnabled && (settings.GuardRequests < Protection.ProtectionSettings.MinGuardRequests || settings.GuardBurst < Protection.ProtectionSettings.MinGuardBurst)) return Error.Invalid("guard.floor", "The limiter is set lower than it may be.");
        if (settings.GuardAllowlist?.Any(x => !Protection.AddressRules.IsAddressOrNetwork(x)) == true || settings.GuardTrustedProxy?.Any(x => !Protection.AddressRules.IsAddressOrNetwork(x)) == true) return Error.Invalid("settings.invalid", "An address list is not valid.");
        if (settings.HomeAddresses?.Any(x => !Protection.AddressRules.IsAddressOrNetwork(x)) == true || settings.Gateways?.Any(x => Protection.AddressRules.Normalize(x) is null) == true) return Error.Invalid("settings.invalid", "An address list is not valid.");
        if (!CustomRoutes.PlainDial(settings.AppUpstream)) return Error.Invalid("settings.invalid", "The address of the app is not a host and a port.");
        if (!settings.DevSetup)   // plain http to a provider is the development setup of the host (CADDY_DEVELOPMENT), never a setting that somebody can store (review of milestone 4, point 12)
        {
            var v = new Base.Core.Validator();
            var usedProviders = data.Domains.Where(d => d.Enabled && d.Challenge == "dns").Select(d => d.DnsProviderId).ToHashSet();
            foreach (var p in data.Providers.Where(p => usedProviders.Contains(p.Id) && p.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) v.Fail($"providers.{p.Id:N}.endpoint", "provider.endpoint_insecure");
            if (v.Error is { } insecure) return insecure;   // credentials would travel in the clear: plain http is only for the internal issuer (development)
        }
        var domains = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
        var routes = data.Routes.Where(r => r.Enabled && domains.ContainsKey(r.DomainId)).Select(r => (Route: r, Domain: domains[r.DomainId])).ToList();

        var managed = Managed(domains, routes);
        // the first start (section 16): no domain at all and a boot upstream; then a visit by IP address leads there, over https with the internal issuer for the address
        var boot = settings.BootUpstream is not null && data.Domains.All(d => ProxyValidator.IsLocalName(d.Name));

        var root = new JsonObject
        {
            ["admin"] = new JsonObject { ["listen"] = settings.AdminListen },
            ["apps"] = new JsonObject
            {
                ["http"] = Http(routes, settings, boot ? settings.BootUpstream : null),
                ["tls"] = Tls(domains.Values.ToList(), managed, data.Providers, settings, boot),
            },
            ["logging"] = Logging(settings),
        };
        var json = Canonical.Write(root);
        return new ProxyConfig(json, Canonical.Digest(json));
    }

    /// <summary>The names that need an explicit certificate, per domain: the plan's wildcard and what a route asks for on its own.</summary>
    private static Dictionary<Guid, SortedSet<string>> Managed(Dictionary<Guid, DomainData> domains, List<(RouteData Route, DomainData Domain)> routes)
    {
        var managed = new Dictionary<Guid, SortedSet<string>>();
        foreach (var d in domains.Values)
        {
            var names = managed[d.Id] = new SortedSet<string>(StringComparer.Ordinal);
            if (d.CertPlan == "wildcard")
            {
                names.Add("*." + d.Name); if (d.CoverApex) names.Add(d.Name);
                foreach (var x in d.Extra) names.Add($"*.{x}.{d.Name}");   // the extra wildcards: routes "a.x" are covered by these (same policy, same DNS issuer)
            }
        }
        foreach (var (r, d) in routes)
            if (ProxyValidator.ResolveCertificate(d, r).OwnName is { } own) managed[d.Id].Add(own);
        return managed;
    }

    /// <summary>Every name that gets an explicit certificate, for the warnings and the certificate list.</summary>
    public static IReadOnlyList<string> ManagedNames(Snapshot data)
    {
        var domains = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
        var routes = data.Routes.Where(r => r.Enabled && domains.ContainsKey(r.DomainId)).Select(r => (Route: r, Domain: domains[r.DomainId])).ToList();
        return [.. Managed(domains, routes).Values.SelectMany(x => x).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The names the proxy gets a certificate for by the DNS challenge through the app: the names of the enabled domains that are proven by DNS with a provider other than Netcup, as the challenge sees them (a wildcard
    /// "*.x" asks at the name "x"), with the domain row each belongs to. The door of the app sets a challenge record for these names and no others.
    /// </summary>
    public static IReadOnlyList<(DomainData Domain, string Name)> AppDnsNames(Snapshot data)
    {
        var domains = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
        var routes = data.Routes.Where(r => r.Enabled && domains.ContainsKey(r.DomainId)).Select(r => (Route: r, Domain: domains[r.DomainId])).ToList();
        var result = new List<(DomainData, string)>();
        foreach (var (id, names) in Managed(domains, routes))
        {
            var d = domains[id];
            if (d.Challenge != "dns" || ProxyValidator.IsLocalName(d.Name) || data.Providers.FirstOrDefault(p => p.Id == d.DnsProviderId) is not { } provider || provider.Kind == NetcupKind) continue;
            foreach (var n in names) result.Add((d, n.StartsWith("*.", StringComparison.Ordinal) ? n[2..] : n));
        }
        return [.. result.Distinct()];
    }

    // ---------- http

    private static JsonObject Http(List<(RouteData Route, DomainData Domain)> routes, ProxySettings settings, string? bootUpstream = null)
    {
        var ordered = routes
            .Select(x => (x.Route, x.Domain, Host: ProxyValidator.HostOf(x.Domain, x.Route)))
            .OrderBy(x => ProxyValidator.IsWildcardLabel(x.Route.Label) ? 1 : 0)      // exact names before wildcards
            .ThenBy(x => x.Host, StringComparer.Ordinal)
            .ThenByDescending(x => x.Route.PathPrefix.Length)                          // the longest prefix wins
            .ThenBy(x => x.Route.Position)
            .ThenBy(x => x.Route.Id);

        var protectedHosts = ordered.Where(x => x.Route.Protected).Select(x => x.Host).ToHashSet(StringComparer.Ordinal);
        var list = new JsonArray();
        // the guard: the limiter and the block list, for every request on every host, before anything else (the module itself is unchanged: section 5)
        // always there: with the limiter "off" it only has a very high limit, because the same handler serves the block list and the owner's allow-list (review of milestone 4, point 5)
        // in front of it in the same route, so a refused request has them too: the few values of a request that the access log keeps (it keeps no headers)
        list.Add(new JsonObject { ["handle"] = new JsonArray([.. LogFieldHandlers(), GuardHandler(settings)]) });
        // first of all, for every host and every route: a client cannot bring the headers the gate speaks in (they would reach an upstream as if the proxy had set them),
        // and the door of the gate is not reachable from outside at all (the secret is the second line, not the only one)
        list.Add(new JsonObject { ["handle"] = new JsonArray(new JsonObject { ["handler"] = "headers", ["request"] = new JsonObject { ["delete"] = new JsonArray(GateHeaders.Select(h => (JsonNode)h).ToArray()) } }) });
        list.Add(new JsonObject { ["match"] = new JsonArray(new JsonObject { ["path"] = new JsonArray("/api/gate", "/api/gate/*") }), ["handle"] = new JsonArray(Static(404, "Not found")), ["terminal"] = true });
        // the door the proxy's own module asks to set a challenge record (/api/acme) is for the internal network only: no host passes it from outside (the token is the second line). Always there, like the door of the gate: the door and its token exist in every setup
        list.Add(new JsonObject { ["match"] = new JsonArray(new JsonObject { ["path"] = new JsonArray(Caddy.Dns.AcmeDnsRules.Prefix, Caddy.Dns.AcmeDnsRules.Prefix + "/*") }), ["handle"] = new JsonArray(Static(404, "Not found")), ["terminal"] = true });
        // the door of the apps (/api/apps/v1) is this app's own: on a host whose route leads to this app it is not reachable from outside (the apps call the app on the internal network).
        // Other hosts pass /api/apps through to their upstream: another service (the hub) serves that path itself.
        foreach (var host in ordered.Where(x => IsThisApp(x.Route, settings)).Select(x => x.Host).Distinct(StringComparer.Ordinal))
            list.Add(new JsonObject { ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(host), ["path"] = new JsonArray("/api/apps", "/api/apps/*") }), ["handle"] = new JsonArray(Static(404, "Not found")), ["terminal"] = true });
        // the block lists and the country rules: before the gate's doors and every route of the owner (section 12)
        foreach (var shieldRoute in ShieldRoutes(settings.Shield, AbroadExceptions(ordered.Select(x => (x.Route, x.Host))), settings.Gateways, WorldHosts(ordered.Select(x => (x.Route, x.Host))))) list.Add(shieldRoute);
        foreach (var host in ordered.Where(x => x.Route.Protected).Select(x => x.Host).Distinct(StringComparer.Ordinal)) foreach (var gateRoute in GateRoutes(host, settings)) list.Add(gateRoute);
        var home = HomeRanges(settings);
        foreach (var (r, _, host) in ordered)
        {
            if (r.HomeOnly) list.Add(HomeRefusal(r, host, home, settings.Gateways));   // before the route (and so before its gate): a client from outside never gets as far as a sign-in
            list.Add(RouteJson(r, host, settings, protectedHosts));
        }
        // a host nobody owns; while the instance has no domain and a boot upstream is set, every visit (by IP address, the only way in) leads to JulOS's setup page instead
        list.Add(new JsonObject { ["handle"] = new JsonArray(bootUpstream is null ? Static(404, "Not found") : BootProxy(bootUpstream)) });
        StripMarker(list);

        return new JsonObject
        {
            ["servers"] = new JsonObject
            {
                [MainServer] = MainServerJson(settings, list, WaitRoutes(ordered.Select(x => (x.Route, x.Host)))),
                // the canary of the verify step: its own port, never published, one fixed answer, nothing else
                [CanaryServer] = new JsonObject
                {
                    ["listen"] = new JsonArray(":" + settings.CanaryPort),
                    ["automatic_https"] = new JsonObject { ["disable"] = true },
                    ["routes"] = new JsonArray(new JsonObject { ["handle"] = new JsonArray(Static(200, "ok", escape: false)) }),
                },
            },
        };
    }

    // the underscore spellings too: some upstreams (CGI-style) treat Remote_User like Remote-User
    /// <summary>
    /// The main server. With front proxies named in <c>guard.trustedProxy</c> the server believes <c>X-Forwarded-For</c> only from them (strict, right-most untrusted address), the same rule the guard applies
    /// itself, so the access log's client address, the guard's and the rating's agree (review of milestone 4, point 6).
    /// </summary>
    private static JsonObject MainServerJson(ProxySettings settings, JsonArray routes, JsonArray waitRoutes)
    {
        var server = new JsonObject
        {
            ["listen"] = new JsonArray(":443"),
            ["logs"] = new JsonObject { ["default_logger_name"] = AccessLogger },
            ["routes"] = routes,
        };
        // the wait page for a dial error (section 15); the key is not there while no route has the mark, so the document is the same as before
        if (waitRoutes.Count > 0) server["errors"] = new JsonObject { ["routes"] = waitRoutes };
        if (settings.GuardTrustedProxy is { Count: > 0 } t)
        {
            server["trusted_proxies"] = new JsonObject { ["source"] = "static", ["ranges"] = new JsonArray(t.Select(x => (JsonNode)x).ToArray()) };
            server["trusted_proxies_strict"] = 1;   // an integer in this Caddy version (found by the proof by running: a boolean is refused)
            server["client_ip_headers"] = new JsonArray("X-Forwarded-For");
        }
        return server;
    }

    /// <summary>The ranges of the home network (section 13): the private and loopback ranges, then the owner's own addresses; sorted and without doubles, so the same data gives the same bytes.</summary>
    public static readonly string[] PrivateRanges = ["10.0.0.0/8", "127.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1/128", "fc00::/7"];

    public const string HomeOnlyText = "Only reachable from the home network.";

    internal static string[] HomeRanges(ProxySettings s) => [.. PrivateRanges.Concat(GatewayEntries.Without(s.HomeAddresses ?? [], s.Gateways)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// A route that only the home network may use: the same host (and path) as the route, for a client that is in none of the home ranges, or that is one of the <paramref name="gateways"/> (a second matcher set of the same host and path; the sets of a match are ORed), 403 and nothing else.
    /// <c>client_ip</c> honours the trusted front proxies like every other matcher of the document.
    /// </summary>
    private static JsonObject HomeRefusal(RouteData r, string host, string[] ranges, IReadOnlyList<string>? gateways)
    {
        JsonObject Base()
        {
            var m = new JsonObject { ["host"] = new JsonArray(host) };
            if (r.PathPrefix != "/") m["path"] = new JsonArray(r.PathPrefix, r.PathPrefix + "/*");
            return m;
        }
        var matcher = Base();
        matcher["not"] = new JsonArray(new JsonObject { ["client_ip"] = new JsonObject { ["ranges"] = new JsonArray(ranges.Select(x => (JsonNode)x).ToArray()) } });
        var match = new JsonArray(matcher);
        if (gateways is { Count: > 0 })
        {
            var second = Base();
            second["client_ip"] = new JsonObject { ["ranges"] = new JsonArray(gateways.Select(x => (JsonNode)x).ToArray()) };
            match.Add(second);
        }
        return new JsonObject { ["match"] = match, ["handle"] = new JsonArray(Static(403, HomeOnlyText)), ["terminal"] = true };
    }

    /// <summary>The limit of a limiter that is switched off: so high that nobody meets it.</summary>
    public const int OffRequests = 10_000_000;

    private static JsonObject GuardHandler(ProxySettings s)
    {
        var h = new JsonObject
        {
            ["handler"] = "caddy_ui_guard", ["requests"] = s.GuardEnabled ? s.GuardRequests : OffRequests, ["window"] = s.GuardEnabled ? s.GuardWindow : "1m", ["burst"] = s.GuardEnabled ? s.GuardBurst : 0, ["block"] = s.GuardBlock,
            ["blocklist_file"] = s.GuardBlocklistFile, ["event_log"] = s.GuardEventLog,
        };
        if (s.GuardTrustedProxy is { Count: > 0 } t) h["trusted_proxy"] = new JsonArray(t.Select(x => (JsonNode)x).ToArray());
        if (s.GuardAllowlist is { Count: > 0 } a) h["allowlist"] = new JsonArray(a.Select(x => (JsonNode)x).ToArray());
        return h;
    }

    /// <summary>The paths that skip the country rule: the host and the exact path of each live route that names one (a route that is home-only never does), sorted and without doubles, so the same data gives the same bytes.</summary>
    internal static IReadOnlyList<(string Host, string Path)> AbroadExceptions(IEnumerable<(RouteData Route, string Host)> routes) =>
        [.. routes.Where(x => x.Route.AbroadPath is { Length: > 0 } && !x.Route.HomeOnly).Select(x => (x.Host, Path: x.Route.AbroadPath!)).Distinct()
            .OrderBy(x => x.Host, StringComparer.Ordinal).ThenBy(x => x.Path, StringComparer.Ordinal)];

    /// <summary>The hosts reachable from every country (section 12): the host of each route marked world (a home-only route never counts), sorted and without doubles.</summary>
    internal static IReadOnlyList<string> WorldHosts(IEnumerable<(RouteData Route, string Host)> routes) =>
        [.. routes.Where(x => x.Route.World && !x.Route.HomeOnly).Select(x => x.Host).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)];

    /// <summary>
    /// The routes of the block lists and the country rules (section 12), in Caddy's own matcher: blocked is "in the ranges and not in the never-set", or in allow mode
    /// "not in the allowed ranges and not in the never-set". None when nothing is on. The block list refusal comes first and has no exception. The country refusal (both modes) has one more set
    /// in its "not" for each of <paramref name="abroad"/>: the host, the exact path and the method POST, so a POST to exactly that host and path is not refused by country (the sets of a "not" are ORed:
    /// it is true when none of them matches); a GET, another path or another host still is.
    /// </summary>
    internal static IEnumerable<JsonObject> ShieldRoutes(Caddy.Shield.Shield? s, IReadOnlyList<(string Host, string Path)>? abroad = null, IReadOnlyList<string>? gateways = null, IReadOnlyList<string>? world = null)
    {
        if (s is null) yield break;
        var never = Caddy.Shield.Nets.NeverAlways.Concat(GatewayEntries.Without(s.Never, gateways)).Distinct(StringComparer.Ordinal).ToArray();
        JsonObject Ranges(IEnumerable<string> r) => new() { ["client_ip"] = new JsonObject { ["ranges"] = new JsonArray(r.Select(x => (JsonNode)x).ToArray()) } };
        JsonObject Refuse(JsonObject match, string text, string marker) => new() { ["match"] = new JsonArray(match), ["handle"] = new JsonArray(Static(403, text, marker: marker)), ["terminal"] = true };
        JsonObject RefuseAny(JsonArray match, string text, string marker) => new() { ["match"] = match, ["handle"] = new JsonArray(Static(403, text, marker: marker)), ["terminal"] = true };
        JsonObject InAndNotNever(IEnumerable<string> r) { var m = Ranges(r); m["not"] = new JsonArray(Ranges(never)); return m; }
        if (s.ListRanges.Count > 0) yield return Refuse(InAndNotNever(s.ListRanges), "Blocked by a block list.", Caddy.Statistics.Refusal.List);
        if (!s.CountriesActive) yield break;
        JsonArray AbroadSets(JsonArray sets)
        {
            foreach (var h in world ?? []) sets.Add(new JsonObject { ["host"] = new JsonArray(h) });
            foreach (var x in abroad ?? []) sets.Add(new JsonObject { ["host"] = new JsonArray(x.Host), ["path"] = new JsonArray(x.Path), ["method"] = new JsonArray("POST") });
            return sets;
        }
        JsonArray NotSets(JsonObject first) => AbroadSets(new JsonArray(first));
        // a gateway address says nothing about who the client is: it is refused by country too, with the same exception for a webhook (a second matcher set, ORed with the first)
        JsonArray WithGateways(JsonObject first)
        {
            var match = new JsonArray(first);
            if (gateways is not { Count: > 0 }) return match;
            var gate = Ranges(gateways);
            if (abroad is { Count: > 0 } || world is { Count: > 0 }) gate["not"] = AbroadSets(new JsonArray());
            match.Add(gate);
            return match;
        }
        if (s.CountryMode == Caddy.Shield.Shield.Block && s.CountryRanges.Count > 0)
        {
            var m = Ranges(s.CountryRanges);
            m["not"] = NotSets(Ranges(never));
            yield return RefuseAny(WithGateways(m), "Not available from your country.", Caddy.Statistics.Refusal.Country);
        }
        if (s.CountryMode == Caddy.Shield.Shield.Allow && s.CountryRanges.Count > 0)
            yield return RefuseAny(WithGateways(new JsonObject { ["not"] = NotSets(Ranges(s.CountryRanges.Concat(never))) }), "Not available from your country.", Caddy.Statistics.Refusal.Country);
    }

    private static readonly string[] GateHeaders = ["Remote-User", "X-Gate-Secret", "X-Gate-Host", "X-Gate-Client", "Remote_User", "X_Gate_Secret", "X_Gate_Host", "X_Gate_Client"];

    /// <summary>Headers an upstream commonly believes about who the visitor is. On a host with a sign-in none of them is taken from outside (<c>Remote-User</c> is the gate's own: gone before every route, set only from the gate's answer).</summary>
    private static readonly string[] IdentityHeaders =
    [
        "Remote-Email", "Remote-Name", "Remote-Groups", "Remote_Email", "Remote_Name", "Remote_Groups",
        "X-Remote-User", "X_Remote_User", "X-Forwarded-User", "X_Forwarded_User", "X-Forwarded-Email", "X_Forwarded_Email", "X-Forwarded-Groups", "X_Forwarded_Groups", "X-Forwarded-Preferred-Username",
        "X-Auth-User", "X_Auth_User", "X-Auth-Email", "X-Auth-Request-*", "X-Authentik-*", "X-WebAuth-*",
    ];

    /// <summary>The secret of the gate as the proxy reads it: from the file the app writes next to the DNS secrets, at every request. It is not in the document.</summary>
    public static string GateSecretPlaceholder(ProxySettings s) => "{file." + s.ProxySecretDirectory + "/GATE_SECRET}";

    private static JsonObject ToApp(ProxySettings s, string uri) => new()
    {
        ["handler"] = "reverse_proxy",
        ["upstreams"] = new JsonArray(new JsonObject { ["dial"] = s.AppUpstream }),
        ["rewrite"] = new JsonObject { ["method"] = "GET", ["uri"] = uri },
        ["headers"] = new JsonObject
        {
            ["request"] = new JsonObject
            {
                ["set"] = new JsonObject
                {
                    ["Host"] = new JsonArray("{http.reverse_proxy.upstream.hostport}"),
                    ["X-Gate-Secret"] = new JsonArray(GateSecretPlaceholder(s)),
                    ["X-Gate-Host"] = new JsonArray("{http.request.hostport}"),
                    ["X-Gate-Client"] = new JsonArray("{http.vars.client_ip}"),
                    ["X-Forwarded-Uri"] = new JsonArray("{http.request.uri}"),
                },
            },
        },
    };

    /// <summary>The two doors on a protected host: where the ticket is handed over, and where the gate session ends.</summary>
    private static IEnumerable<JsonObject> GateRoutes(string host, ProxySettings s)
    {
        yield return new JsonObject
        {
            ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(host), ["path"] = new JsonArray("/__gate/accept") }),
            ["handle"] = new JsonArray(ToApp(s, "/api/gate/accept?{http.request.uri.query}")), ["terminal"] = true,
        };
        yield return new JsonObject
        {
            ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(host), ["path"] = new JsonArray("/__gate/out") }),
            ["handle"] = new JsonArray(ToApp(s, "/api/gate/out")), ["terminal"] = true,
        };
    }

    /// <summary>
    /// What a protected route asks first: the app's gate (the shape Caddy's forward_auth makes, confirmed with /adapt). A 2xx answer that names a user lets the request on and the
    /// upstream gets Remote-User from the answer; a 2xx answer without one is refused; any other answer (the redirect to the sign-in) goes to the browser instead. Then the request
    /// is cleaned (<see cref="CleanRequest"/>).
    /// </summary>
    private static JsonArray GateHandlers(RouteData r, ProxySettings s)
    {
        var check = ToApp(s, "/api/gate/check?route=" + r.Id.ToString("D"));
        check["handle_response"] = new JsonArray(new JsonObject
        {
            ["match"] = new JsonObject { ["status_code"] = new JsonArray(2) },
            ["routes"] = new JsonArray(
                new JsonObject { ["handle"] = new JsonArray(new JsonObject { ["handler"] = "vars" }) },
                // no user, no pass
                new JsonObject
                {
                    ["match"] = new JsonArray(new JsonObject { ["vars"] = new JsonObject { ["{http.reverse_proxy.header.Remote-User}"] = new JsonArray("") } }),
                    ["handle"] = new JsonArray(Static(403, "The sign-in named no user.")),
                    ["terminal"] = true,
                },
                new JsonObject { ["handle"] = new JsonArray(new JsonObject { ["handler"] = "headers", ["request"] = new JsonObject { ["delete"] = new JsonArray("Remote-User") } }) },
                new JsonObject { ["handle"] = new JsonArray(new JsonObject { ["handler"] = "headers", ["request"] = new JsonObject { ["set"] = new JsonObject { ["Remote-User"] = new JsonArray("{http.reverse_proxy.header.Remote-User}") } } }) }),
        });
        return new JsonArray(check, CleanRequest());
    }

    /// <summary>What no upstream on a host with a sign-in gets from outside: the gate's cookies (whatever the case of their names) and the <see cref="IdentityHeaders"/>.</summary>
    private static JsonObject CleanRequest() => new()
    {
        ["handler"] = "headers",
        ["request"] = new JsonObject { ["delete"] = new JsonArray(IdentityHeaders.Select(h => (JsonNode)h).ToArray()), ["replace"] = new JsonObject { ["Cookie"] = new JsonArray(new JsonObject { ["search_regexp"] = @"(?i)(?:^|;\s*)__Host-gate(?:-nonce|-out)?=[^;]*", ["replace"] = "" }) } },
    };

    private static JsonObject RouteJson(RouteData r, string host, ProxySettings settings, HashSet<string> protectedHosts)
    {
        var matcher = new JsonObject { ["host"] = new JsonArray(host) };
        if (r.PathPrefix != "/") matcher["path"] = new JsonArray(r.PathPrefix, r.PathPrefix + "/*");
        return new JsonObject
        {
            ["match"] = new JsonArray(matcher),
            // on a host that has a protected route the others are cleaned as well: the cookie is the host's, not the route's
            ["handle"] = r.Protected ? Concat(GateHandlers(r, settings), Handlers(r)) : protectedHosts.Contains(host) ? Concat(new JsonArray(CleanRequest()), Handlers(r)) : Handlers(r),
            ["terminal"] = true,
        };
    }

    /// <summary>Does this route lead to this app itself (the address the proxy reaches the app at, <see cref="ProxySettings.AppUpstream"/>, or another name of it, <see cref="ProxySettings.AppAliases"/>)?</summary>
    internal static bool IsThisApp(RouteData r, ProxySettings settings)
    {
        var app = Address.Split(settings.AppUpstream, 80);
        return Targets(r).Any(t => t.Port == app.Port && (string.Equals(t.Host, app.Host, StringComparison.OrdinalIgnoreCase) || settings.AppAliases?.Contains(TargetReach.Host(t.Host)) == true));
    }

    /// <summary>Where a route leads: a proxy route's upstream, every upstream a custom route's adapted routes dial; none for a redirect or an answer.</summary>
    internal static IEnumerable<(string Host, int Port)> Targets(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy when r.UpstreamHost is { Length: > 0 } host && r.UpstreamPort is { } port => [(host, port)],
        RouteKinds.Custom => Dials(r.CustomAdapted).Select(d => Address.Split(d, 80)),
        _ => [],
    };

    private static IEnumerable<string> Dials(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => p.Key == "dial" && p.Value is JsonValue v && v.TryGetValue<string>(out var dial) ? new[] { dial } : Dials(p.Value)),
        JsonArray a => a.SelectMany(Dials),
        _ => [],
    };

    private static JsonArray Concat(JsonArray a, JsonArray b) { var all = new JsonArray(); foreach (var x in a.ToList()) { a.Remove(x); all.Add(x); } foreach (var x in b.ToList()) { b.Remove(x); all.Add(x); } return all; }

    private static JsonArray Handlers(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy => new JsonArray(ReverseProxy(r)),
        RouteKinds.Redirect => new JsonArray(Redirect(r)),
        RouteKinds.Answer => new JsonArray(Static(r.AnswerStatus!.Value, r.AnswerBody ?? "")),
        // the adapted routes of the text, embedded as data inside the route's own match (section 2, "Custom routes")
        RouteKinds.Custom => new JsonArray(new JsonObject { ["handler"] = "subroute", ["routes"] = r.CustomAdapted!.DeepClone() }),
        _ => throw new InvalidOperationException("Unknown route kind " + r.Kind),
    };

    // ---------- the wait page (section 15)

    /// <summary>The statuses that mean "the upstream cannot answer": a dial error is 502, no upstream left is 503, a timeout is 504; an upstream that says one of them itself counts the same.</summary>
    public static readonly int[] WaitStatuses = [502, 503, 504];
    public const string WaitText = "Update läuft, gleich wieder da.", WaitLinkText = "Details", WaitRetryAfter = "10";

    /// <summary>The page itself: generic, no name of an app, no outside resource; a refresh every ten seconds; light or dark by the visitor's setting. <paramref name="details"/> (an https address checked by the door) is one small link.</summary>
    public static string WaitPage(string? details)
    {
        var link = details is null ? "" : "<p><a href=\"" + System.Net.WebUtility.HtmlEncode(details) + "\" rel=\"noopener noreferrer\" referrerpolicy=\"no-referrer\">" + WaitLinkText + "</a></p>";
        return "<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta http-equiv=\"refresh\" content=\"10\"><meta name=\"referrer\" content=\"no-referrer\"><title>" + WaitText + "</title>"
            + "<style>:root{color-scheme:light dark}body{margin:0;min-height:100vh;display:grid;place-items:center;padding:1rem;box-sizing:border-box;font:1.125rem/1.5 system-ui,sans-serif;text-align:center;background:#fff;color:#1f1f1f}"
            + "@media(prefers-color-scheme:dark){body{background:#1b1b1b;color:#e8e8e8}}p{margin:.5rem 0}a{color:inherit}</style></head><body><main><p>" + WaitText + "</p>" + link + "</main></body></html>";
    }

    /// <summary>The answer of the wait page: 503 with Retry-After and no-store, so nothing keeps it.</summary>
    private static JsonObject WaitResponse(string? details) => new()
    {
        ["handler"] = "static_response", ["status_code"] = 503, ["body"] = Escape(WaitPage(details)),
        ["headers"] = new JsonObject
        {
            ["Cache-Control"] = new JsonArray("no-store"), ["Content-Type"] = new JsonArray("text/html; charset=utf-8"), ["Retry-After"] = new JsonArray(WaitRetryAfter),
        },
    };

    /// <summary>The routes of the server's <c>errors</c>: per host with the mark (sorted), the wait page when the error is a 502, 503 or 504 (a dial error or no upstream). None when no route has the mark.</summary>
    internal static JsonArray WaitRoutes(IEnumerable<(RouteData Route, string Host)> routes)
    {
        var list = new JsonArray();
        foreach (var g in routes.Where(x => x.Route.Maintenance).GroupBy(x => x.Host, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            list.Add(new JsonObject
            {
                ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(g.Key), ["vars"] = new JsonObject { ["{http.error.status_code}"] = new JsonArray(WaitStatuses.Select(c => (JsonNode)c.ToString()).ToArray()) } }),
                ["handle"] = new JsonArray(WaitResponse(g.Select(x => x.Route.MaintenanceDetails).FirstOrDefault(d => d is not null))),
                ["terminal"] = true,
            });
        return list;
    }

    private static JsonObject BootProxy(string upstream) => new()
    {
        ["handler"] = "reverse_proxy",
        ["upstreams"] = new JsonArray(new JsonObject { ["dial"] = upstream }),
        ["stream_close_delay"] = StreamCloseDelay,
    };

    private static JsonObject ReverseProxy(RouteData r)
    {
        var host = r.UpstreamHost!.Contains(':') ? $"[{r.UpstreamHost}]" : r.UpstreamHost;
        var h = new JsonObject
        {
            ["handler"] = "reverse_proxy",
            ["upstreams"] = new JsonArray(new JsonObject { ["dial"] = $"{host}:{r.UpstreamPort}" }),
            // an apply loads a new configuration; without this Caddy closes every open WebSocket and stream of the old one at once
            // (terminals and remote desktops through the proxy broke at every apply, seen on the real installation 2026-11-27)
            ["stream_close_delay"] = StreamCloseDelay,
        };
        if (r.UpstreamTls)
        {
            var tls = new JsonObject();
            if (r.UpstreamTlsSkipVerify) tls["insecure_skip_verify"] = true;
            h["transport"] = new JsonObject { ["protocol"] = "http", ["tls"] = tls };
        }
        if (r.PreserveHost)
            h["headers"] = new JsonObject { ["request"] = new JsonObject { ["set"] = new JsonObject { ["Host"] = new JsonArray("{http.request.host}") } } };
        // an upstream that answers 502, 503 or 504 itself (section 15); a working answer is never replaced
        if (r.Maintenance)
            h["handle_response"] = new JsonArray(new JsonObject
            {
                ["match"] = new JsonObject { ["status_code"] = new JsonArray(WaitStatuses.Select(c => (JsonNode)c).ToArray()) },
                ["routes"] = new JsonArray(new JsonObject { ["handle"] = new JsonArray(WaitResponse(r.MaintenanceDetails)) }),
            });
        return h;
    }

    /// <summary>
    /// Only the proxy's own refusals carry the marker <c>X-Caddy-Refused</c>: every reverse_proxy in the document (the routes, the gate's call to this app and the handlers of custom routes at any depth)
    /// deletes it from what its upstream answers, so an upstream cannot make a request look refused.
    /// </summary>
    internal static void StripMarker(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray a: foreach (var x in a) StripMarker(x); break;
            case JsonObject o:
                if (o["handler"] is JsonValue hv && hv.TryGetValue<string>(out var name) && name == "reverse_proxy")
                {
                    var headers = o["headers"] as JsonObject ?? (JsonObject)(o["headers"] = new JsonObject());
                    var response = headers["response"] as JsonObject ?? (JsonObject)(headers["response"] = new JsonObject());
                    var del = response["delete"] as JsonArray ?? (JsonArray)(response["delete"] = new JsonArray());
                    if (!del.Any(x => x?.GetValue<string>() == Caddy.Statistics.Refusal.Header)) del.Add(Caddy.Statistics.Refusal.Header);
                }
                foreach (var kv in o.ToList()) StripMarker(kv.Value);
                break;
        }
    }

    private static JsonObject Redirect(RouteData r)
    {
        var target = Escape(r.RedirectTarget!.Replace("{uri}", "\u0001", StringComparison.Ordinal)).Replace("\u0001", "{http.request.uri}", StringComparison.Ordinal);
        return new JsonObject
        {
            ["handler"] = "static_response",
            ["status_code"] = r.RedirectPermanent ? 301 : 302,
            ["headers"] = new JsonObject { ["Location"] = new JsonArray(target) },
        };
    }

    /// <summary>A fixed answer. Caddy replaces placeholders in the body, so a stored text must not be able to ask for one (for example the proxy's environment): braces are escaped.</summary>
    private static JsonObject Static(int status, string body, bool escape = true, string? marker = null)
    {
        var h = new JsonObject { ["handler"] = "static_response", ["status_code"] = status };
        // A refusal of the proxy says which rule refused (the access log keeps the header, the statistics count it).
        if (marker is not null) h["headers"] = new JsonObject { [Caddy.Statistics.Refusal.Header] = new JsonArray(marker) };
        if (body.Length > 0) h["body"] = escape ? Escape(body) : body;
        return h;
    }

    private static string Escape(string s) => s.Replace("{", "\\{", StringComparison.Ordinal);

    // ---------- tls

    private static JsonObject Tls(List<DomainData> domains, Dictionary<Guid, SortedSet<string>> managed, IReadOnlyList<ProviderData> providers, ProxySettings settings, bool boot = false)
    {
        var tls = new JsonObject();
        var automate = managed.Values.SelectMany(x => x).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (automate.Count > 0) tls["certificates"] = new JsonObject { ["automate"] = new JsonArray(automate.Select(n => (JsonNode)n).ToArray()) };

        var policies = new JsonArray();
        foreach (var d in domains.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            // a .local name (mDNS) is served by the internal issuer: no public authority would issue it (section 16)
            if (ProxyValidator.IsLocalName(d.Name) && managed[d.Id].Count > 0)
            {
                policies.Add(new JsonObject { ["subjects"] = new JsonArray(managed[d.Id].Select(n => (JsonNode)n).ToArray()), ["issuers"] = new JsonArray(new JsonObject { ["module"] = "internal" }) });
                continue;
            }
            // names of a domain that is proven by DNS get the issuer with the provider's challenge; the others use the default policy
            if (d.Challenge != "dns" || managed[d.Id].Count == 0) continue;
            var provider = providers.First(p => p.Id == d.DnsProviderId);
            policies.Add(new JsonObject
            {
                ["subjects"] = new JsonArray(managed[d.Id].Select(n => (JsonNode)n).ToArray()),
                ["issuers"] = new JsonArray(Issuer(settings, provider)),
            });
        }
        // everything else; at the first start the address the visit came to gets a certificate of the internal issuer when it is asked for (no name can be known before: it is the machine's own address)
        policies.Add(boot ? new JsonObject { ["issuers"] = new JsonArray(new JsonObject { ["module"] = "internal" }), ["on_demand"] = true } : new JsonObject { ["issuers"] = new JsonArray(Issuer(settings, null)) });
        var automation = new JsonObject { ["policies"] = policies };
        // on demand only after the app said yes (section 16): Caddy asks GET <endpoint>?domain=<name>; a 2xx lets it make the certificate, anything else refuses it
        if (boot) automation["on_demand"] = new JsonObject { ["permission"] = new JsonObject { ["module"] = "http", ["endpoint"] = "http://" + settings.AppUpstream + TlsAsk.Path } };
        tls["automation"] = automation;
        return tls;
    }

    private static JsonObject Issuer(ProxySettings settings, ProviderData? dns)
    {
        if (settings.AcmeIssuer == "internal") return new JsonObject { ["module"] = "internal" };
        var issuer = new JsonObject { ["module"] = "acme" };
        if (!string.IsNullOrEmpty(settings.AcmeEmail)) issuer["email"] = settings.AcmeEmail;
        if (!string.IsNullOrEmpty(settings.AcmeDirectory)) issuer["ca"] = settings.AcmeDirectory;   // development: a harmless local address instead of an authority
        else if (settings.AcmeStaging) issuer["ca"] = StagingCa;
        if (dns is not null)
        {
            JsonObject challenge;
            if (dns.Kind != NetcupKind)
            {
                // the app owns the keys and does the DNS call (section 5): the module only asks the app's internal door with a token it reads from a file. No key, no token, no provider detail in the document
                challenge = new JsonObject { ["provider"] = new JsonObject { ["name"] = AppDnsModule, ["endpoint"] = "http://" + settings.AppUpstream + Caddy.Dns.AcmeDnsRules.Path, ["secret_directory"] = settings.ProxySecretDirectory } };
                if (string.IsNullOrEmpty(settings.AcmeDirectory))   // not for a development authority, whose fake DNS answers at once
                {
                    challenge["propagation_delay"] = AppDnsPropagationDelay;
                    challenge["propagation_timeout"] = AppDnsPropagationTimeout;
                }
            }
            else
            {
                // the secrets are not in the document: the module reads the files named by the placeholders (section 5)
                var provider = new JsonObject
                {
                    ["name"] = dns.Kind,
                    ["customer_number"] = dns.CustomerNumber,
                    ["api_key"] = "{env." + SecretName(dns.Id, "KEY") + "}",
                    ["api_password"] = "{env." + SecretName(dns.Id, "PASS") + "}",
                };
                if (dns.Endpoint.Length > 0) provider["endpoint"] = dns.Endpoint;
                challenge = new JsonObject { ["provider"] = provider };
                // Netcup's name servers take minutes to serve a new TXT record; Caddy's default wait (2 minutes) ends before that and every order fails.
                // The values the old installation used for years. Not for a development authority (AcmeDirectory), whose fake DNS answers at once.
                if (string.IsNullOrEmpty(settings.AcmeDirectory))
                {
                    challenge["propagation_delay"] = NetcupPropagationDelay;
                    challenge["propagation_timeout"] = NetcupPropagationTimeout;
                }
            }
            issuer["challenges"] = new JsonObject { ["dns"] = challenge };
        }
        return issuer;
    }

    // ---------- logging

    /// <summary>The name of the second Caddy log: everything the proxy says about itself (errors, certificates, configuration), never the requests.</summary>
    public const string ProxyLog = "proxy";
    /// <summary>The file name of the proxy's own log, in the folder of the access log (the folder both are shared in).</summary>
    public const string ProxyLogFileName = "proxy.json";

    /// <summary>The proxy's own log file: <c>proxy.json</c> in the folder of the access log (a path of the proxy's container, so always slashes).</summary>
    public static string ProxyLogPath(string accessLogFile)
    {
        var cut = accessLogFile.LastIndexOf('/');
        return (cut >= 0 ? accessLogFile[..(cut + 1)] : "") + ProxyLogFileName;
    }

    /// <summary>
    /// The only header values the access log gets, each as a field of its own (<see cref="Caddy.Statistics.LogFields"/>): the statistics and the protection need the user agent and the content type,
    /// the refusal counter the marker, the target check the address of a redirect. The request's is taken before the other handlers, the answer's on the way back.
    /// </summary>
    private static JsonNode[] LogFieldHandlers()
    {
        static JsonObject Field(string key, string value) => new() { ["handler"] = "log_append", ["key"] = key, ["value"] = value };
        var agent = Field(Caddy.Statistics.LogFields.UserAgent, "{http.request.header.User-Agent}");
        agent["early"] = true;
        // on the way back the last of these writes first: the marker stays at the very end of the line (AccessLine reads it there when a line is too long)
        return
        [
            agent,
            Field(Caddy.Statistics.LogFields.Refused, "{http.response.header." + Caddy.Statistics.Refusal.Header + "}"),
            Field(Caddy.Statistics.LogFields.Location, "{http.response.header.Location}"),
            Field(Caddy.Statistics.LogFields.ContentType, "{http.response.header.Content-Type}"),
        ];
    }

    /// <summary>
    /// The encoder of every log of the proxy, so none holds a key: no headers at all (neither of the request nor of the answer), no query in an address, and the values of
    /// <see cref="LogFieldHandlers"/> cut to what the app reads. All of it happens before a line exists.
    /// </summary>
    private static JsonObject LogEncoder()
    {
        static JsonObject Delete() => new() { ["filter"] = "delete" };
        static JsonObject Keep(string pattern) => new() { ["filter"] = "regexp", ["regexp"] = pattern, ["value"] = "${1}" };
        static JsonObject Address(int max) => Keep("(?s)^([^?#]{0," + max + "}).*$");
        static JsonObject Text(int max) => Keep("(?s)^(.{0," + max + "}).*$");
        return new()
        {
            ["format"] = "filter",
            ["wrap"] = new JsonObject { ["format"] = "json" },
            ["fields"] = new JsonObject
            {
                ["request>uri"] = Address(1000),
                ["uri"] = Address(1000),
                ["request>headers"] = Delete(),
                ["resp_headers"] = Delete(),
                [Caddy.Statistics.LogFields.UserAgent] = Text(200),
                [Caddy.Statistics.LogFields.ContentType] = Text(80),
                [Caddy.Statistics.LogFields.Location] = Address(200),
            },
        };
    }

    private static JsonObject Logging(ProxySettings settings) => new()
    {
        ["logs"] = new JsonObject
        {
            ["access"] = new JsonObject
            {
                ["include"] = new JsonArray("http.log.access." + AccessLogger),
                ["writer"] = new JsonObject { ["output"] = "file", ["filename"] = settings.LogFile, ["mode"] = "0640", ["roll"] = true, ["roll_size_mb"] = 100, ["roll_keep"] = 10 },   // 0640: the app reads the log through the shared group
                // what must never be written is removed before the line exists (the old app cleaned afterwards)
                ["encoder"] = LogEncoder(),
            },
            // stderr (docker logs): the default log as Caddy makes it (every logger, INFO, JSON), only with the same encoder, as an error line names its request
            ["default"] = new JsonObject { ["encoder"] = LogEncoder() },
            // the proxy's own words (errors, certificates, the configuration): all but the requests. Small on purpose (10 MB, three files): the app shows the last lines.
            [ProxyLog] = new JsonObject
            {
                ["exclude"] = new JsonArray("http.log.access"),
                ["level"] = "INFO",
                ["writer"] = new JsonObject { ["output"] = "file", ["filename"] = ProxyLogPath(settings.LogFile), ["mode"] = "0640", ["roll"] = true, ["roll_size_mb"] = 10, ["roll_keep"] = 3 },
                ["encoder"] = LogEncoder(),
            },
        },
    };
}
