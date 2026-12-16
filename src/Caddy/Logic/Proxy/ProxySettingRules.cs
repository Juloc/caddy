using System.Text.Json;
using Base.Web.Settings;

namespace Caddy.Proxy;

/// <summary>The settings of the proxy part (OPS-03): all of the installation, changed by the administrator. A missing value means the default.</summary>
public static class ProxySettingRules
{
    public const string AdminSocket = "proxy.adminSocket", ProbeAddress = "proxy.probeAddress", CanaryHost = "proxy.canaryHost", CanaryPort = "proxy.canaryPort",
        CustomHandlers = "proxy.customHandlers", LockedHosts = "proxy.lockedHosts", AcmeIssuer = "acme.issuer", AcmeEmail = "acme.email", AcmeStaging = "acme.staging", AcmeDirectory = "acme.directory",
        SecretDirectory = "proxy.secretDirectory", GateAppUrl = "gate.appUrl", GateAppUpstream = "gate.appUpstream", GatePublicPort = "gate.publicPort", DdnsServicesV4 = "ddns.servicesV4", DdnsServicesV6 = "ddns.servicesV6", CertWarnDays = "cert.warnDays", CertCriticalDays = "cert.criticalDays",
        Gateways = "proxy.gateways", BootUpstream = "proxy.bootUpstream", BootRoutes = "proxy.bootRoutes";

    public const string DefaultAdminSocket = "/run/caddy/admin/admin.sock", DefaultProbeAddress = "caddy:443", DefaultSecretDirectory = "/run/caddy/secrets", DefaultAppUpstream = "caddy-app:8080";
    public const int DefaultCanaryPort = 18999, DefaultWarnDays = 21, DefaultCriticalDays = 7;

    public static IReadOnlyList<SettingRule> All { get; } =
    [
        Checked(AdminSocket, ProxyValidator.IsPlainPath),
        SettingRule.Text(ProbeAddress, SettingScope.Instance, 200),
        SettingRule.Text(CanaryHost, SettingScope.Instance, 253),
        Checked(SecretDirectory, ProxyValidator.IsPlainPath),
        SettingRule.Int(CanaryPort, SettingScope.Instance, 1024, 65535),
        SettingRule.TextList(CustomHandlers, SettingScope.Instance, 50, 60, s => s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')),
        SettingRule.TextList(Gateways, SettingScope.Instance, 20, 45, s => Caddy.Protection.AddressRules.Normalize(s) is not null),   // single addresses (the gateway of a Docker network the app does not see), shown on the exceptions page
        SettingRule.TextList(LockedHosts, SettingScope.Instance, 20, 253, ProxyValidator.IsDomainName),   // only the page changes it: the tool door has no instance settings
        // where a request by IP address goes while the instance has no domain (the first start from JulOS, section 16); written at the first start from CADDY_BOOT_UPSTREAM, never shown
        Checked(BootUpstream, v => v.Length == 0 || SetupRulesPlain(v)),
        // the routes of the first start (CADDY_BOOT_ROUTES, "host=host:port"): kept as the sign that they were made once, so a restart never makes again what the owner deleted
        SettingRule.TextList(BootRoutes, SettingScope.Instance, Caddy.Apps.SetupRules.MaxBootRoutes, 400, s => Caddy.Apps.SetupRules.ParseBootRoute(s) is not null),
        SettingRule.OneOf(AcmeIssuer, SettingScope.Instance, "acme", "internal"),
        Checked(AcmeEmail, v => v.Length == 0 || ProxyValidator.IsEmail(v)),
        SettingRule.Bool(AcmeStaging, SettingScope.Instance),
        // the services that say which address the world sees: https (plain http only in the development setup), no empty entry, every host once
        AddressServices(DdnsServicesV4),
        AddressServices(DdnsServicesV6),
        // the address people sign in at (the app itself, reached through the proxy): https://..., no path
        new SettingRule(GateAppUrl, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && v.GetString() is { } s && (s.Length == 0 || s.Length <= 200 && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.AbsolutePath == "/" && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.Fragment) && !s.Any(c => char.IsControl(c) || c is '{' or '}' or '\\' or ' ')) ? JsonSerializer.Serialize(s.TrimEnd('/')) : null),
        Checked(GateAppUpstream, v => v.Length == 0 || CustomRoutes.PlainDial(v)),
        SettingRule.Int(GatePublicPort, SettingScope.Instance, 1, 65535),
        // a directory URL that replaces the authority; used in development to point at a harmless local address
        new SettingRule(AcmeDirectory, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && v.GetString() is { } s && (s.Length == 0 || s.Length <= 200 && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !s.Any(c => char.IsControl(c) || c is '{' or '}')) ? JsonSerializer.Serialize(s) : null),
        SettingRule.Int(CertWarnDays, SettingScope.Instance, 2, 90),
        SettingRule.Int(CertCriticalDays, SettingScope.Instance, 1, 60),
    ];

    private static bool SetupRulesPlain(string v) => Caddy.Apps.SetupRules.ParseUpstream(v) is not null && CustomRoutes.PlainDial(v);

