using System.Text.Json;

namespace Caddy.Shield;

/// <summary>What a parser made of a list: the accepted networks, how many lines were skipped, the source's own note (its copyright line), and whether the list was too long to take.</summary>
public sealed record ParsedList(List<IpRange> Ranges, int Accepted, int Skipped, string? Note, bool TooMany);

/// <summary>
/// The two block lists as text (ARCHITECTURE.md, section 12). Strict: a line is taken only as a canonical network that is not too wide and has no host bits;
/// everything else is skipped and counted, never guessed. More than <see cref="MaxNetworks"/> networks is an error, not a cut-off list.
/// </summary>
public static class ListParsers
{
    public const int MaxNetworks = 100_000;
    public const int MaxLine = 512;

    /// <summary>Spamhaus DROP as JSON lines: <c>{"cidr":"1.10.16.0/20","sblid":"SBL1"}</c>; the last line is <c>{"type":"metadata",...}</c> (its copyright text is kept).</summary>
    public static ParsedList Drop(string text, ParsedList? into = null)
    {
        var list = into ?? new ParsedList([], 0, 0, null, false);
        var ranges = list.Ranges; int accepted = list.Accepted, skipped = list.Skipped; var note = list.Note; var many = list.TooMany;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > MaxLine) { skipped++; continue; }
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                var o = doc.RootElement;
                if (o.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "metadata")
                {
                    if (o.TryGetProperty("copyright", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: <= 200 } cs && cs.All(ch => !char.IsControl(ch))) note = cs;
                    continue;
                }
                if (o.TryGetProperty("cidr", out var cidr) && cidr.ValueKind == JsonValueKind.String && Nets.ParseNetwork(cidr.GetString()) is { } r) { Add(r); }
                else skipped++;
            }
            catch (JsonException) { skipped++; }
        }
        return new ParsedList(ranges, accepted, skipped, note, many);

        void Add(IpRange r) { if (ranges.Count >= MaxNetworks) many = true; else { ranges.Add(r); accepted++; } }
    }

    /// <summary>A plain list: one network or address per line, <c>#</c> and <c>;</c> start a comment (a whole line only).</summary>
    public static ParsedList Netset(string text)
    {
        var ranges = new List<IpRange>(); int accepted = 0, skipped = 0; var many = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line.Length > MaxLine) { skipped++; continue; }
            if (Nets.ParseNetwork(line) is not { } r) { skipped++; continue; }
            if (ranges.Count >= MaxNetworks) { many = true; continue; }
            ranges.Add(r); accepted++;
        }
        return new ParsedList(ranges, accepted, skipped, null, many);
    }
}
