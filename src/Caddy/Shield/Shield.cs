using System.Text.Json.Serialization;
using Base.Core;

namespace Caddy.Shield;

/// <summary>
/// What the builder needs for the block lists and the country rules (ARCHITECTURE.md, section 12): the choice (which lists, which mode and countries), the never-block
/// addresses that lie inside a range, and the ranges themselves. The ranges are not stored with a revision's settings: only their digests are (the ranges are kept once
/// in <c>shield_sets</c> and put back when a revision is read), so <see cref="ListRanges"/> and <see cref="CountryRanges"/> are not part of the JSON.
/// </summary>
public sealed record Shield(IReadOnlyList<string> Lists, string CountryMode, IReadOnlyList<string> CountryCodes, IReadOnlyList<string> Never, string? ListsDigest, string? CountriesDigest)
{
    public const string Off = "off", Block = "block", Allow = "allow";
    /// <summary>The most CIDRs the country rule may have (the measurement is in ARCHITECTURE.md, section 12); more and the build is refused.</summary>
    public const int MaxCountryRanges = 100_000;
    /// <summary>The most CIDRs of all lists together.</summary>
    public const int MaxListRanges = 200_000;

    [JsonIgnore] public IReadOnlyList<string> ListRanges { get; init; } = [];
    [JsonIgnore] public IReadOnlyList<string> CountryRanges { get; init; } = [];

    public static readonly Shield None = new([], Off, [], [], null, null);

    public bool CountriesActive => CountryMode != Off && CountryCodes.Count > 0;

    /// <summary>The same choice with one stand-in range where there are ranges and no never-block entries: what the owner's preview and apply agree on, so a refresh of the data between them is no conflict.</summary>
    public Shield Placeholder() => this with
    {
        Never = [], ListsDigest = null, CountriesDigest = null,
        ListRanges = ListRanges.Count > 0 ? ["192.0.2.0/24"] : [], CountryRanges = CountryRanges.Count > 0 ? ["192.0.2.0/24"] : [],
    };

    /// <summary>The builder's check: a mode that cannot work is an error, never a configuration that locks everybody out or is too big to be sound.</summary>
    public static Error? Validate(Shield? s)
    {
        if (s is null) return null;
        if (s.CountryMode is not (Off or Block or Allow)) return Error.Invalid("shield.invalid", "The country mode is not valid.");
        if (s.CountryCodes.Any(c => !Continents.IsCountry(c))) return Error.Invalid("shield.invalid", "A country code is not valid.");
        if (s.Never.Any(n => Nets.FromOwnerText(n) is null)) return Error.Invalid("shield.invalid", "A never-block address is not valid.");
        if (s.CountriesActive && s.CountryMode == Allow && s.CountryRanges.Count == 0) return Error.Conflict("shield.no_data", "Only these countries: there is no country data, so everybody would be refused.");
        if (s.CountryRanges.Count > MaxCountryRanges || s.ListRanges.Count > MaxListRanges) return Error.Invalid("shield.too_large", "The ranges are more than the proxy may be given.");
        return null;
    }
}
