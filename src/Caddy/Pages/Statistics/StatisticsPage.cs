using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// The statistics (0.x: "Statistik"): the period, the host and whether the owner's own requests count are chosen in the address; below them the numbers with their change against the period before, the chart drawn on the server, and the lists of the busiest
/// hosts, paths, slowest requests and loudest clients; beside them (below on a phone) the live log, a feed that follows the live channel. What is read from the statistics file (DuckDB, a file of its own: its reads are not the page's trips) costs more than a page
/// may take, so it is the part <see cref="StatisticsViewPart"/> that arrives after the page in a box of a fixed height; the page itself has the filters, the names of the hosts and the first rows of the live log, from memory.
/// </summary>
[Page("/statistics", "stats.read")]
public sealed class StatisticsPage(ReadStatsHosts hosts, ReadLiveLog log) : Page
{
    private StatsParams _p = null!;
    private IReadOnlyList<string> _hosts = [];
    private IReadOnlyList<LiveLine> _rows = [];
    private bool _canBlock;

    public override async ValueTask Load(PageContext c)
    {
        _p = StatsParams.From(c.Query(BackSpans.Param), c.Query("host"), c.Query("own"), c.Query("hideblocked"));
        var names = await c.Run(hosts, default(None));
        if (!names.Ok) { c.Fail(names.Error!); return; }
        var recent = await c.Run(log, new LiveLogIn(!_p.ShowOwn));
        if (!recent.Ok) { c.Fail(recent.Error!); return; }
        _hosts = names.Value.Items; _rows = recent.Value.Lines; _canBlock = c.Allows("protection.write");
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.stats").Layout("stack l");
        page.Add(StatisticsTabs.Bar(log: false));
        page.Add(new StatsFilters(_p, _hosts));
        page.Add(new Grid("st-grid",
            new Deferred(_p.Href("/statistics/view"), 1720, 2400) { Uses = ["p/StatisticsPage.css", "c/Chart.js"] },
            new StatsLogFeed(_rows, _p.ShowOwn, _p.Host is not null)));
    }
}

/// <summary>The live log as a feed: the newest lines at load (from memory), then every line the access log's reader reads, from the stream that has the owner's own requests or not as the page's address asks.</summary>
internal sealed class StatsLogFeed(IReadOnlyList<LiveLine> lines, bool showOwn, bool hostChosen) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/StatisticsPage.css"); h.Use("p/StatisticsPage.js");
        var rows = new List<FeedItem>(lines.Count);
        for (var i = lines.Count - 1; i >= 0; i--) rows.Add(Live.LogFeed.Item(lines[i], h.Context.Zone));            // the newest is on top
        h.Open(Tag.Aside); h.Class("st-aside"u8); h.Set(Attr.Data("zone"), h.Context.Zone.Id);
        new LiveFeed("stats.live", rows) { TitleKey = "stats.live", Stream = showOwn ? CaddyLive.LogAllPath : CaddyLive.LogPath, Max = 60 }.Write(ref h);
        // the stream's topic is made from the caller alone, which knows no host of the address (finding for the base): the log is of every host, and says so when one is chosen
        if (hostChosen) { h.Open(Tag.P); h.Class("st-note"u8); h.T("stats.live_hint"); h.Close(Tag.P); }
        h.Close(Tag.Aside);
    }
}

/// <summary>What the statistics file says for the address: the numbers, the chart and the lists. Its own address, so a person without script reaches it with the link the page shows in its place.</summary>
[Part("/statistics/view", "stats.read")]
public sealed class StatisticsViewPart(ReadStats read, ReadReaderLine reader) : Part
{
    private StatsParams _p = null!;
    private StatsView _view = null!;
    private ReaderLine? _reader;

    public override async ValueTask Load(PageContext c)
    {
        _p = StatsParams.From(c.Query(BackSpans.Param), c.Query("host"), c.Query("own"), c.Query("hideblocked"));
        var view = await c.Run(read, new StatsIn(_p.Period, _p.Host, !_p.ShowOwn, _p.HideBlocked));
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _view = view.Value;
        var status = await c.Run(reader, default(None));
        _reader = status.Ok ? status.Value : null;                       // the line about the reader is a nicety: without it the numbers still stand
    }

    public override string TitleKey => "nav.stats";
    public override IComponent Define() => new StatsViewBody(_view, _reader, _p);
}

/// <summary>
/// "Block this address" from a list of clients: the question first (a page, DIALOG-01), whose button posts the same address again. The block is for an hour and says where it came from; the one the person is using themselves is refused by the service.
/// </summary>
[Page("/statistics/block", "protection.write")]
public sealed class StatisticsBlockPage(CreateBlock create) : Page
{
    public const int Minutes = 60;
    /// <summary>What the block says about where it came from (the text is stored with the block, in English as every stored reason).</summary>
    public const string Reason = "From the statistics";

    private string _address = "";

    public override ValueTask Load(PageContext c)
    {
        _address = System.Net.IPAddress.TryParse(c.Query("address"), out var ip) ? ip.ToString() : "";
        if (_address.Length == 0) c.Fail(Error.NotFound());
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) =>
        page.Title("prot.new").AddDialog(new Confirm("prot.new", "stats.block_text", "address", _address, "prot.block", "/statistics/block?address=" + Uri.EscapeDataString(_address), "/statistics") { IconName = Ic.Shield });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the address travels in the address of the post (as in the address of the question), so a refusal can show the question again: Load reads it again
        var address = System.Net.IPAddress.TryParse(c.Query("address"), out var ip) ? ip.ToString() : null;
        if (address is null) return PageResult.Fail(Error.NotFound());
        var result = await c.Run(create, new BlockIn(address, Reason, Minutes));
        return result.Ok ? PageResult.Redirect("/statistics", "prot.blocked") : FormFail.Of(result.Error!);
    }
}
