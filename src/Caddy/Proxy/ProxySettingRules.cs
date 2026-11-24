using System.Text.Json;
using Base.Web.Settings;

namespace Caddy.Proxy;

/// <summary>The settings of the proxy part (OPS-03): all of the installation, changed by the administrator. A missing value means the default.</summary>
public static class ProxySettingRules
{
    public const string AdminSocket = "proxy.adminSocket", ProbeAddress = "proxy.probeAddress", CanaryHost = "proxy.canaryHost", CanaryPort = "proxy.canaryPort",
        CustomHandlers = "proxy.customHandlers", AcmeIssuer = "acme.issuer", AcmeEmail = "acme.email", AcmeStaging = "acme.staging",
        CertWarnDays = "cert.warnDays", CertCriticalDays = "cert.criticalDays";

    public const string DefaultAdminSocket = "/run/caddy-admin/admin.sock", DefaultProbeAddress = "caddy:443";
    public const int DefaultCanaryPort = 18999, DefaultWarnDays = 21, DefaultCriticalDays = 7;

    public static IReadOnlyList<SettingRule> All { get; } =
    [
        SettingRule.Text(AdminSocket, SettingScope.Instance, 200),
        SettingRule.Text(ProbeAddress, SettingScope.Instance, 200),
        SettingRule.Text(CanaryHost, SettingScope.Instance, 253),
        SettingRule.Int(CanaryPort, SettingScope.Instance, 1024, 65535),
        SettingRule.TextList(CustomHandlers, SettingScope.Instance, 50, 60, s => s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')),
        SettingRule.OneOf(AcmeIssuer, SettingScope.Instance, "acme", "internal"),
        SettingRule.Text(AcmeEmail, SettingScope.Instance, 200),
        SettingRule.Bool(AcmeStaging, SettingScope.Instance),
        SettingRule.Int(CertWarnDays, SettingScope.Instance, 2, 90),
        SettingRule.Int(CertCriticalDays, SettingScope.Instance, 1, 60),
    ];

    /// <summary>What the builder needs from the stored values.</summary>
    public static ProxySettings Read(IReadOnlyDictionary<string, string> stored)
    {
        string? Str(string key) => stored.TryGetValue(key, out var j) ? JsonDocument.Parse(j).RootElement.GetString() : null;
        return new ProxySettings(
            AcmeIssuer: Str(AcmeIssuer) ?? "acme",
            AcmeEmail: Str(AcmeEmail) is { Length: > 0 } e ? e : null,
            AcmeStaging: stored.TryGetValue(AcmeStaging, out var s) && s == "true",
            CanaryPort: stored.TryGetValue(CanaryPort, out var p) && int.TryParse(p, out var port) ? port : DefaultCanaryPort);
    }
}
