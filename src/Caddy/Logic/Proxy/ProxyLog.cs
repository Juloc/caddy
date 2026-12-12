using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Caddy.Proxy;

/// <summary>The last attempt to get a certificate for one name: when, whether it worked, and the proxy's own words about it.</summary>
public sealed record CertificateEvent(DateTimeOffset At, bool Ok, string Message);

/// <summary>What the proxy's own log says about the certificate of a name (the last attempt), for the pages that list certificates. Empty until the proxy has said something.</summary>
public interface ICertificateEvents
{
    CertificateEvent? Last(string name);
}

/// <summary>The groups of the proxy log that the chips of the log page filter by. A line may be in several (a failed order is an error and a certificate line).</summary>
[Flags]
public enum ProxyLogKind { Other = 0, Error = 1, Certificate = 2, Configuration = 4 }

/// <summary>One line of the proxy's own log, made readable: the moment, the level in the words of the live log (debug, info, warn, error), the text, and the groups it belongs to.</summary>
public sealed record ProxyLogEntry(long Seq, DateTimeOffset At, string Level, string Text, ProxyLogKind Kind);

/// <summary>
/// Reads one JSON line of Caddy's own log (<c>proxy.json</c>, see <see cref="ConfigBuilder.ProxyLog"/>). Pure: no file, no clock. A line that is not JSON of Caddy's shape is shown as it is at level info rather than lost.
/// The groups: Error is level error or worse; Certificate is the logger <c>tls</c>, <c>tls.*</c> and <c>http.acme_client*</c>; Configuration is <c>admin</c> and <c>admin.*</c> (a load, a change) and <c>http</c> and <c>http.log</c> (the servers that start and stop
/// when a configuration is loaded: "server running"), <c>http.auto_https</c>. Caddy's admin API logs only to the default log (stderr), so <c>admin.api</c> lines are not in this file.
/// </summary>
public static partial class ProxyLogParser
{
    public const int MaxText = 600, MaxMessage = 300;

    private static readonly HashSet<string> Quiet = ["level", "ts", "logger", "msg", "stacktrace"];

    public static ProxyLogEntry Parse(string line, long seq, DateTimeOffset fallbackAt)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Plain(line, seq, fallbackAt);
            var root = doc.RootElement;
            var level = Str(root, "level") is { } l ? l.ToLowerInvariant() : "info";
            var logger = Str(root, "logger") ?? "";
            var msg = Str(root, "msg") ?? "";
            var at = root.TryGetProperty("ts", out var ts) && ts.ValueKind == JsonValueKind.Number && ts.TryGetDouble(out var secs) && secs > 0 && secs < 4e9 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(secs * 1000)) : fallbackAt;
            return new ProxyLogEntry(seq, at, LevelWord(level), Text(root, logger, msg), KindOf(level, logger, msg));
        }
        catch (JsonException) { return Plain(line, seq, fallbackAt); }
    }

    private static ProxyLogEntry Plain(string line, long seq, DateTimeOffset at) => new(seq, at, "info", Clip(line, MaxText), ProxyLogKind.Other);

    /// <summary>Caddy's levels in the four words of the live log; the worst ones (dpanic, panic, fatal) are errors.</summary>
    public static string LevelWord(string level) => level switch { "debug" => "debug", "warn" or "warning" => "warn", "error" or "dpanic" or "panic" or "fatal" => "error", _ => "info" };

    public static ProxyLogKind KindOf(string level, string logger, string msg)
    {
        var kind = ProxyLogKind.Other;
        if (LevelWord(level) == "error") kind |= ProxyLogKind.Error;
        if (logger == "tls" || logger.StartsWith("tls.", StringComparison.Ordinal) || logger.StartsWith("http.acme_client", StringComparison.Ordinal)) kind |= ProxyLogKind.Certificate;
        if (logger == "admin" || logger.StartsWith("admin.", StringComparison.Ordinal) || logger == "http" || logger == "http.log" || logger == "http.auto_https" || msg.StartsWith("autosaved config", StringComparison.Ordinal)) kind |= ProxyLogKind.Configuration;
        return kind;
    }

    /// <summary>Whether a line belongs under a chip: null is "all".</summary>
    public static bool Matches(ProxyLogKind kind, ProxyLogKind? chip) => chip is null || (kind & chip.Value) != 0;

    /// <summary>The chip a word of the address names: all, errors, certs, config (requests are the access log's lines, not this one's).</summary>
    public static bool TryChip(string? word, out ProxyLogKind? chip)
    {
        chip = null;
        switch (word)
        {
            case null or "" or "all": return true;
            case "errors": chip = ProxyLogKind.Error; return true;
            case "certs": chip = ProxyLogKind.Certificate; return true;
            case "config": chip = ProxyLogKind.Configuration; return true;
            default: return false;
        }
    }

    /// <summary>
    /// The certificate event a line tells, if it tells one: an order or renewal that worked (the message says "successfully") or that failed (a warning or an error of the order's loggers), for the name in <c>identifier</c>,
    /// <c>identifiers</c> or, when the line names none, the <c>[name]</c> the error starts with. A line that only says an attempt began or goes on (info) is no event: the last attempt is the last one that ended.
    /// </summary>
    public static IReadOnlyList<(string Name, CertificateEvent Event)> Events(string line, DateTimeOffset fallbackAt)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return [];
            var logger = Str(root, "logger") ?? "";
            if (!(logger.StartsWith("tls.obtain", StringComparison.Ordinal) || logger.StartsWith("tls.renew", StringComparison.Ordinal) || logger.StartsWith("tls.issuance", StringComparison.Ordinal) || logger.StartsWith("http.acme_client", StringComparison.Ordinal))) return [];
            var level = LevelWord(Str(root, "level")?.ToLowerInvariant() ?? "info");
            var msg = Str(root, "msg") ?? "";
            var error = Str(root, "error");
            bool ok;
            if (level == "info" && msg.Contains("successfully", StringComparison.OrdinalIgnoreCase)) ok = true;
            else if (level is "warn" or "error") ok = false;
            else return [];
            var names = Names(root, error);
            if (names.Count == 0) return [];
            var at = root.TryGetProperty("ts", out var ts) && ts.ValueKind == JsonValueKind.Number && ts.TryGetDouble(out var secs) && secs > 0 && secs < 4e9 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(secs * 1000)) : fallbackAt;
            var message = Clip(ok || string.IsNullOrEmpty(error) ? msg : msg + ": " + error, MaxMessage);
            return [.. names.Select(n => (n, new CertificateEvent(at, ok, message)))];
        }
        catch (JsonException) { return []; }
    }

    private static List<string> Names(JsonElement root, string? error)
    {
        var names = new List<string>();
        if (Str(root, "identifier") is { Length: > 0 } one) names.Add(one);
        if (root.TryGetProperty("identifiers", out var many) && many.ValueKind == JsonValueKind.Array)
            foreach (var n in many.EnumerateArray()) if (n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s) names.Add(s);
        if (names.Count == 0 && error is not null && Bracket().Match(error) is { Success: true } m) names.Add(m.Groups[1].Value);
        return [.. names.Select(n => n.ToLowerInvariant()).Where(n => n.Length <= 253).Distinct()];
    }

    [GeneratedRegex(@"^\[([^\]\s]{1,253})\]")]
    private static partial Regex Bracket();

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>"logger: message" and the other fields as <c>name=value</c>. A request object is cut to its method, host and path (no headers, no query: an address may carry a token), and the whole is clipped.</summary>
    private static string Text(JsonElement root, string logger, string msg)
    {
        var sb = new StringBuilder();
        if (logger.Length > 0) sb.Append(logger).Append(": ");
        sb.Append(msg);
        foreach (var p in root.EnumerateObject())
        {
            if (Quiet.Contains(p.Name) || sb.Length >= MaxText) continue;
            sb.Append(' ').Append(p.Name).Append('=');
            if (p.Name == "request" && p.Value.ValueKind == JsonValueKind.Object) sb.Append(Request(p.Value));
            else if (p.Value.ValueKind == JsonValueKind.String) sb.Append(p.Value.GetString());
            else sb.Append(p.Value.GetRawText());
        }
        return Clip(Clean(sb.ToString()), MaxText);
    }

    private static string Request(JsonElement r)
    {
        var uri = Str(r, "uri") ?? "";
        var q = uri.IndexOf('?');
        return (Str(r, "method") ?? "?") + " " + (Str(r, "host") ?? "") + (q >= 0 ? uri[..q] : uri);
    }

    /// <summary>A control character (a line break inside a value) becomes a space: a line stays one line.</summary>
    private static string Clean(string s) => s.Any(char.IsControl) ? new string([.. s.Select(c => char.IsControl(c) ? ' ' : c)]) : s;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>
