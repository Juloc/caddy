using Base.Core;
using Base.Service;
using Caddy.Proxy;
using Caddy.Statistics;

namespace Caddy.Services;

/// <summary>Which lines: all, errors, certs, config (the proxy's own log) or requests (the access log's live lines); how many (at most the ring's 500).</summary>
public sealed record ProxyLogIn(string? Cat, int? Limit);

/// <summary>One line of the log page and of its download: the moment (UTC), the level (debug, info, warn, error) and the text.</summary>
public sealed record ProxyLogRow(DateTimeOffset At, string Level, string Text);

public sealed record ProxyLogRows(string Cat, IReadOnlyList<ProxyLogRow> Lines);

/// <summary>
/// The lines of the log page, from memory: the proxy's own log (errors, certificates, configuration, see <see cref="ProxyLogReader"/>) or, for the chip "requests", the lines of the live request log. The same service is the download of the page
/// (<c>GET /api/proxy/log?cat=errors&amp;limit=500</c>, a JSON file). The lines carry client addresses (requests) and the proxy's words, so the statistics' permission, as the live request log has.
/// </summary>
[ServiceEndpoint("GET", "/api/proxy/log")]
[NoTool("shows the proxy's own log and the requests with client addresses; a page's own view")]
public sealed class ReadProxyLog(ProxyLogBook book, AccessLogReader requests) : Service<ProxyLogIn, ProxyLogRows>
{
    public const int DefaultLimit = 200;
    public static readonly string[] Cats = ["all", "errors", "certs", "config", "requests"];

    public override ServiceInfo Info => new(Op.Execute, "stats.read", Area.Admin) { ReadsOnly = true };   // the lines it gives stand in memory

    protected override Error? Validate(ProxyLogIn input) =>
        input.Cat is not null && Array.IndexOf(Cats, input.Cat) < 0 ? Error.Invalid("log.cat", "Unknown group.") : input.Limit is < 1 or > ProxyLogBook.RingSize ? Error.Invalid("log.limit", "Between 1 and 500 lines.") : null;

    protected override ValueTask<Result<ProxyLogRows>> Run(Call<ProxyLogIn> c)
    {
        var cat = c.In.Cat is { Length: > 0 } w ? w : "all";
        var limit = c.In.Limit ?? DefaultLimit;
        IReadOnlyList<ProxyLogRow> lines;
        if (cat == "requests")
            lines = [.. requests.Recent().Where(l => !l.Own).TakeLast(limit).Select(l => new ProxyLogRow(l.At, RequestLevel(l.Status), RequestText(l)))];
        else
        {
            ProxyLogParser.TryChip(cat, out var kind);
            lines = [.. book.Recent(kind, limit).Select(e => new ProxyLogRow(e.At, e.Level, e.Text))];
        }
        return ValueTask.FromResult<Result<ProxyLogRows>>(new ProxyLogRows(cat, lines));
    }

    /// <summary>A request in the words of a log line: method, host and path, the status, the client, the time it took.</summary>
    public static string RequestText(LiveLine l) => $"{l.Method} {l.Host}{l.Path} {l.Status} · {l.Client} · {l.Ms} ms";

    public static string RequestLevel(int status) => status >= 500 ? "error" : status >= 400 ? "warn" : "info";
}
