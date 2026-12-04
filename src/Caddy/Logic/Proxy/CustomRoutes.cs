using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Core;

namespace Caddy.Proxy;

/// <summary>
/// Free Caddy text for one route that cannot reach outside its route (ARCHITECTURE.md, section 2, "Custom routes"). The text is never pasted into the
/// document: it is wrapped, adapted by Caddy itself, the result is checked by allow-lists, and only the inner routes are embedded, as data.
/// The checks here are pure (the adapter's answers are passed in), so they can be tested with recorded answers.
/// </summary>
public static partial class CustomRoutes
{
    /// <summary>The usual per-route directives. Anything else needs the owner's setting <c>proxy.customHandlers</c>.</summary>
    public static readonly string[] Handlers = ["reverse_proxy", "static_response", "headers", "rewrite", "encode", "request_body", "subroute", "vars", "error"];
    /// <summary>The matchers of a route. The <c>file</c> matcher is not among them (it would look at the proxy's files).</summary>
    public static readonly string[] Matchers = ["path", "path_regexp", "method", "header", "header_regexp", "query", "host", "protocol", "remote_ip", "client_ip", "not"];
    private static readonly string[] ResponseMatchers = ["status_code", "headers"];

    public const string Host = "route.invalid";

    /// <summary>The one-site mini Caddyfile the text is put into: a fixed host, no global options, no other site.</summary>
    public static string Wrap(string text) => $"https://{Host} {{\n\troute {{\n{text}\n\t}}\n}}\n";