    private static SettingRule AddressServices(string key)
    {
        var list = SettingRule.TextList(key, SettingScope.Instance, 4, 200, s => ProxyValidator.IsProviderEndpoint(s) && (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Caddy.Dns.DevSetup.IsOn && s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)));
        return new SettingRule(key, SettingScope.Instance, v =>
        {
            if (list.Normalize(v) is not { } json) return null;
            var hosts = JsonSerializer.Deserialize<string[]>(json)!.Select(u => new Uri(u).Host);
            return hosts.Distinct(StringComparer.OrdinalIgnoreCase).Count() == hosts.Count() ? json : null;
        });
    }

    /// <summary>A short text that must pass a strict check (the stored value is JSON of a plain string).</summary>
    private static SettingRule Checked(string key, Func<string, bool> ok) => new(key, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && v.GetString() is { Length: <= 200 } s && ok(s.Trim()) ? JsonSerializer.Serialize(s.Trim()) : null);

    /// <summary>What the builder needs from the stored values.</summary>
    public static ProxySettings Read(IReadOnlyDictionary<string, string> stored)
    {
        string? Str(string key) => stored.TryGetValue(key, out var j) ? JsonDocument.Parse(j).RootElement.GetString() : null;
        return new ProxySettings(
            GuardEnabled: !stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardOn, out var gOn) || gOn == "true",
            GuardRequests: stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardRequests, out var gReq) && int.TryParse(gReq, out var gr) ? Math.Max(Caddy.Protection.ProtectionSettings.MinGuardRequests, gr) : 300,
            GuardWindow: stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardWindow, out var gWin) ? JsonDocument.Parse(gWin).RootElement.GetString() ?? "1m" : "1m",
            GuardBurst: stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardBurst, out var gBur) && int.TryParse(gBur, out var gb) ? Math.Max(Caddy.Protection.ProtectionSettings.MinGuardBurst, gb) : 60,
            GuardBlock: stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardBlock, out var gBlk) ? JsonDocument.Parse(gBlk).RootElement.GetString() ?? "15m" : "15m",
            GuardTrustedProxy: stored.TryGetValue(Caddy.Protection.ProtectionSettings.GuardTrusted, out var gTr) ? Caddy.Protection.AddressRules.CanonicalList(JsonSerializer.Deserialize<string[]>(gTr)) : null,
            GuardAllowlist: stored.TryGetValue(Caddy.Protection.ProtectionSettings.Allow, out var gAl) ? Caddy.Protection.AddressRules.CanonicalList(JsonSerializer.Deserialize<string[]>(gAl)) : null,
            DdnsServicesV4: stored.TryGetValue(DdnsServicesV4, out var d4) ? JsonSerializer.Deserialize<string[]>(d4) : null,
            DdnsServicesV6: stored.TryGetValue(DdnsServicesV6, out var d6) ? JsonSerializer.Deserialize<string[]>(d6) : null,
            CustomHandlers: stored.TryGetValue(CustomHandlers, out var customJson) ? JsonSerializer.Deserialize<string[]>(customJson) : null,
            LockedHosts: stored.TryGetValue(LockedHosts, out var lockedJson) ? JsonSerializer.Deserialize<string[]>(lockedJson) : null,
            Gateways: stored.TryGetValue(Gateways, out var gwJson) ? Caddy.Protection.AddressRules.CanonicalList(JsonSerializer.Deserialize<string[]>(gwJson)) : null,   // the owner's own list; ProxySettingsSource adds the ones the app found
            DevSetup: Caddy.Dns.DevSetup.IsOn,
            AcmeIssuer: Str(AcmeIssuer) ?? "acme",
            AcmeEmail: Str(AcmeEmail) is { Length: > 0 } e ? e : null,   // checked again by the builder
            AcmeStaging: stored.TryGetValue(AcmeStaging, out var s) && s == "true",
            CanaryPort: stored.TryGetValue(CanaryPort, out var p) && int.TryParse(p, out var port) ? port : DefaultCanaryPort,
            AdminSocket: Str(AdminSocket) is { Length: > 0 } a && ProxyValidator.IsPlainPath(a) ? a : DefaultAdminSocket,
            ProbeAddress: Str(ProbeAddress) is { Length: > 0 } pa ? pa : DefaultProbeAddress,
            CanaryHost: Str(CanaryHost) is { Length: > 0 } ch ? ch : null,
            SecretDirectory: Str(SecretDirectory) is { Length: > 0 } sd && ProxyValidator.IsPlainPath(sd) ? sd : DefaultSecretDirectory,
            AcmeDirectory: Str(AcmeDirectory) is { Length: > 0 } ad ? ad : null,
            WarnDays: stored.TryGetValue(CertWarnDays, out var w) && int.TryParse(w, out var wd) ? wd : DefaultWarnDays,
            CriticalDays: stored.TryGetValue(CertCriticalDays, out var c) && int.TryParse(c, out var cd) ? cd : DefaultCriticalDays,
            AppUrl: Str(GateAppUrl) is { Length: > 0 } au ? au : null,
            AppUpstream: Str(GateAppUpstream) is { Length: > 0 } up ? up : DefaultAppUpstream,   // the alias of the app: unique also on a network shared with other stacks, whose services are often called "app" too
            PublicPort: stored.TryGetValue(GatePublicPort, out var gp) && int.TryParse(gp, out var gpp) ? gpp : 443,
            BootUpstream: Str(BootUpstream) is { Length: > 0 } bu && SetupRulesPlain(bu) ? bu : null,
            BootRoutes: stored.TryGetValue(BootRoutes, out var brJson) ? JsonSerializer.Deserialize<string[]>(brJson) : null);
    }
}
