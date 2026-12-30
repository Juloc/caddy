using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// The statistics (0.x: "Statistik"): the period, the host, the two choices and the list beside the hosts are in the address. The page reads everything itself and is written at once (nothing loads after it); the live requests are on the tab
/// "Protokoll" (the key in the pill leads there).
/// </summary>
[Page("/statistics", "stats.read")]
[Budget(Calls = 5, Trips = 4)]       // the names of the hosts, the file, the line about the reader and, for "refused", what the lists and the countries turned away
public sealed class StatisticsPage(ReadStatsHosts hosts, ReadStats read, ReadReaderLine reader, ReadRefusedBy refusedBy) : Page
{
    private StatsParams _p = null!;
    private IReadOnlyList<string> _hosts = [];
    private StatsView _view = null!;
    private ReaderLine? _reader;
    private List<RefusedCount>? _refused;

    public override async ValueTask Load(PageContext c)
    {
        _p = StatisticsAddress.Of(c);
        var names = await c.Run(hosts, default(None));
        if (!names.Ok) { c.Fail(names.Error!); return; }
        _hosts = names.Value.Items;
        var view = await c.Run(read, new StatsIn(_p.Period, _p.Host, !_p.ShowOwn, _p.HideBlocked));
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _view = view.Value;
        var status = await c.Run(reader, default(None));
        _reader = status.Ok ? status.Value : null;                       // the line about the reader is a nicety: without it the numbers still stand
        // what the block lists and the countries refused, in the span of this page (the guard keeps 90 days, so a longer span shows 90); a nicety: a person without the shield's read sees no such list
        var span = _p.Period is "7d" or "30d" or "90d" ? _p.Period : _p.Period is "365d" or "all" ? "90d" : "today";
        foreach (var kind in new[] { "list", "country" })
            if (await c.Run(refusedBy, new RefusedByIn(kind, span)) is { Ok: true } found) (_refused ??= []).AddRange(found.Value.Rows.Where(static x => x.Requests > 0));
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.stats").Layout("stack l");
        page.CompactHead();
        page.HeadTabs(StatisticsTabs.Bar(log: false));
        page.Add(new ActionBar(null, null, new LinkButton("/statistics/log?cat=requests", "stats.open_live", ButtonKind.Primary) { IconName = Ic.Activity }));     // the live requests are on "Protokoll" only (user test C6)
        page.Add(new StatsFilters(_p, _hosts));
        page.Add(new StatsViewBody(_view, _reader, _p, _refused));
    }
}

/// <summary>The state of the statistics as the address of a request says it.</summary>
internal static class StatisticsAddress
{
    public static StatsParams Of(PageContext c) => StatsParams.From(c.Query(BackSpans.Param), c.Query("host"), c.Query("own"), c.Query("hideblocked"), c.Query("list"));
}

/// <summary>What the statistics file says for the address: the chart and the lists (without what was refused). Its own address, as a link or a script can ask for it alone.</summary>
[Part("/statistics/view", "stats.read")]
public sealed class StatisticsViewPart(ReadStats read, ReadReaderLine reader) : Part
{
    private StatsParams _p = null!;
    private StatsView _view = null!;
    private ReaderLine? _reader;

    public override async ValueTask Load(PageContext c)
    {
        _p = StatisticsAddress.Of(c);
        var view = await c.Run(read, new StatsIn(_p.Period, _p.Host, !_p.ShowOwn, _p.HideBlocked));
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _view = view.Value;
        var status = await c.Run(reader, default(None));
        _reader = status.Ok ? status.Value : null;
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
