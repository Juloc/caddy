using System.Net;
using System.Text;
using System.Runtime.InteropServices;

namespace Caddy.Protection;

public sealed record BlockLine(string Address, DateTimeOffset ExpiresAt, string Reason);

/// <summary>
/// The block list file of the guard module (ARCHITECTURE.md, sections 5 and 10): one exact address per line, <c>address|RFC 3339 expiry|reason</c>, and after them the addresses
/// that are never banned nor limited, <c>key|always</c> (an address, or an IPv6 /64 as <c>2001:db8:0:1::/64</c>): the owner's exceptions and signed-in devices. A guard older than
/// Caddy 1.0 skips such a line (its second part is no time).
/// The module re-reads it when its modification time changes. Written by a temp file in the same folder, flushed, renamed over the old one, the folder flushed,
/// then parsed back with the module's own rules and compared with what was meant.
/// </summary>
public static class BlockList
{
    public const int MaxReason = 200;

    /// <summary>A reason fit for one line: no control characters (a line break would start another entry), no pipe is needed to be removed (the module splits into three parts only), at most 200 characters.</summary>
    public static string CleanReason(string? reason)
    {
        var s = new string([.. (reason ?? "").Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        if (s.Length == 0) s = "blocked by the owner";
        return s.Length > MaxReason ? s[..MaxReason] : s;
    }

    public const string Always = "always";
    /// <summary>The second kind of line: never rate-limited, but the bans still apply (the owner's learned addresses).</summary>
    public const string NoLimit = "nolimit";

    public static string Format(IEnumerable<BlockLine> lines, IEnumerable<string>? always = null, IEnumerable<string>? noLimit = null) =>
        string.Concat(lines.OrderBy(l => l.Address, StringComparer.Ordinal).Select(l => $"{l.Address}|{l.ExpiresAt.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ}|{CleanReason(l.Reason)}\n"))
        + string.Concat((always ?? []).Where(IsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(k => $"{k}|{Always}\n"))
        + string.Concat((noLimit ?? []).Where(IsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(k => $"{k}|{NoLimit}\n"));

    /// <summary>A key the module takes: an address, or an IPv6 network with exactly /64 (the module's <c>validBanKey</c>).</summary>
    public static bool IsKey(string key) =>
        IPAddress.TryParse(key, out _) ? !key.Contains('/')
        : key.EndsWith("/64", StringComparison.Ordinal) && IPAddress.TryParse(key[..^3], out var n) && n.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && AddressRules.PrefixKey(n) == key;

    /// <summary>The keys of the "always" lines, read the way the module reads them.</summary>
    public static HashSet<string> ParseAlways(string text) => ParseKind(text, Always);

    /// <summary>The keys of the "nolimit" lines, read the way the module reads them.</summary>
    public static HashSet<string> ParseNoLimit(string text) => ParseKind(text, NoLimit);

    private static HashSet<string> ParseKind(string text, string kind) =>
        text.Split('\n').Select(l => l.Split('|', 3)).Where(p => p.Length >= 2 && p[1].Trim() == kind && IsKey(p[0].Trim())).Select(p => p[0].Trim()).ToHashSet(StringComparer.Ordinal);

    /// <summary>Reads a file the way the module does: a line with fewer than two parts, an address that does not parse, an expiry that does not parse or is past is skipped.</summary>
    public static Dictionary<string, BlockLine> Parse(string text, DateTimeOffset now)
    {
        var result = new Dictionary<string, BlockLine>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split('|', 3);
            if (parts.Length < 2 || !IsKey(parts[0].Trim())) continue;
            if (!DateTimeOffset.TryParse(parts[1].Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var expires) || expires <= now) continue;
            var reason = parts.Length == 3 && parts[2].Trim().Length > 0 ? parts[2].Trim() : "blocked by the owner";
            var key = AddressRules.KeyOfText(parts[0].Trim());   // an IPv6 address and its /64 are one entry
            result[key] = new BlockLine(key, expires, reason);
        }
        return result;
    }

    [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);

    private static void SyncDirectory(string dir)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fd = open(dir, 0);
        if (fd < 0) return;
        try { fsync(fd); } finally { close(fd); }
    }

    /// <summary>Writes the file and checks it. Returns null when the file read back holds exactly these entries, else a short reason; on a mismatch the previous file is put back.</summary>
    public static string? Write(string path, IReadOnlyList<BlockLine> lines, DateTimeOffset now, IReadOnlyCollection<string>? always = null, IReadOnlyCollection<string>? noLimit = null)
    {
        var dir = Path.GetDirectoryName(path)!;
        var temp = path + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp";   // a name of its own: two writers never share a temporary file
        // an IPv6 address is written as its /64 key; two rows for one key are one line, the later end wins
        lines = [.. lines.Select(l => l with { Address = AddressRules.KeyOfText(l.Address) }).GroupBy(l => l.Address).Select(g => g.OrderByDescending(l => l.ExpiresAt).First())];
        always = [.. (always ?? []).Where(IsKey).Distinct(StringComparer.Ordinal)];
        noLimit = [.. (noLimit ?? []).Where(IsKey).Distinct(StringComparer.Ordinal)];
        var written = Encoding.UTF8.GetBytes(Format(lines, always, noLimit));
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(dir);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
            using (var fs = new FileStream(temp, options)) { fs.Write(written); fs.Flush(flushToDisk: true); }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            File.Move(temp, path, overwrite: true);
            SyncDirectory(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { File.Delete(temp); } catch (IOException) { } return "write: " + e.GetType().Name; }

        var text = File.ReadAllText(path);
        var back = Parse(text, now);
        var wanted = lines.Where(l => l.ExpiresAt > now).ToDictionary(l => l.Address);
        var same = back.Count == wanted.Count && wanted.All(w => back.TryGetValue(w.Key, out var b) && Math.Abs((b.ExpiresAt - w.Value.ExpiresAt).TotalMilliseconds) < 1);
        if (same && ParseAlways(text).SetEquals(always) && ParseNoLimit(text).SetEquals(noLimit)) return null;
        // what the module reads must be what was meant, or what it read before: put back by a temporary file and a rename, never by writing into the live file.
        // Only when the file is still the one written here: another writer may have replaced it since, and its newer file must not be overwritten by an older one.
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(written)) return "parse-back differs";
        if (previous is null) File.Delete(path);
        else
        {
            var back2 = path + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp";
            File.WriteAllBytes(back2, previous); File.Move(back2, path, overwrite: true);
        }
        return "parse-back differs";
    }
}
