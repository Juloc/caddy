namespace Caddy.Shield;

/// <summary>
/// The continent of an ISO 3166-1 country code: a fixed table in the code (ARCHITECTURE.md, section 12), as GeoNames has it. Russia and Cyprus count as Europe;
/// Turkey, Georgia, Armenia, Azerbaijan and Kazakhstan as Asia; Central America and the Caribbean as North America. The names of continents and countries
/// are not here: the browser makes them (<c>Intl.DisplayNames</c>) and the page has texts for the continents.
/// </summary>
public static class Continents
{
    public static readonly string[] Codes = ["AF", "AN", "AS", "EU", "NA", "OC", "SA"];

    private static readonly (string Continent, string Countries)[] Table =
    [
        ("AF", "DZ AO BJ BW BF BI CM CV CF TD KM CG CD CI DJ EG GQ ER SZ ET GA GM GH GN GW KE LS LR LY MG MW ML MR MU YT MA MZ NA NE NG RE RW SH ST SN SC SL SO ZA SS SD TZ TG TN UG EH ZM ZW"),
        ("AN", "AQ BV GS HM TF"),
        ("AS", "AF AM AZ BH BD BT BN KH CN CX CC IO GE HK IN ID IR IQ IL JP JO KZ KW KG LA LB MO MY MV MN MM NP KP OM PK PS PH QA SA SG KR LK SY TW TJ TH TL TR TM AE UZ VN YE"),
        ("EU", "AL AD AT BY BE BA BG HR CY CZ DK EE FO FI FR DE GI GR GG HU IS IE IM IT JE XK LV LI LT LU MT MD MC ME NL MK NO PL PT RO RU SM RS SK SI ES SJ SE CH UA GB VA AX"),
        ("NA", "AI AG AW BS BB BZ BM BQ VG CA KY CR CU CW DM DO SV GL GD GP GT HT HN JM MQ MX MS NI PA PR BL KN LC MF PM VC SX TT TC US VI UM"),
        ("OC", "AS AU CK FJ PF GU KI MH FM NR NC NZ NU NF MP PW PG PN WS SB TK TO TV VU WF"),
        ("SA", "AR BO BR CL CO EC FK GF GY PY PE SR UY VE"),
    ];

    private static readonly Dictionary<string, string> ByCountry = Table.SelectMany(t => t.Countries.Split(' ').Select(c => (c, t.Continent))).ToDictionary(x => x.c, x => x.Continent, StringComparer.Ordinal);

    /// <summary>Every country code of the table.</summary>
    public static IReadOnlyCollection<string> AllCountries => ByCountry.Keys;

    /// <summary>The continent of a country code, or null for a code the table does not know.</summary>
    public static string? Of(string? country) => country is not null && ByCountry.TryGetValue(country, out var c) ? c : null;

    public static bool IsContinent(string? code) => code is not null && Array.IndexOf(Codes, code) >= 0;

    public static bool IsCountry(string? code) => code is { Length: 2 } && ByCountry.ContainsKey(code);

    /// <summary>The countries of the chosen countries and continents, sorted, each once. An unknown continent adds nothing.</summary>
    public static List<string> Expand(IEnumerable<string> countries, IEnumerable<string> continents)
    {
        var wanted = continents.ToHashSet(StringComparer.Ordinal);
        return [.. countries.Where(IsCountry).Concat(ByCountry.Where(kv => wanted.Contains(kv.Value)).Select(kv => kv.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
