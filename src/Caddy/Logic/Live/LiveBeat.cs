using Base.Ui;
using Base.Web;
using Caddy.Statistics;

namespace Caddy.Live;

/// <summary>
/// The topics of Caddy's live streams (the base's <see cref="LiveHub"/>) and the language they are split by: a row of a feed is made on the server with the words of ONE language (its tone is told to a screen reader in words), so a topic belongs to
/// a language. The stream's call carries the language a page would use for the person (a person with "system" gets the one the browser asks for), so the rows are in the words of the page.
/// </summary>
public static class LiveTopics
{
    public const string Overview = "overview", Log = "log", LogAll = "log-all";

    /// <summary>The languages of the app's texts (the base's and the app's files have exactly these).</summary>
    public static readonly string[] Languages = ["de", "en"];

    public static string Language(string? language) => Array.IndexOf(Languages, language) >= 0 ? language! : Languages[0];

    public static string For(string kind, string? language) => kind + ":" + Language(language);

    /// <summary>The topic of one chip of the log page (all, errors, certs, config, requests): the same for every language.</summary>
    public static string ProxyLog(string? chip) => "proxylog:" + (string.IsNullOrEmpty(chip) ? "all" : chip);

    /// <summary>The topic that carries the live request lines as events of the live log (the chip "requests").</summary>
    public static readonly string ProxyLogRequests = ProxyLog("requests");
}

/// <summary>
/// What tells the live streams that something changed (design 1.0, section 6): a read of the log, a write that committed, the proxy that was touched, the protection's counters. It publishes to the base's <see cref="LiveHub"/> and does nothing at all while
/// nobody watches (a stream is open or not: <see cref="LiveHub.Subscribers"/>). A signal is the base's region event (<c>PublishRegion</c>) naming a region of the overview (<c>requests</c>, <c>head</c>, <c>tiles</c>): the page asks its own part for the new markup, in the language
/// of the request, so a value is written by the same component as at load. A signal is sent at most once in <see cref="Interval"/> per region (the last one is never lost: a timer sends it late). The rows of the live log are the one thing that is
/// written here, as markup of the base's <see cref="LiveFeed"/>, once per language that has a watcher.
/// </summary>
public sealed class LiveBeat : IDisposable
{
    public const int MaxRowsPerCycle = 25;

    private readonly LiveHub _hub;
    private readonly TextCatalog _texts;
    private readonly Throttle _requests, _head, _tiles;
    private readonly ITimer _poll;

    /// <summary>The least time between two signals of one region. A test shortens it.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(1);

