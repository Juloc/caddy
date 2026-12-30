using Base.Ui;
using Caddy.Live;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The tab "Protokoll" of the statistics: the proxy's own log (errors, certificates, configuration) and the live requests in the base's live log (decision 447): search, times, pause and the download come from it. The kinds are links (the choice is in the
/// address, <c>?cat=</c>), so the page works without script and each kind has a stream of its own (<see cref="CaddyLive.ProxyLogPath"/>). The first lines come from memory (the readers' rings); the rest follows the stream. The download is the same service as
/// JSON (<c>/api/proxy/log</c>, the whole ring of the chip).
/// </summary>
[Page("/statistics/log", "stats.read")]
public sealed class StatisticsLogPage(ReadProxyLog read) : Page
{
    private string _cat = "all";
    private ProxyLogRows _rows = new("all", []);

    public override async ValueTask Load(PageContext c)
    {
        _cat = c.Query("cat") is { } word && Array.IndexOf(ReadProxyLog.Cats, word) >= 0 ? word : "all";
        var result = await c.Run(read, new ProxyLogIn(_cat, ReadProxyLog.DefaultLimit));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _rows = result.Value;
    }

    private static string Href(string cat) => cat == "all" ? "/statistics/log" : "/statistics/log?cat=" + cat;

    public override void Define(PageBody page)
    {
        page.Title("nav.stats").Layout("stack");
        page.CompactHead();
        page.HeadTabs(StatisticsTabs.Bar(log: true));
        // one row over the log: the kind, then what the log itself brings (search, times, pause, download); the log fills the window below it (FillLog)
        page.Add(new FillLog(
            new Capsule("st.log.chips",
                new NavLink(Href("all"), "st.log.all", _cat == "all"),
                new NavLink(Href("errors"), "st.log.errors", _cat == "errors"),
                new NavLink(Href("certs"), "st.log.certs", _cat == "certs"),
                new NavLink(Href("config"), "st.log.config", _cat == "config"),
                new NavLink(Href("requests"), "st.log.requests", _cat == "requests")),
            new ProxyLogBox(_cat, _rows)));
    }
}

/// <summary>The two tabs of the statistics: the numbers and the log. Pages of their own, so the tabs are links.</summary>
internal static class StatisticsTabs
{
    public static Capsule Bar(bool log) => new("st.tabs", new NavLink("/statistics", "st.tab.numbers", !log), new NavLink("/statistics/log", "st.tab.log", log));
}

/// <summary>The live log of the page: the lines as the server wrote them (times in the person's zone) and the stream of the chip. An empty log says so under the box.</summary>
internal sealed class ProxyLogBox(string cat, ProxyLogRows rows) : IComponent
{
    public void Write(ref Html h)
    {
        var zone = h.Context.Zone;
        var lines = new List<LogLine>(rows.Lines.Count);
        foreach (var l in rows.Lines) lines.Add(new LogLine(l.Level, l.Text, TimeZoneInfo.ConvertTime(l.At, zone).ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
        new LiveLog("st.log.label", lines)
        {
            TitleKey = "st.log.title",
            Stream = CaddyLive.ProxyLogPath + (cat == "all" ? "" : "?cat=" + cat),
            Max = ProxyLogBookSize,
            DownloadHref = "/api/proxy/log?limit=" + ProxyLogBookSize + (cat == "all" ? "" : "&cat=" + cat),
        }.Write(ref h);
        if (lines.Count == 0) new Muted("st.log.none").Write(ref h);
    }

    private const int ProxyLogBookSize = Caddy.Proxy.ProxyLogBook.RingSize;
}
