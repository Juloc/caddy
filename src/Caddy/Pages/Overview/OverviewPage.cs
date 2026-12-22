using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The overview, the start page of the app: a line about the proxy only when something is wrong with it, four cards (requests today, protection, certificates, DDNS; two by two on a wide screen), each with its number, what stands behind it and the way to its
/// page, and under them the last changes. All of it is written with the page (nothing loads after it). With script the page follows the live channel (<see cref="CaddyLive.OverviewPath"/>): a region that changed asks its own part for new markup (the same
/// component as at load) and puts it in place; the feed of changes gets a row when an apply ends. What waits for an apply is the page's action "Review changes (n)".
/// </summary>
[Budget(Calls = 4, Trips = 8)]       // the head asks the proxy when its view is not good any more
[Page("/overview", "proxy.read")]
public sealed class OverviewPage(ReadOverview overview, ReadTodayNumbers today, ReadHead head, ReadStats stats) : Page
{
    private OverviewData _data = null!;
    private TodayNumbers _today = null!;
    private TodayNumbers? _last24;
    private Proxy.ProxyLiveView _head = null!;
    private bool _canApply;
    private int _down;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var data = await c.Run(overview, default(None));
        if (!data.Ok) { c.Fail(data.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        var view = await c.Run(head, new HeadIn());
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _data = data.Value; _today = numbers.Value; _head = view.Value.View!; _down = view.Value.Down;
        _last24 = await OverviewCards.Last24(c, stats, _today);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.overview").Layout("fb-stack");     // one gap between everything
        if (_canApply && PendingAction.Bar(null, _head.Status.PendingChanges) is { } bar) page.Add(bar);
        page.Add(new LiveRegion(OverviewHead.Region, "/overview/head", CaddyLive.OverviewPath, new OverviewHead(_head, _canApply, _down)));
        // two signals (the log's cycle and a write) name the same cards, so the one region stands in the other
        page.Add(OverviewCards.Regions(_data, _today, _last24));
        page.Add(new El(Tag.Div, new RecentChanges(_data.Recent), new MoreLink("/routes/history", "ov.recent.all")).Class("stack").Class("s"));
    }
}

/// <summary>The head's own address: what the part answers (and what a person without script opens): the head alone.</summary>
[Part("/overview/head", "proxy.read")]
public sealed class OverviewHeadPart(ReadHead read) : Part
{
    private Proxy.ProxyLiveView? _view;
    private bool _canApply;
    private int _down;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var result = await c.Run(read, new HeadIn());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.View; _down = result.Value.Down;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new OverviewHead(_view!, _canApply, _down);
}

/// <summary>The cards again, for the log's cycle: with the inner region, so the page keeps both names.</summary>
[Part("/overview/requests", "proxy.read")]
public sealed class OverviewRequestsPart(ReadOverview read, ReadTodayNumbers today, ReadStats stats) : Part
{
    private OverviewData _data = null!;
    private TodayNumbers _today = null!;
    private TodayNumbers? _last24;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        _data = result.Value; _today = numbers.Value;
        _last24 = await OverviewCards.Last24(c, stats, _today);
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => OverviewCards.Inner(_data, _today, _last24);
}

/// <summary>The four cards: asked for when a write, the protection's numbers or the minute's look say they changed.</summary>
[Part("/overview/tiles", "proxy.read")]
public sealed class OverviewTilesPart(ReadOverview read, ReadTodayNumbers today, ReadStats stats) : Part
{
    private OverviewData _data = null!;
    private TodayNumbers _today = null!;
    private TodayNumbers? _last24;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        _data = result.Value; _today = numbers.Value;
        _last24 = await OverviewCards.Last24(c, stats, _today);
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new OverviewCards(_data, _today, _last24);
}

/// <summary>"Check again" of the head: the proxy's status is thrown away and asked for anew; the person comes back to the overview.</summary>
[Page("/overview/recheck", "proxy.read", PostOnly = true, MaxBody = 4096)]
public sealed class OverviewRecheckPage(RecheckProxy recheck) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(recheck, default(None));
        return result.Ok ? PageResult.Redirect("/overview") : PageResult.Fail(result.Error!);
    }
}
