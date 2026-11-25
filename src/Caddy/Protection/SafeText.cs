using System.Text;

namespace Caddy.Protection;

/// <summary>Text that came from a request (a path, a host, a reason in a log line) before it goes into a database column or a file: no control character (a NUL is refused by PostgreSQL), no unpaired surrogate, a length.</summary>
public static class SafeText
{
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        for (var i = 0; i < s.Length && sb.Length < max; i++)
        {
            var c = s[i];
            if (char.IsControl(c)) continue;
            if (char.IsHighSurrogate(c)) { if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) && sb.Length + 2 <= max) { sb.Append(c).Append(s[++i]); } continue; }
            if (char.IsLowSurrogate(c)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
