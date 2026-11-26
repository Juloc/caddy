using System.Net;
using System.Text;
using System.Runtime.InteropServices;

namespace Caddy.Protection;

public sealed record BlockLine(string Address, DateTimeOffset ExpiresAt, string Reason);

/// <summary>
/// The block list file of the guard module (ARCHITECTURE.md, sections 5 and 10): one exact address per line, <c>address|RFC 3339 expiry|reason</c>.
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

    public static string Format(IEnumerable<BlockLine> lines) =>
        string.Concat(lines.OrderBy(l => l.Address, StringComparer.Ordinal).Select(l => $"{l.Address}|{l.ExpiresAt.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ}|{CleanReason(l.Reason)}\n"));

    /// <summary>Reads a file the way the module does: a line with fewer than two parts, an address that does not parse, an expiry that does not parse or is past is skipped.</summary>
    public static Dictionary<string, BlockLine> Parse(string text, DateTimeOffset now)
    {
        var result = new Dictionary<string, BlockLine>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split('|', 3);
            if (parts.Length < 2 || !IPAddress.TryParse(parts[0].Trim(), out _)) continue;
            if (!DateTimeOffset.TryParse(parts[1].Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var expires) || expires <= now) continue;
            var reason = parts.Length == 3 && parts[2].Trim().Length > 0 ? parts[2].Trim() : "blocked by the owner";
            result[parts[0].Trim()] = new BlockLine(parts[0].Trim(), expires, reason);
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
    public static string? Write(string path, IReadOnlyList<BlockLine> lines, DateTimeOffset now)
    {
        var dir = Path.GetDirectoryName(path)!;
        var temp = path + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp";   // a name of its own: two writers never share a temporary file
        // two rows for one address are one line, the later end wins
        lines = [.. lines.GroupBy(l => l.Address).Select(g => g.OrderByDescending(l => l.ExpiresAt).First())];
        var written = Encoding.UTF8.GetBytes(Format(lines));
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

        var back = Parse(File.ReadAllText(path), now);
        var wanted = lines.Where(l => l.ExpiresAt > now).ToDictionary(l => l.Address);
        var same = back.Count == wanted.Count && wanted.All(w => back.TryGetValue(w.Key, out var b) && Math.Abs((b.ExpiresAt - w.Value.ExpiresAt).TotalMilliseconds) < 1);
        if (same) return null;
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