/// What the proxy log reader keeps, in memory and bounded: the last <see cref="RingSize"/> lines and, per certificate name, the last attempt (at most <see cref="MaxNames"/> names; the oldest go first). Safe for the reader and the pages together.
/// </summary>
public sealed class ProxyLogBook : ICertificateEvents
{
    public const int RingSize = 500, MaxNames = 2000;

    private readonly object _gate = new();
    private readonly LinkedList<ProxyLogEntry> _ring = new();
    private readonly Dictionary<string, CertificateEvent> _events = new(StringComparer.Ordinal);
    private long _seq;

    public long LastSeq { get { lock (_gate) return _seq; } }

    /// <summary>Takes a line of the file: the entry it makes (also kept in the ring) and the certificate events it tells.</summary>
    public ProxyLogEntry Add(string line, DateTimeOffset fallbackAt)
    {
        ProxyLogEntry entry;
        lock (_gate)
        {
            entry = ProxyLogParser.Parse(line, ++_seq, fallbackAt);
            _ring.AddLast(entry);
            if (_ring.Count > RingSize) _ring.RemoveFirst();
            foreach (var (name, e) in ProxyLogParser.Events(line, fallbackAt))
            {
                if (_events.TryGetValue(name, out var old) && old.At > e.At) continue;   // a late line of an older attempt never replaces a newer one
                _events[name] = e;
            }
            if (_events.Count > MaxNames) foreach (var gone in _events.OrderBy(x => x.Value.At).Take(_events.Count - MaxNames).Select(x => x.Key).ToList()) _events.Remove(gone);
        }
        return entry;
    }

    /// <summary>The newest lines of a group, oldest first (the order a log reads in), at most <paramref name="max"/>.</summary>
    public IReadOnlyList<ProxyLogEntry> Recent(ProxyLogKind? chip, int max)
    {
        lock (_gate) return [.. _ring.Where(e => ProxyLogParser.Matches(e.Kind, chip)).TakeLast(Math.Clamp(max, 1, RingSize))];
    }

    public int Count { get { lock (_gate) return _ring.Count; } }

    public CertificateEvent? Last(string name)
    {
        if (name is null || name.Length > 253) return null;
        lock (_gate) return _events.TryGetValue(name.ToLowerInvariant(), out var e) ? e : null;
    }
}
