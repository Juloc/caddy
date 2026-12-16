using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>What <c>POST /api/apps/v1/setup/domain</c> carries (ARCHITECTURE.md, section 16). The token is read by hand: its members are the provider's own names (<c>customer_number</c>, <c>api_key</c>, <c>api_password</c>).</summary>
public sealed record SetupBody(string? Domain, string? Mode, SetupProviderBody? Provider, IReadOnlyList<SetupNameBody>? Names);
public sealed record SetupProviderBody(string? Kind, Dictionary<string, JsonElement>? Token);
public sealed record SetupNameBody(string? Label, string? Upstream, bool? Protected);

/// <summary>A checked setup: what to make, nothing else to decide.</summary>
public sealed record SetupPlan(string Domain, string Mode, SetupProviderPlan? Provider, IReadOnlyList<SetupName> Names);
public sealed record SetupProviderPlan(string Kind, string CustomerNumber, string ApiKey, string ApiPassword, string Endpoint);
public sealed record SetupName(string Label, string UpstreamHost, int UpstreamPort, bool Protected)
{
    public InstallerAsk Ask => new(UpstreamHost, UpstreamPort, false, Protected);
}

/// <summary>The codes the setup door answers with (stable, English, never free text).</summary>
public static class SetupCodes
{
    public const string InvalidRequest = "invalid_request", InvalidDomain = "invalid_domain", InvalidMode = "invalid_mode", ProviderRequired = "provider_required", InvalidProvider = "invalid_provider", ProviderUnsupported = "provider_unsupported",
        InvalidToken = "invalid_token", InvalidNames = "invalid_names", GateNotConfigured = "gate_not_configured", SetupDone = "setup_done", NameRefused = "name_refused", Failed = "setup_failed";
}

/// <summary>
/// The pure rules of the first setup (TEST-01): the shape of the body, the install file's entry, and the three states a step shows. No database, no network, no clock.
/// </summary>
public static partial class SetupRules
{
    public const int MaxNames = 10;
    public const string Wildcard = "wildcard", Names = "names";

