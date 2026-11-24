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
    public const string MainServer = "main", CanaryServer = "canary", AccessLogger = "main";

    /// <summary>The name of the environment placeholder (and of the secret file) that holds one secret of a provider.</summary>
    public static string SecretName(Guid providerId, string part) => $"DNSP_{providerId:N}_{part}";

    public static Result<ProxyConfig> Build(Snapshot data, ProxySettings settings)
    {
        if (ProxyValidator.Validate(data) is { } error) return error;

        var domains = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
        var routes = data.Routes.Where(r => r.Enabled && domains.ContainsKey(r.DomainId)).Select(r => (Route: r, Domain: domains[r.DomainId])).ToList();

        var managed = Managed(domains, routes);

        var root = new JsonObject
        {
            ["admin"] = new JsonObject { ["listen"] = settings.AdminListen },
            ["apps"] = new JsonObject
            {
                ["http"] = Http(routes, settings),
                ["tls"] = Tls(domains.Values.ToList(), managed, data.Providers, settings),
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
            if (d.CertPlan == "wildcard") { names.Add("*." + d.Name); if (d.CoverApex) names.Add(d.Name); }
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

    // ---------- http

    private static JsonObject Http(List<(RouteData Route, DomainData Domain)> routes, ProxySettings settings)
    {
        var ordered = routes
            .Select(x => (x.Route, x.Domain, Host: ProxyValidator.HostOf(x.Domain, x.Route)))
            .OrderBy(x => ProxyValidator.IsWildcardLabel(x.Route.Label) ? 1 : 0)      // exact names before wildcards
            .ThenBy(x => x.Host, StringComparer.Ordinal)
            .ThenByDescending(x => x.Route.PathPrefix.Length)                          // the longest prefix wins
            .ThenBy(x => x.Route.Position)
            .ThenBy(x => x.Route.Id);

        var list = new JsonArray();
        foreach (var (r, _, host) in ordered) list.Add(RouteJson(r, host));
        list.Add(new JsonObject { ["handle"] = new JsonArray(Static(404, "Not found")) });   // a host nobody owns

        return new JsonObject
        {
            ["servers"] = new JsonObject
            {
                [MainServer] = new JsonObject
                {
                    ["listen"] = new JsonArray(":443"),
                    ["logs"] = new JsonObject { ["default_logger_name"] = AccessLogger },
                    ["routes"] = list,
                },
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

    private static JsonObject RouteJson(RouteData r, string host)
    {
        var matcher = new JsonObject { ["host"] = new JsonArray(host) };
        if (r.PathPrefix != "/") matcher["path"] = new JsonArray(r.PathPrefix, r.PathPrefix + "/*");
        return new JsonObject
        {
            ["match"] = new JsonArray(matcher),
            ["handle"] = Handlers(r),
            ["terminal"] = true,
        };
    }

    private static JsonArray Handlers(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy => new JsonArray(ReverseProxy(r)),
        RouteKinds.Redirect => new JsonArray(Redirect(r)),
        RouteKinds.Answer => new JsonArray(Static(r.AnswerStatus!.Value, r.AnswerBody ?? "")),
        // the adapted routes of the text, embedded as data inside the route's own match (section 2, "Custom routes")
        RouteKinds.Custom => new JsonArray(new JsonObject { ["handler"] = "subroute", ["routes"] = r.CustomAdapted!.DeepClone() }),
        _ => throw new InvalidOperationException("Unknown route kind " + r.Kind),
    };

    private static JsonObject ReverseProxy(RouteData r)
    {
        var host = r.UpstreamHost!.Contains(':') ? $"[{r.UpstreamHost}]" : r.UpstreamHost;
        var h = new JsonObject
        {
            ["handler"] = "reverse_proxy",
            ["upstreams"] = new JsonArray(new JsonObject { ["dial"] = $"{host}:{r.UpstreamPort}" }),
        };
        if (r.UpstreamTls)
        {
            var tls = new JsonObject();
            if (r.UpstreamTlsSkipVerify) tls["insecure_skip_verify"] = true;
            h["transport"] = new JsonObject { ["protocol"] = "http", ["tls"] = tls };
        }
        if (r.PreserveHost)
            h["headers"] = new JsonObject { ["request"] = new JsonObject { ["set"] = new JsonObject { ["Host"] = new JsonArray("{http.request.host}") } } };
        return h;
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
    private static JsonObject Static(int status, string body, bool escape = true)
    {
        var h = new JsonObject { ["handler"] = "static_response", ["status_code"] = status };
        if (body.Length > 0) h["body"] = escape ? Escape(body) : body;
        return h;
    }

    private static string Escape(string s) => s.Replace("{", "\\{", StringComparison.Ordinal);

    // ---------- tls

    private static JsonObject Tls(List<DomainData> domains, Dictionary<Guid, SortedSet<string>> managed, IReadOnlyList<ProviderData> providers, ProxySettings settings)
    {
        var tls = new JsonObject();
        var automate = managed.Values.SelectMany(x => x).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (automate.Count > 0) tls["certificates"] = new JsonObject { ["automate"] = new JsonArray(automate.Select(n => (JsonNode)n).ToArray()) };

        var policies = new JsonArray();
        foreach (var d in domains.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            // names of a domain that is proven by DNS get the issuer with the provider's challenge; the others use the default policy
            if (d.Challenge != "dns" || managed[d.Id].Count == 0) continue;
            var provider = providers.First(p => p.Id == d.DnsProviderId);
            policies.Add(new JsonObject
            {
                ["subjects"] = new JsonArray(managed[d.Id].Select(n => (JsonNode)n).ToArray()),
                ["issuers"] = new JsonArray(Issuer(settings, provider)),
            });
        }
        policies.Add(new JsonObject { ["issuers"] = new JsonArray(Issuer(settings, null)) });   // everything else
        tls["automation"] = new JsonObject { ["policies"] = policies };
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
            // the secrets are not in the document: the module reads the files named by the placeholders (section 5)
            var provider = new JsonObject
            {
                ["name"] = dns.Kind,
                ["customer_number"] = dns.CustomerNumber,
                ["api_key"] = "{env." + SecretName(dns.Id, "KEY") + "}",
                ["api_password"] = "{env." + SecretName(dns.Id, "PASS") + "}",
            };
            if (dns.Endpoint.Length > 0) provider["endpoint"] = dns.Endpoint;
            issuer["challenges"] = new JsonObject { ["dns"] = new JsonObject { ["provider"] = provider } };
        }
        return issuer;
    }

    // ---------- logging

    private static JsonObject Logging(ProxySettings settings) => new()
    {
        ["logs"] = new JsonObject
        {
            ["access"] = new JsonObject
            {
                ["include"] = new JsonArray("http.log.access." + AccessLogger),
                ["writer"] = new JsonObject { ["output"] = "file", ["filename"] = settings.LogFile, ["roll"] = true, ["roll_size_mb"] = 100, ["roll_keep"] = 10 },
                // what must never be written: removed before the line exists (the old app cleaned afterwards)
                ["encoder"] = new JsonObject
                {
                    ["format"] = "filter",
                    ["wrap"] = new JsonObject { ["format"] = "json" },
                    ["fields"] = new JsonObject
                    {
                        ["request>headers>Authorization"] = new JsonObject { ["filter"] = "delete" },
                        ["request>headers>Cookie"] = new JsonObject { ["filter"] = "delete" },
                        ["resp_headers>Set-Cookie"] = new JsonObject { ["filter"] = "delete" },
                    },
                },
            },
        },
    };
}
