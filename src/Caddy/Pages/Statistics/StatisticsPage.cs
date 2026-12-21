using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// The statistics (0.x: "Statistik"): the period, the host and whether the owner's own requests count are chosen in the address; below them the numbers with their change against the period before, the chart drawn on the server, and the lists of the busiest
/// hosts, paths, slowest requests and loudest clients; the live requests are on the tab "Protokoll" (a button in the head leads there). What is read from the statistics file (DuckDB, a file of its own: its reads are not the page's trips) costs more than a page
/// may take, so it is the part <see cref="StatisticsViewPart"/> that arrives after the page in a box of a fixed height; the page itself has the filters and the names of the hosts.
/// </summary>
[Page("/statistics", "stats.read")]
[Budget(Calls = 4, Trips = 4)]       // the names of the hosts and, for the card "Abgewiesen", what the lists and the countries refused
public sealed class StatisticsPage(ReadStatsHosts hosts, ReadRefusedBy refusedBy) : Page
{
    private StatsParams _p = null!;
    private IReadOnlyList<string> _hosts = [];
    private RefusedByData? _lists, _countries;

    public override async ValueTask Load(PageContext c)
    {
        _p = StatsParams.From(c.Query(BackSpans.Param), c.Query("host"), c.Query("own"), c.Query("hideblocked"));
        var names = await c.Run(hosts, default(None));
        if (!names.Ok) { c.Fail(names.Error!); return; }
        _hosts = names.Value.Items;
        // what the block lists and the countries refused, in the span of this page (the guard keeps 90 days, so a longer span shows 90); a nicety: a person without the shield's read sees no card
        var span = _p.Period is "7d" or "30d" or "90d" ? _p.Period : _p.Period is "365d" or "all" ? "90d" : "today";
        if (await c.Run(refusedBy, new RefusedByIn("list", span)) is { Ok: true } lists) _lists = lists.Value;
        if (await c.Run(refusedBy, new RefusedByIn("country", span)) is { Ok: true } countries) _countries = countries.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.stats").Layout("stack l");
        page.Add(StatisticsTabs.Bar(log: false));
        page.Add(new ActionBar(null, null, new LinkButton("/statistics/log?cat=requests", "stats.open_live", ButtonKind.Primary) { IconName = Ic.Activity }));     // the live requests are on "Protokoll" only (user test C6)
        page.Add(new StatsFilters(_p, _hosts));
        page.Add(new Deferred(_p.Href("/statistics/view"), 1720, 2400) { Uses = ["c/Chart.js"] });
        if (_lists is not null && _countries is not null) page.Add(new RefusedCard(_lists, _countries));      // what the lists and the countries turned away; the Rules tab links here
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
