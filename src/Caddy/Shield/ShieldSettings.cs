using Base.Accounts;
using Base.Web;
using Base.Web.Auth;
using Base.Web.Settings;

namespace Caddy.Shield;

/// <summary>The settings of the block lists and the country rule (OPS-03). A change is the owner's change: it goes live with the next apply.</summary>
public static class ShieldSettings
{
    public static IReadOnlyList<SettingRule> Rules { get; } =
    [
        SettingRule.Bool(ShieldService.DropKey, SettingScope.Instance),
        SettingRule.Bool(ShieldService.FireholKey, SettingScope.Instance),
        SettingRule.OneOf(ShieldService.CountryMode, SettingScope.Instance, Shield.Off, Shield.Block, Shield.Allow),
        SettingRule.TextList(ShieldService.CountryCodes, SettingScope.Instance, 300, 2, Continents.IsCountry),
        SettingRule.TextList(ShieldService.CountryContinents, SettingScope.Instance, 7, 2, Continents.IsContinent),
    ];
}
