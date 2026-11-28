using Base.Web.Settings;

namespace Caddy.Statistics;

public sealed record StatsSettings(bool Enabled, long CeilingMegabytes)
{
    public const string EnabledKey = "stats.enabled", MaxKey = "stats.maxMegabytes";
    /// <summary>"Hide my requests" on the statistics page: a setting of the person (it follows to every device); missing means on.</summary>
    public const string HideOwnKey = "stats.hideOwn";
    public const int DefaultMegabytes = 4096, MinMegabytes = 64, MaxMegabytes = 10_485_760;
    public long CeilingBytes => CeilingMegabytes * 1024 * 1024;

    public static IReadOnlyList<SettingRule> Rules { get; } = [SettingRule.Bool(EnabledKey, SettingScope.Instance), SettingRule.Int(MaxKey, SettingScope.Instance, MinMegabytes, MaxMegabytes), SettingRule.Bool(HideOwnKey, SettingScope.Person)];

    public static StatsSettings Read(IReadOnlyDictionary<string, string> s) =>
        new(!s.TryGetValue(EnabledKey, out var e) || e == "true", s.TryGetValue(MaxKey, out var m) && int.TryParse(m, out var n) ? Math.Clamp(n, MinMegabytes, MaxMegabytes) : DefaultMegabytes);
}