    /// <summary>The providers the door knows by name; only those of <see cref="Supported"/> exist in Caddy today.</summary>
    public static readonly string[] Known = ["netcup", "cloudflare", "desec", "hetzner", "ionos"];
    public static readonly string[] Supported = ["netcup"];

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\z")] private static partial Regex LabelRx();
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}\\z")] private static partial Regex GrantNameRx();
    [GeneratedRegex("^[0-9a-fA-F]{64}\\z")] private static partial Regex HexRx();

    /// <summary>The checked setup or the refusal (a 400 with its code, and the field that is wrong).</summary>
    public static (SetupPlan? Plan, Error? Error) Check(SetupBody? body, bool development)
    {
        if (body is null) return (null, Bad(SetupCodes.InvalidRequest, "body"));
        var domain = (body.Domain ?? "").Trim().ToLowerInvariant();
        if (!ProxyValidator.IsDomainName(domain)) return (null, Bad(SetupCodes.InvalidDomain, "domain"));
        if (body.Mode is not (Wildcard or Names)) return (null, Bad(SetupCodes.InvalidMode, "mode"));

        SetupProviderPlan? provider = null;
        if (body.Provider is not null)
        {
            var (plan, error) = CheckProvider(body.Provider, development);
            if (error is not null) return (null, error);
            provider = plan;
        }
        else if (body.Mode == Wildcard) return (null, Bad(SetupCodes.ProviderRequired, "provider"));

        var names = body.Names ?? [];
        if (names.Count is < 1 or > MaxNames) return (null, Bad(SetupCodes.InvalidNames, "names"));
        var made = new List<SetupName>();
        foreach (var n in names)
        {
            var label = (n?.Label ?? "").Trim();
            if (!LabelRx().IsMatch(label) || label + "." + domain is { Length: > ProxyValidator.MaxHost } || made.Any(x => x.Label == label)) return (null, Bad(SetupCodes.InvalidNames, "names"));
            if (ParseUpstream(n!.Upstream) is not { } up) return (null, Bad(SetupCodes.InvalidNames, "names"));
            made.Add(new(label, up.Host, up.Port, n.Protected ?? false));
        }
        return (new SetupPlan(domain, body.Mode, provider, made), null);
    }

    private static (SetupProviderPlan?, Error?) CheckProvider(SetupProviderBody p, bool development)
    {
        if (p.Kind is not { } kind || !Known.Contains(kind)) return (null, Bad(SetupCodes.InvalidProvider, "provider"));
        if (!Supported.Contains(kind)) return (null, Bad(SetupCodes.ProviderUnsupported, "provider"));
        string? Text(string name) => p.Token is { } t && t.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
        var (customer, key, password, endpoint) = (Text("customer_number"), Text("api_key"), Text("api_password"), Text("endpoint") ?? "");
        if (!ProxyValidator.IsCustomerNumber(customer) || customer!.Length > 20 || string.IsNullOrEmpty(key) || key.Length > 200 || string.IsNullOrEmpty(password) || password.Length > 200) return (null, Bad(SetupCodes.InvalidToken, "provider.token"));
        // a plain-http address is the development setup only (the same rule as the providers page: the keys would travel in the clear)
        if (!ProxyValidator.IsProviderEndpoint(endpoint) || endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !development) return (null, Bad(SetupCodes.InvalidToken, "provider.token"));
        return (new SetupProviderPlan(kind, customer, key, password, endpoint), null);
    }

    /// <summary><c>host:port</c> with the rules of an upstream of a route (<see cref="ProxyValidator.IsUpstreamHost"/>, a port from 1 to 65535).</summary>
    public static (string Host, int Port)? ParseUpstream(string? upstream)
    {
        if (upstream is not { Length: > 0 and <= 300 }) return null;
        var colon = upstream.LastIndexOf(':');
        if (colon <= 0 || colon == upstream.Length - 1) return null;
        var (host, port) = (upstream[..colon].ToLowerInvariant(), upstream[(colon + 1)..]);
        if (port.Length > 5 || port[0] == '0' || !port.All(char.IsAsciiDigit) || !int.TryParse(port, out var number) || number > 65535 || !ProxyValidator.IsUpstreamHost(host)) return null;
        return (host, number);
    }

    private static Error Bad(string code, string field) => new(ErrorKind.Invalid, code, "The setup is not valid.", new Dictionary<string, string> { [field] = code });

    // ---------- CADDY_BOOT_ROUTES

    public const int MaxBootRoutes = 20;

    /// <summary>One entry of <c>CADDY_BOOT_ROUTES</c>: <c>host=host:port</c>. The host is a lower-case name of at least two labels, the upstream has the rules of a route's. Null when it is not.</summary>
    public static (string Host, string UpstreamHost, int Port)? ParseBootRoute(string? entry)
    {
        if (entry is null) return null;
        var eq = entry.IndexOf('=');
        if (eq <= 0) return null;
        var host = entry[..eq].Trim();
        if (host != host.ToLowerInvariant() || !ProxyValidator.IsDomainName(host) || ParseUpstream(entry[(eq + 1)..].Trim()) is not { } up) return null;
        return (host, up.Host, up.Port);
    }

    /// <summary>The valid entries of the comma list in the order given, each host once (the first wins); <paramref name="skipped"/> gets what was left out (never the upstream).</summary>
    public static IReadOnlyList<(string Host, string Upstream)> ParseBootRoutes(string? text, Action<string> skipped)
    {
        var made = new List<(string, string)>();
        foreach (var raw in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ParseBootRoute(raw) is not { } r || made.Count >= MaxBootRoutes || made.Any(m => m.Item1 == r.Host)) { skipped(raw.Split('=')[0]); continue; }
            made.Add((r.Host, $"{r.UpstreamHost}:{r.Port}"));
        }
        return made;
    }

    // ---------- the entry of install.json

    /// <summary>
    /// The extra entry of <c>install.json</c>: <c>"setup": {"name": "...", "key_hash": "..."}</c>. The name is the grant's (<c>^[a-z0-9][a-z0-9-]{0,39}$</c>); the hash is the SHA-256 of the whole key, as 64 hex digits or as base64 (the form
    /// the door's keys are stored in: 32 bytes). Anything else is refused (null).
    /// </summary>
    public static (string Name, byte[] KeyHash)? ParseEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;
        string? name = null, hash = null;
        foreach (var p in entry.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String) return null;
            switch (p.Name)
            {
                case "name" when name is null: name = p.Value.GetString(); break;
                case "key_hash" or "keyHash" when hash is null: hash = p.Value.GetString(); break;
                default: return null;
            }
        }
        if (name is null || !GrantNameRx().IsMatch(name) || ParseHash(hash) is not { } bytes) return null;
        return (name, bytes);
    }

    public static byte[]? ParseHash(string? text)
    {
        if (text is null) return null;
        if (HexRx().IsMatch(text)) return Convert.FromHexString(text);
        if (text.Length == 44 && text.EndsWith('=')) { try { var b = Convert.FromBase64String(text); return b.Length == 32 ? b : null; } catch (FormatException) { return null; } }
        return null;
    }

    /// <summary>The visible id of a setup grant's key: the first ten hex digits of the hash (the key itself is JulOS's own, it has no <c>cdy_</c> shape).</summary>
    public static string KeyIdOf(byte[] hash) => Convert.ToHexStringLower(hash)[..10];

    // ---------- the steps

    public const string DnsWaiting = "waiting", DnsSeen = "seen", DnsWrong = "wrong_address";
    public const string CertWaiting = "waiting", CertIssued = "issued", CertFailed = "failed";
    public const string RouteWaiting = "waiting", RouteLive = "live";

    /// <summary>
    /// What a name resolves to, against the address the server is seen at: <c>seen</c> when one of its addresses is the server's of the same family; <c>wrong_address</c> when it resolves and every family it resolves in has a known server address that is not among them;
    /// <c>waiting</c> otherwise (it does not resolve yet, or the server's address is not known: no claim is made then).
    /// </summary>
    public static string Dns(IReadOnlyList<IPAddress> resolved, IPAddress? server4, IPAddress? server6)
    {
        if (resolved.Count == 0) return DnsWaiting;
        var v4 = resolved.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToList();
        var v6 = resolved.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6).ToList();
        if (server4 is not null && v4.Any(a => a.Equals(server4)) || server6 is not null && v6.Any(a => a.Equals(server6))) return DnsSeen;
        var known = (v4.Count == 0 || server4 is not null) && (v6.Count == 0 || server6 is not null);
        return known ? DnsWrong : DnsWaiting;
    }

    /// <summary>The certificate of a step: valid now (<c>issued</c>), the proxy's last attempt for the name failed after the setup began (<c>failed</c>), or neither yet.</summary>
    public static string Cert(string checkState, CertificateAttempt? attempt, DateTimeOffset started)
    {
        if (checkState is CertificateRules.Ok or CertificateRules.Warning or CertificateRules.Critical) return CertIssued;
        return attempt is { Succeeded: false } a && a.At >= started ? CertFailed : CertWaiting;
    }
}
