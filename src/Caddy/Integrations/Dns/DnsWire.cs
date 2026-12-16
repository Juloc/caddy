using System.Text;

namespace Caddy.Dns;

/// <summary>
/// How a record's value is written for the providers whose APIs speak zone-file text (deSEC, Hetzner, and the TXT quotes of the others): the app's <see cref="DnsRecord"/> has the plain destination ("mail.example.com", the text of a TXT) and a
/// priority of its own, the provider's text has a trailing dot on a name, the priority in front of an MX and quotes round a TXT. Pure, so every case is tested without a provider.
/// </summary>
internal static class DnsWire
{
    /// <summary>"@" for the domain itself, else the part before the domain. A name outside the domain is kept as it is.</summary>
    public static string Relative(string name, string domain)
    {
        var n = name.Trim().TrimEnd('.').ToLowerInvariant(); var d = domain.TrimEnd('.').ToLowerInvariant();
        if (n == d || n == "@" || n.Length == 0) return "@";
        return n.EndsWith("." + d, StringComparison.Ordinal) ? n[..^(d.Length + 1)] : n;
    }

    public static string Full(string name, string domain) => name == "@" ? domain : name + "." + domain;

    /// <summary>The text of a TXT as the provider shows it ("one" "two" or plain) to what a person typed: quotes off, the strings joined, \" and \\ undone. Text that is not in quotes is kept.</summary>
    public static string TxtRead(string wire)
    {
        var s = wire.Trim();
        if (s.Length < 2 || s[0] != '"') return wire;
        var sb = new StringBuilder(); var i = 0;
        while (i < s.Length)
        {
            if (s[i] == ' ') { i++; continue; }
            if (s[i] != '"') return wire;                              // not a row of quoted strings: leave it as the provider wrote it
            i++;
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length) i++;
                sb.Append(s[i++]);
            }
            if (i >= s.Length) return wire;                            // a quote that never closes
            i++;
        }
        return sb.ToString();
    }

    /// <summary>A TXT as zone-file text: in quotes, with \ and " escaped, in strings of at most 255 characters.</summary>
    public static string TxtWrite(string text)
    {
        var parts = new List<string>();
        for (var i = 0; i < Math.Max(text.Length, 1); i += 255)
            parts.Add("\"" + text.Substring(i, Math.Min(255, text.Length - i)).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        return string.Join(' ', parts);
    }

    private static bool IsName(string type) => type is "CNAME" or "NS" or "PTR" or "MX";

    /// <summary>The priority and the destination of one value as the provider writes it.</summary>
    public static (int? Priority, string Destination) Read(string type, string wire)
    {
        if (type == "TXT") return (null, TxtRead(wire));
        if (type == "MX")
        {
            var sp = wire.IndexOf(' ');
            if (sp > 0 && int.TryParse(wire[..sp], out var p)) return (p > 0 ? p : null, wire[(sp + 1)..].Trim().TrimEnd('.'));
        }
        return (null, IsName(type) ? wire.Trim().TrimEnd('.') : wire);
    }

    /// <summary>One value as the provider wants it: a name with its dot, an MX with its priority, a TXT in quotes.</summary>
    public static string Write(string type, int? priority, string destination) => type switch
    {
        "TXT" => TxtWrite(destination),
        "MX" => $"{priority ?? 0} {Dotted(destination)}",
        "CNAME" or "NS" or "PTR" => Dotted(destination),
        _ => destination,
    };

    private static string Dotted(string name) => name.EndsWith('.') ? name : name + ".";
}