    /// <summary>Refusals by text, before Caddy sees anything: <c>import</c> (adapt would read files inside the proxy's container), <c>{$NAME}</c> (replaced by the proxy's environment while adapting), <c>{env.</c> and <c>{file.</c>.</summary>
    public static Error? Refuse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Fail("custom.empty", "The text is empty.");
        if (text.Length > ProxyValidator.MaxCustom) return Fail("custom.too_long", "The text is too long.");
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return Fail("custom.control", "The text contains control characters.");
        // Caddy compares the token after quotes and backticks are removed and joins a line that ends in a backslash, so no pattern on the bare word is enough:
        // the word is refused in any position and any quoting (a path that merely contains it is refused too: a false positive costs nothing), and so is a line continuation
        if (text.Contains("import", StringComparison.OrdinalIgnoreCase)) return Fail("custom.import", "import is not allowed in a custom route.");
        if (text.Contains("\\\n", StringComparison.Ordinal) || text.Contains("\\\r", StringComparison.Ordinal)) return Fail("custom.continuation", "A line may not end in a backslash.");
        if (HasPlaceholder(text)) return Fail("custom.placeholder", "Environment and file placeholders are not allowed.");
        return null;
    }

    private static bool HasPlaceholder(string s) =>
        s.Contains("{$", StringComparison.Ordinal) || s.Contains("{env.", StringComparison.OrdinalIgnoreCase) || s.Contains("{file.", StringComparison.OrdinalIgnoreCase)
        || s.Contains("{ env.", StringComparison.OrdinalIgnoreCase) || s.Contains("{ file.", StringComparison.OrdinalIgnoreCase);

    private static Error Fail(string code, string detail) => new(ErrorKind.Invalid, code, detail, new Dictionary<string, string> { ["customText"] = code });

    /// <summary>
    /// The adapted result of the real text against the adapted result of an empty text: they must be equal everywhere except inside the one inner list of
    /// handlers (an allow-list of the envelope, not a list of forbidden parts). Then the inner routes are walked for handlers, matchers, upstreams and
    /// placeholders. Returns the routes to embed.
    /// </summary>
    public static Result<JsonArray> Inspect(JsonNode empty, JsonNode real, IReadOnlyCollection<string> extraHandlers)
    {
        var inner = Inner(real);
        if (inner is null || Inner(empty) is null || !SameOutsideTheText(empty, real)) return Fail("custom.outside", "The text reaches outside its route.");
        var allowed = new HashSet<string>(Handlers.Concat(extraHandlers), StringComparer.Ordinal);
        var routes = inner["routes"] as JsonArray ?? [];
        if (Structure(routes, allowed, 0) is { } problem) return problem;
        if (Walk(routes, allowed) is { } stringProblem) return stringProblem;
        return routes.DeepClone().AsArray();
    }

    /// <summary>server.routes[0].handle[0] (subroute).routes[0].handle[0] (subroute): its "routes" holds what the text made. Null when the shape is not exactly this.</summary>
    private static JsonObject? Inner(JsonNode doc)
    {
        try
        {
            var servers = doc["apps"]?["http"]?["servers"]?.AsObject();
            if (servers is not { Count: 1 }) return null;
            var routes = servers.Single().Value?["routes"]?.AsArray();
            if (routes is not { Count: 1 }) return null;
            var outer = routes[0]?["handle"]?.AsArray();
            if (outer is not { Count: 1 } || outer[0]?["handler"]?.GetValue<string>() != "subroute") return null;
            var middle = outer[0]!["routes"]?.AsArray();
            if (middle is not { Count: 1 }) return null;
            var handle = middle[0]?["handle"]?.AsArray();
            if (handle is not { Count: 1 } || handle[0]?["handler"]?.GetValue<string>() != "subroute") return null;
            return handle[0]!.AsObject();
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return null; }
    }

    private static bool SameOutsideTheText(JsonNode empty, JsonNode real)
    {
        var a = empty.DeepClone(); var b = real.DeepClone();
        Inner(a)!.Remove("routes"); Inner(b)!.Remove("routes");
        // the inner subroute may carry nothing but its routes: any other key next to them is outside the text's place
        return Canonical.Write(a) == Canonical.Write(b);
    }

    private static Error? Walk(JsonNode? node, HashSet<string> allowed)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o)
                {
                    if (HasPlaceholder(key)) return Fail("custom.placeholder", "Environment and file placeholders are not allowed.");
                    if (key == "match") { if (CheckMatch(value) is { } m) return m; }
                    if (key == "handler" && value is JsonValue hv && hv.TryGetValue<string>(out var name) && !allowed.Contains(name)) return Fail("custom.handler", name);
                    if (key == "dynamic_upstreams") return Fail("custom.upstream", "dynamic upstreams");
                    if (key == "transport" && value is JsonObject tr && tr["protocol"]?.GetValue<string>() is { } proto && proto != "http") return Fail("custom.transport", proto);
                    if (key == "upstreams" && value is JsonArray ups)
                        foreach (var u in ups) if (u?["dial"]?.GetValue<string>() is { } dial && !PlainDial(dial)) return Fail("custom.upstream", dial);
                    if (Walk(value, allowed) is { } inner) return inner;
                }
                return null;
            case JsonArray a:
                foreach (var item in a) if (Walk(item, allowed) is { } inner) return inner;
                return null;
            case JsonValue v when v.TryGetValue<string>(out var s):
                return HasPlaceholder(s) ? Fail("custom.placeholder", "Environment and file placeholders are not allowed.") : null;
            default: return null;
        }
    }

    /// <summary>
    /// The routes that are already stored (embedded as data) judged by today's rules and lists: every build, apply and "back to this one" passes through here,
    /// so a rule that became stricter, or a handler name that left the setting, also reaches routes and revisions that were saved earlier.
    /// </summary>
    public static Error? Recheck(JsonNode? adapted, IReadOnlyCollection<string> extraHandlers)
    {
        if (adapted is not JsonArray routes) return Fail("custom.not_checked", "The text was not checked.");
        var allowed = new HashSet<string>(Handlers.Concat(extraHandlers), StringComparer.Ordinal);
        return Structure(routes, allowed, 0) ?? Walk(routes, allowed);
    }

    // ---------- the structure: a named set of keys at every place, never a hunt for single bad keys (a key that nobody listed is refused)

    private static readonly string[] RouteKeys = ["match", "handle", "terminal", "group"];
    private static readonly string[] ResponseRuleKeys = ["match", "status_code", "routes"];
    private static readonly string[] TransportKeys = ["protocol", "tls", "dial_timeout", "response_header_timeout", "read_timeout", "write_timeout", "versions"];
    private static readonly string[] TlsKeys = ["insecure_skip_verify", "server_name"];   // no root_ca_pem_files and the like: they read files of the proxy's container
    private static readonly string[] HeaderOps = ["set", "add", "delete", "replace", "deferred"];

    /// <summary>The keys each allowed handler may have. A handler the owner added by setting has no list (it was opened knowingly); <c>vars</c> takes free names by design.</summary>
    private static readonly Dictionary<string, string[]?> Schema = new(StringComparer.Ordinal)
    {
        ["reverse_proxy"] = ["upstreams", "headers", "transport", "handle_response", "flush_interval", "rewrite"],   // no load_balancing (retry_match), no health_checks, no dynamic_upstreams
        ["static_response"] = ["status_code", "body", "headers", "close", "abort"],
        ["headers"] = ["request", "response"],
        ["rewrite"] = ["method", "uri", "strip_path_prefix", "strip_path_suffix", "uri_substring", "path_regexp"],
        ["encode"] = ["encodings", "prefer", "minimum_length"],   // no match
        ["request_body"] = ["max_size"],
        ["subroute"] = ["routes", "errors"],
        ["vars"] = null,
        ["error"] = ["error", "status_code"],
    };

    private static Error? Keys(JsonObject o, IEnumerable<string> allowedKeys, string where)
    {
        var set = allowedKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var (key, _) in o) if (!set.Contains(key)) return Fail("custom.key", $"{where}: {key}");
        return null;
    }

    /// <summary>Routes (of the text, of a subroute, of an error list, of a handle_response): their keys, matchers and handlers, each by its own list.</summary>
    private static Error? Structure(JsonNode? node, HashSet<string> allowed, int depth)
    {
        if (depth > 12) return Fail("custom.key", "too deep");
        if (node is null) return null;
        if (node is not JsonArray routes) return Fail("custom.key", "routes");
        foreach (var item in routes)
        {
            if (item is not JsonObject route) return Fail("custom.key", "route");
            if (Keys(route, RouteKeys, "route") is { } k) return k;
            if (route["match"] is { } match && (match is not JsonArray || CheckMatch(match) is not null)) return CheckMatch(match) ?? Fail("custom.key", "match");
            if (route["handle"] is { } handle)
            {
                if (handle is not JsonArray list) return Fail("custom.key", "handle");
                foreach (var h in list) if (Handler(h as JsonObject, allowed, depth) is { } e) return e;
            }
        }
        return null;
    }

    private static Error? Handler(JsonObject? h, HashSet<string> allowed, int depth)
    {
        if (h is null || h["handler"]?.GetValue<string>() is not { } name) return Fail("custom.key", "handler");
        if (!allowed.Contains(name)) return Fail("custom.handler", name);
        if (Schema.TryGetValue(name, out var keys) && keys is not null)
        {
            if (name == "reverse_proxy" && h.ContainsKey("dynamic_upstreams")) return Fail("custom.upstream", "dynamic upstreams");
            if (Keys(h, keys.Append("handler"), name) is { } k) return k;
        }
        switch (name)
        {
            case "subroute":
                if (Structure(h["routes"], allowed, depth + 1) is { } r) return r;
                if (h["errors"] is JsonObject errors) { if (Keys(errors, ["routes"], "errors") is { } ek) return ek; if (Structure(errors["routes"], allowed, depth + 1) is { } er) return er; }
                break;
            case "headers":
                foreach (var side in new[] { "request", "response" })
                    if (h[side] is JsonObject ops && Keys(ops, HeaderOps, "headers." + side) is { } hk) return hk;
                break;
            case "reverse_proxy":
                if (h["upstreams"] is JsonArray ups)
                    foreach (var u in ups)
                    {
                        if (u is not JsonObject uo || Keys(uo, ["dial", "max_requests"], "upstream") is { } uk) return Fail("custom.key", "upstream");
                        if (uo["dial"]?.GetValue<string>() is { } dial && !PlainDial(dial)) return Fail("custom.upstream", dial);
                    }
                if (h["transport"] is JsonObject tr)
                {
                    if (tr["protocol"]?.GetValue<string>() is { } proto && proto != "http") return Fail("custom.transport", proto);
                    if (Keys(tr, TransportKeys, "transport") is { } tk) return tk;
                    if (tr["tls"] is JsonObject tls && Keys(tls, TlsKeys, "transport.tls") is { } tlk) return tlk;
                }
                if (h["handle_response"] is JsonArray rules)
                    foreach (var rule in rules)
                    {
                        if (rule is not JsonObject ro || Keys(ro, ResponseRuleKeys, "handle_response") is { } rk) return Fail("custom.key", "handle_response");
                        if (ro["match"] is { } rm && CheckMatch(rm) is { } me) return me;
                        if (Structure(ro["routes"], allowed, depth + 1) is { } re) return re;
                    }
                break;
        }
        return null;
    }

    /// <summary>A matcher set is a list of objects whose keys are matcher names; a response matcher (of handle_response) is one object.</summary>
    private static Error? CheckMatch(JsonNode? match)
    {
        switch (match)
        {
            case JsonArray sets:
                foreach (var set in sets.OfType<JsonObject>()) if (CheckMatcherKeys(set) is { } e) return e;
                return null;
            case JsonObject response:
                foreach (var (key, _) in response) if (!ResponseMatchers.Contains(key)) return Fail("custom.matcher", key);
                return null;
            default: return null;
        }
    }

    private static Error? CheckMatcherKeys(JsonObject set)
    {
        foreach (var (key, value) in set)
        {
            if (!Matchers.Contains(key)) return Fail("custom.matcher", key);
            if (key == "not")
                foreach (var inner in value is JsonArray arr ? arr : [value]) if (inner is JsonObject o && CheckMatcherKeys(o) is { } e) return e;
        }
        return null;
    }

    /// <summary>Host and port only: a unix socket (a route to the admin socket would publish the admin API), a file descriptor, a placeholder or a scheme is refused.</summary>
    public static bool PlainDial(string dial) =>
        dial.Length is > 0 and <= 300 && !dial.Contains('{') && !dial.Contains("://") && !dial.StartsWith("unix", StringComparison.OrdinalIgnoreCase) && !dial.StartsWith("fd", StringComparison.OrdinalIgnoreCase)
        && !dial.StartsWith('/') && Regex.IsMatch(dial, @"^(tcp/)?(\[[0-9a-fA-F:.]+\]|[A-Za-z0-9._-]+)(:[0-9]{1,5}(-[0-9]{1,5})?)?$");
}