    public LiveBeat(LiveHub hub, TextCatalog texts, TimeProvider clock, TimeSpan? interval = null)
    {
        _hub = hub; _texts = texts;
        Interval = interval ?? TimeSpan.FromSeconds(1);
        _requests = new Throttle(clock, Interval, () => Signal("requests"));
        _head = new Throttle(clock, Interval, () => Signal("head"));
        _tiles = new Throttle(clock, Interval, () => Signal("tiles"));
        // what nobody tells us (a DDNS job that ran, a certificate check, a hand edit at the proxy): once a minute while the overview is open
        _poll = clock.CreateTimer(_ => { if (Watching(LiveTopics.Overview)) { _head.Poke(); _tiles.Poke(); } }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>Whether a stream of this kind is open, in any language.</summary>
    public bool Watching(string kind)
    {
        foreach (var language in LiveTopics.Languages) if (_hub.Subscribers(LiveTopics.For(kind, language)) > 0) return true;
        return false;
    }

    /// <summary>Whether any live stream of the app is open: the reader of the access log then looks every second instead of every ten.</summary>
    public bool Watched => Watching(LiveTopics.Overview) || Watching(LiveTopics.Log) || Watching(LiveTopics.LogAll) || _hub.Subscribers(LiveTopics.ProxyLogRequests) > 0;

    public void RequestsChanged() { if (Watching(LiveTopics.Overview)) _requests.Poke(); }
    public void HeadChanged() { if (Watching(LiveTopics.Overview)) _head.Poke(); }
    public void TilesChanged() { if (Watching(LiveTopics.Overview)) _tiles.Poke(); }

    private void Signal(string region)
    {
        foreach (var language in LiveTopics.Languages) _hub.PublishRegion(LiveTopics.For(LiveTopics.Overview, language), region);
    }

    /// <summary>A new row for a feed of the overview (the last changes): the markup of the row in each language that has a watcher.</summary>
    public void OverviewRow(Func<TextSet, FeedItem> item)
    {
        foreach (var language in LiveTopics.Languages)
        {
            var topic = LiveTopics.For(LiveTopics.Overview, language);
            if (_hub.Subscribers(topic) > 0) _hub.Publish(topic, "message", LiveFeed.Row(_texts.For(language), item(_texts.For(language))));
        }
    }

    /// <summary>The newest lines of a cycle of the reader go to the live log: the markup of each row, once per language with a watcher; the owner's own requests only to the stream that asks for all.</summary>
    public void LogRows(IReadOnlyList<LiveLine> lines)
    {
        if (lines.Count == 0) return;
        var take = lines.Count > MaxRowsPerCycle ? lines.Skip(lines.Count - MaxRowsPerCycle) : lines;
        if (_hub.Subscribers(LiveTopics.ProxyLogRequests) > 0)
            foreach (var line in take.Where(l => !l.Own)) _hub.PublishLog(LiveTopics.ProxyLogRequests, Caddy.Services.ReadProxyLog.RequestText(line), line.At, Caddy.Services.ReadProxyLog.RequestLevel(line.Status));
        foreach (var language in LiveTopics.Languages)
        {
            var visible = LiveTopics.For(LiveTopics.Log, language);
            var all = LiveTopics.For(LiveTopics.LogAll, language);
            var forVisible = _hub.Subscribers(visible) > 0;
            var forAll = _hub.Subscribers(all) > 0;
            if (!forVisible && !forAll) continue;
            var texts = _texts.For(language);
            foreach (var line in take)
            {
                var row = LiveFeed.Row(texts, LogFeed.Item(line));
                if (forAll) _hub.Publish(all, "message", row);
                if (forVisible && !line.Own) _hub.Publish(visible, "message", row);
            }
        }
    }

    public void Dispose() { _poll.Dispose(); _requests.Dispose(); _head.Dispose(); _tiles.Dispose(); }

    /// <summary>"At most once in an interval, and never lose the last": the first poke fires at once, the ones that follow inside the interval become one late firing.</summary>
    private sealed class Throttle(TimeProvider clock, TimeSpan interval, Action fire) : IDisposable
    {
        private readonly object _gate = new();
        private DateTimeOffset _last = DateTimeOffset.MinValue;
        private ITimer? _timer;

        public void Poke()
        {
            lock (_gate)
            {
                if (_timer is not null) return;                                   // one is waiting already: it will carry this poke too
                var wait = _last + interval - clock.GetUtcNow();
                if (wait > TimeSpan.Zero)
                {
                    _timer = clock.CreateTimer(_ => { lock (_gate) { _timer?.Dispose(); _timer = null; _last = clock.GetUtcNow(); } Run(); }, null, wait, Timeout.InfiniteTimeSpan);
                    return;
                }
                _last = clock.GetUtcNow();
            }
            Run();
        }

        private void Run() { try { fire(); } catch { /* a signal that cannot be sent is lost, never a failure of the caller */ } }

        public void Dispose() { lock (_gate) { _timer?.Dispose(); _timer = null; } }
    }
}

/// <summary>One line of the access log as a row of the live feed: language-neutral (a method, a host and path, the status, the client with its country, the time it took), so the page and the stream write the same row.</summary>
public static class LogFeed
{
    /// <summary>The row of a line. With a zone the time is written in it (the page's first rows). Without one the time is the moment in UTC as ISO 8601 ("2026-12-01T09:05:07Z"): the stream is shared by people in other zones, so the script of the page (StatisticsPage.js) writes it in the person's zone.</summary>
    public static FeedItem Item(LiveLine l, TimeZoneInfo? zone = null)
    {
        var tone = l.Status >= 500 ? FeedTone.Danger : l.Status >= 400 ? FeedTone.Warn : l.Status >= 300 ? FeedTone.Muted : FeedTone.Ok;
        var country = l.Country is { Length: 2 } code ? " " + Flag(code) + " " + code : "";
        return new FeedItem(l.Method + " " + l.Host + l.Path, tone, null, Clock(l.At, zone), l.Status + " · " + l.Client + country + " · " + l.Ms + " ms");
    }

    // stopgap for base: LiveFeed rows carry only written text, so the stream cannot hold the moment (LiveLog does, decision 448); until base's feed does, Caddy writes the moment and its own script shows it in the zone
    public static string Clock(DateTimeOffset at, TimeZoneInfo? zone) =>
        zone is null ? at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)
                     : TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The flag of a country code (two letters) as the regional indicator symbols; anything else is the code itself.</summary>
    public static string Flag(string code) =>
        code.Length == 2 && code.All(char.IsAsciiLetterUpper) ? char.ConvertFromUtf32(0x1F1E6 + code[0] - 'A') + char.ConvertFromUtf32(0x1F1E6 + code[1] - 'A') : code;
}
