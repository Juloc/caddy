using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Base.Web.Settings;

namespace Caddy.Protection;

/// <summary>The settings of protection (ARCHITECTURE.md, section 10); a missing value means the default. The lowest values a rule accepts keep every rule above a single request.</summary>
/// <summary>What a rule does when it fires: "suggest" (the page offers a block, by hand) or "block" (a block of its own length is made, with the safety caps).</summary>
public sealed record RuleAction(bool Block, int Minutes);

public sealed record ProtectionSettings(IReadOnlyList<string> Allowlist, IReadOnlyDictionary<string, RuleAction> Actions, Thresholds Rules, IReadOnlyList<string>? TrustedProxies = null)
{
    public const string Allow = "protection.allowlist",
        RateOn = "protection.rate.enabled", RatePerMinute = "protection.rate.perMinute", RateMinutes = "protection.rate.minutes",
        ErrorsOn = "protection.errors.enabled", ErrorsMin = "protection.errors.minRequests", ErrorsPercent = "protection.errors.percent",
        ScannerOn = "protection.scanner.enabled", ScannerHits = "protection.scanner.hits", ScannerExtra = "protection.scanner.extraPaths",
        AgentOn = "protection.agent.enabled", AgentMin = "protection.agent.minRequests",
        GuardOn = "guard.enabled", GuardRequests = "guard.requests", GuardWindow = "guard.window", GuardBurst = "guard.burst", GuardBlock = "guard.block", GuardTrusted = "guard.trustedProxy";

    public const int DefaultAutoMinutes = 15, MaxAutoMinutes = 1440;
    public const string ActSuggest = "suggest", ActBlock = "block";
    /// <summary>The rules that choose their action; the limiter ("guard.*") does not: it always refuses with 429.</summary>
    public static readonly string[] RuleNames = ["rate", "errors", "scanner", "agent"];
    public static string ActionKey(string rule) => $"protection.{rule}.action";
    public static string MinutesKey(string rule) => $"protection.{rule}.blockMinutes";
    public RuleAction ActionOf(string rule) => Actions.TryGetValue(rule, out var a) ? a : new RuleAction(false, DefaultAutoMinutes);
    /// <summary>The floors of the limiter: one limiter serves every host, so settings that refuse ordinary visitors would lock out everybody (review of milestone 4, point 4).</summary>
    public const int MinGuardRequests = 120, MinGuardBurst = 30;

    public static TimeSpan ParseSpan(string s) => s switch { "30s" => TimeSpan.FromSeconds(30), "1m" => TimeSpan.FromMinutes(1), "5m" => TimeSpan.FromMinutes(5), "15m" => TimeSpan.FromMinutes(15), "1h" => TimeSpan.FromHours(1), _ => TimeSpan.Zero };

    /// <summary>A block may last at most 20 windows: a short window with a long block escalates to a long block after a few harmless bursts.</summary>
    public static bool PairOk(string window, string block) => ParseSpan(window) is { } w && w > TimeSpan.Zero && ParseSpan(block) is { } b && b > TimeSpan.Zero && b <= w * 20;

    public static IReadOnlyList<SettingRule> Rules_ { get; } =
    [
        SettingRule.TextList(Allow, SettingScope.Instance, 50, 60, AddressRules.IsAddressOrNetwork),
        .. RuleNames.SelectMany(r => new[] { SettingRule.OneOf(ActionKey(r), SettingScope.Instance, ActSuggest, ActBlock), SettingRule.Int(MinutesKey(r), SettingScope.Instance, 1, MaxAutoMinutes) }),
        SettingRule.Bool(RateOn, SettingScope.Instance), SettingRule.Int(RatePerMinute, SettingScope.Instance, 60, 100000), SettingRule.Int(RateMinutes, SettingScope.Instance, 2, 10),
        SettingRule.Bool(ErrorsOn, SettingScope.Instance), SettingRule.Int(ErrorsMin, SettingScope.Instance, 20, 10000), SettingRule.Int(ErrorsPercent, SettingScope.Instance, 50, 100),
        SettingRule.Bool(ScannerOn, SettingScope.Instance), SettingRule.Int(ScannerHits, SettingScope.Instance, 3, 1000),
        SettingRule.TextList(ScannerExtra, SettingScope.Instance, 50, 100, s => s.StartsWith('/') || s.StartsWith('.')),
        SettingRule.Bool(AgentOn, SettingScope.Instance), SettingRule.Int(AgentMin, SettingScope.Instance, 10, 10000),
        SettingRule.Bool(GuardOn, SettingScope.Instance), SettingRule.Int(GuardRequests, SettingScope.Instance, MinGuardRequests, 100000), SettingRule.OneOf(GuardWindow, SettingScope.Instance, "30s", "1m", "5m"),
        SettingRule.Int(GuardBurst, SettingScope.Instance, MinGuardBurst, 100000), SettingRule.OneOf(GuardBlock, SettingScope.Instance, "1m", "5m", "15m", "1h"),
        SettingRule.TextList(GuardTrusted, SettingScope.Instance, 20, 60, AddressRules.IsAddressOrNetwork),
    ];

    private static bool Bool(IReadOnlyDictionary<string, string> s, string key, bool def) => s.TryGetValue(key, out var v) ? v == "true" : def;
    private static int Int(IReadOnlyDictionary<string, string> s, string key, int def) => s.TryGetValue(key, out var v) && int.TryParse(v, out var n) ? n : def;
    private static string Str(IReadOnlyDictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? v.Trim('"') : "";
    private static string[] List(IReadOnlyDictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? JsonSerializer.Deserialize<string[]>(v) ?? [] : [];

    public static ProtectionSettings Read(IReadOnlyDictionary<string, string> s)
    {
        var d = new Thresholds();
        var actions = RuleNames.ToDictionary(r => r, r => new RuleAction(Str(s, ActionKey(r)) == ActBlock, Math.Clamp(Int(s, MinutesKey(r), DefaultAutoMinutes), 1, MaxAutoMinutes)));
        return new ProtectionSettings(AddressRules.CanonicalList(List(s, Allow)), actions,
            new Thresholds(Bool(s, RateOn, d.RateOn), Math.Max(60, Int(s, RatePerMinute, d.RatePerMinute)), Math.Clamp(Int(s, RateMinutes, d.RateMinutes), 2, 10),
                Bool(s, ErrorsOn, d.ErrorsOn), Math.Max(20, Int(s, ErrorsMin, d.ErrorsMinRequests)), Math.Clamp(Int(s, ErrorsPercent, d.ErrorsPercent), 50, 100),
                Bool(s, ScannerOn, d.ScannerOn), Math.Max(3, Int(s, ScannerHits, d.ScannerHits)), List(s, ScannerExtra),
                Bool(s, AgentOn, d.AgentOn), Math.Max(10, Int(s, AgentMin, d.AgentMinRequests))),
            AddressRules.CanonicalList(List(s, GuardTrusted)));
    }
}