/// <summary>Runs the whole check of a custom text: refusals by text, Caddy's adapter for the wrap and for an empty wrap, then the pure inspection.</summary>
public sealed class CustomRouteChecker(IProxyGateway gateway, Base.Web.Settings.SettingsStore settings)
{
    public async Task<Result<JsonArray>> CheckAsync(string? text, CancellationToken ct)
    {
        if (CustomRoutes.Refuse(text) is { } refused) return refused;
        var real = await gateway.AdaptAsync(CustomRoutes.Wrap(text!), ct);
        if (!real.Ok) return real.Error!.Code == "custom.syntax"
            ? new Error(ErrorKind.Invalid, "custom.syntax", real.Error.Message, new Dictionary<string, string> { ["customText"] = "custom.syntax" })
            : real.Error;
        var empty = await gateway.AdaptAsync(CustomRoutes.Wrap(""), ct);
        if (!empty.Ok) return empty.Error!;
        if (Result(real.Value) is not { } realDoc || Result(empty.Value) is not { } emptyDoc) return new Error(ErrorKind.Failed, "custom.unreadable", "The adapter's answer could not be read.");
        var extra = (await settings.GetInstanceAsync(ct)).TryGetValue(ProxySettingRules.CustomHandlers, out var json) ? System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [] : [];
        return CustomRoutes.Inspect(emptyDoc, realDoc, extra);
    }

    private static JsonNode? Result(string body)
    {
        try { return JsonNode.Parse(body)?["result"]; } catch (System.Text.Json.JsonException) { return null; }
    }
}
