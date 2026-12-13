using System.Net;
using System.Net.Sockets;

namespace Caddy.Shield;

/// <summary>
/// The country of an address (ARCHITECTURE.md, section 12): the ranges of DB-IP "IP to Country Lite" in two sorted arrays (IPv4 as numbers of 32 bits, IPv6 as 128),
/// looked up by binary search. Rows are taken only when well formed; a row that overlaps the one before is skipped and counted; "ZZ" (unknown) is no country.
/// Immutable once made: a new month's file makes a new table that replaces this one as a whole.
/// </summary>
public sealed class CountryTable
{
    public static readonly CountryTable Empty = new([], [], [], [], [], [], 0, 0, 0);

    private readonly uint[] _s4, _e4; private readonly ushort[] _c4;
    private readonly UInt128[] _s6, _e6; private readonly ushort[] _c6;

    private CountryTable(uint[] s4, uint[] e4, ushort[] c4, UInt128[] s6, UInt128[] e6, ushort[] c6, int rows, int skipped, int unknown)
    { _s4 = s4; _e4 = e4; _c4 = c4; _s6 = s6; _e6 = e6; _c6 = c6; Rows = rows; Skipped = skipped; Unknown = unknown; }

    /// <summary>Ranges with a country that were kept.</summary>
    public int Rows { get; }
    /// <summary>Lines that were not rows (malformed, overlapping, out of the limit).</summary>
    public int Skipped { get; }
    /// <summary>Rows that said "no country" (ZZ) and were left out.</summary>
    public int Unknown { get; }
    public bool IsEmpty => Rows == 0;

    private static ushort Pack(string cc) => (ushort)(cc[0] << 8 | cc[1]);
    private static string Unpack(ushort c) => new([(char)(c >> 8), (char)(c & 0xFF)]);

    public const int MaxLine = 200;

    /// <summary>
    /// Reads <c>first,last,CC</c> lines, IPv4 and IPv6 mixed, no header. <paramref name="maxRows"/> bounds the lines read (a bomb stops here): more is an error
    /// (<see cref="TooManyRows"/>), not a cut-off table.
    /// </summary>
    public static CountryTable Parse(TextReader reader, int maxRows = 2_000_000)
    {
        var v4 = new List<(uint S, uint E, ushort C)>(); var v6 = new List<(UInt128 S, UInt128 E, ushort C)>();
        int skipped = 0, unknown = 0, lines = 0;
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (line.Length == 0) continue;
            if (++lines > maxRows) throw new TooManyRows();
            if (line.Length > MaxLine) { skipped++; continue; }
            var p = line.Split(',');
            if (p.Length != 3 || p[2].Length != 2 || !(p[2][0] is >= 'A' and <= 'Z' && p[2][1] is >= 'A' and <= 'Z')) { skipped++; continue; }
            if (!TryAddress(p[0], out var a) || !TryAddress(p[1], out var b) || a.AddressFamily != b.AddressFamily) { skipped++; continue; }
            if (p[2] == "ZZ") { unknown++; continue; }
            var s = Nets.Number(a); var e = Nets.Number(b);
            if (s > e) { skipped++; continue; }
            // no row is wider than the lists allow (a /8 for IPv4, a /16 for IPv6): one row for the whole address space would hide every real row, and a country is never that wide
            if (e - s >= (UInt128)1 << ((a.AddressFamily == AddressFamily.InterNetwork ? 32 : 128) - (a.AddressFamily == AddressFamily.InterNetwork ? Nets.MinPrefix4 : Nets.MinPrefix6))) { skipped++; continue; }
            if (a.AddressFamily == AddressFamily.InterNetwork) v4.Add(((uint)s, (uint)e, Pack(p[2])));
            else if (a.IsIPv4MappedToIPv6) skipped++;   // never consulted: such an address is looked up as IPv4
            else v6.Add((s, e, Pack(p[2])));
        }
        v4.Sort((x, y) => x.S.CompareTo(y.S)); v6.Sort((x, y) => x.S.CompareTo(y.S));
        var k4 = Clean(v4, x => x.S, x => x.E, ref skipped); var k6 = Clean(v6, x => x.S, x => x.E, ref skipped);
        return new CountryTable([.. k4.Select(x => x.S)], [.. k4.Select(x => x.E)], [.. k4.Select(x => x.C)], [.. k6.Select(x => x.S)], [.. k6.Select(x => x.E)], [.. k6.Select(x => x.C)], k4.Count + k6.Count, skipped, unknown);
    }

    public sealed class TooManyRows : Exception { public TooManyRows() : base("The country file has too many lines.") { } }

    private static List<T> Clean<T, TN>(List<T> sorted, Func<T, TN> start, Func<T, TN> end, ref int skipped) where TN : IComparable<TN>
    {
        var kept = new List<T>(sorted.Count); TN? last = default; var any = false;
        foreach (var x in sorted)
        {
            if (any && start(x).CompareTo(last!) <= 0) { skipped++; continue; }
            kept.Add(x); last = end(x); any = true;
        }
        return kept;
    }

    private static bool TryAddress(string text, out IPAddress ip)
    {
        ip = IPAddress.None;
        if (text.Length is 0 or > 45) return false;
        foreach (var c in text) if (!(char.IsAsciiHexDigit(c) || c is ':' or '.')) return false;
        return IPAddress.TryParse(text, out ip!);
    }

    /// <summary>The ISO code of the country of this address, or null (no row, or "ZZ").</summary>
    public string? Lookup(IPAddress ip)
    {
        if (IsEmpty) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var n = (uint)Nets.Number(ip);
            var i = Array.BinarySearch(_s4, n); if (i < 0) i = ~i - 1;
            return i >= 0 && n <= _e4[i] ? Unpack(_c4[i]) : null;
        }
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return null;
        var m = Nets.Number(ip);
        var j = Array.BinarySearch(_s6, m); if (j < 0) j = ~j - 1;
        return j >= 0 && m <= _e6[j] ? Unpack(_c6[j]) : null;
    }

    /// <summary>The ranges of these countries, merged (adjacent rows of the same set become one range).</summary>
    public List<IpRange> RangesOf(IReadOnlySet<string> countries)
    {
        var wanted = countries.Where(c => c.Length == 2).Select(Pack).ToHashSet();
        var all = new List<IpRange>();
        for (var i = 0; i < _s4.Length; i++) if (wanted.Contains(_c4[i])) all.Add(new IpRange(false, _s4[i], _e4[i]));
        for (var i = 0; i < _s6.Length; i++) if (wanted.Contains(_c6[i])) all.Add(new IpRange(true, _s6[i], _e6[i]));
        return Nets.Merge(all);
    }

    /// <summary>Every country code the table has rows for.</summary>
    public IReadOnlyList<string> Codes => [.. _c4.Concat(_c6).Distinct().Select(Unpack).Order(StringComparer.Ordinal)];
}
