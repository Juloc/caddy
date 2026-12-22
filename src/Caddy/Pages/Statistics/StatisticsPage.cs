using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// The statistics (0.x: "Statistik"): the period, the host and whether the owner's own requests count are chosen in the address; below them one card with the chart and its four numbers as small tags, and two lists side by side (the busiest hosts; one of
/// pages, slowest requests, visitors and refused). The page reads everything itself and is written at once (nothing loads after the page); the live requests are on the tab "Protokoll".
/// </summary>
[Budget(Calls = 6, Trips = 6)]       // the hosts, the file, the line about the reader and, for "refused", the two kinds the guard counted
[Page("/statistics", "stats.read")]
public sealed class StatisticsPage(ReadStatsHosts hosts, ReadStats read, ReadReaderLine reader, ReadRefusedBy refusedBy) : Page
{
    private StatsParams _p = null!;
    private IReadOnlyList<string> _hosts = [];
    private StatsView _view = null!;
    private ReaderLine? _reader;
    private readonly List<RefusedCount> _refused = [];

    public override async ValueTask Load(PageContext c)
    {
        _p = StatsParams.From(c.Query(BackSpans.Param), c.Query("host"), c.Query("own"), c.Query("hideblocked"), c.Query("list"));
        var names = await c.Run(hosts, default(None));
        if (!names.Ok) { c.Fail(names.Error!); return; }
        _hosts = names.Value.Items;
        var view = await c.Run(read, new StatsIn(_p.Period, _p.Host, !_p.ShowOwn, _p.HideBlocked));
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _view = view.Value;
        var status = await c.Run(reader, default(None));
        _reader = status.Ok ? status.Value : null;                       // the line about the reader is a nicety: without it the numbers still stand
        if (_p.List != StatsParams.Refused) return;
        // what the block lists and the countries refused in the span of this page (the guard keeps 90 days, so a longer span shows 90); a person without the shield's read sees none
        var span = _p.Period is "7d" or "30d" or "90d" ? _p.Period : _p.Period is "365d" or "all" ? "90d" : "today";
        foreach (var kind in new[] { "list", "country" })
            if (await c.Run(refusedBy, new RefusedByIn(kind, span)) is { Ok: true } found) _refused.AddRange(found.Value.Rows.Where(static x => x.Requests > 0));
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.stats").Layout("stack l");
        page.Add(new StatsFilters(_p, _hosts));
        var body = new StatsViewBody(_view, _reader, _p);
        page.Add(body);
        if (body.Nothing) return;
        page.Add(new PanelRow(
            // both heads are a tab bar (the left one has its single entry), so the two lists start at the same height
            (1, new PageSection("hosts", null, null,
                new Tabs("stats.hosts", new NavLink(_p.Href(list: StatsParams.Hosts) + "#hosts", "stats.hosts", true)),
                new StatsList(_view, _p, StatsParams.Hosts, _refused))),
            (1, new PageSection("list", null, null,
                new Tabs("stats.lists", [.. StatsParams.Lists.Skip(1).Select(l => new NavLink(_p.Href(list: l) + "#list", "stats." + l, l == _p.Side))]),
                new StatsList(_view, _p, _p.Side, _refused)))));
    }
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
