using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The overview, the start page of the app (0.x: the first screen): the state of the proxy in one head, four tiles (requests today, protection, certificates, DDNS) and the last changes. Without script it shows the state at load. With script the page follows the
/// live channel (<see cref="CaddyLive.OverviewPath"/>): a region that changed asks its own part for new markup (the same component as at load, in the person's language) and puts it in place through the base's one fragment function; what changed lights up
/// (<c>flash</c>), what did not stays untouched; the feed of changes gets a row when an apply ends. The menu's badges (certificates and DDNS on Domains, blocks on Protection) are on every page, from the counts Caddy keeps in memory (<see cref="Caddy.Live.MenuCounts"/>); this page's read keeps them current too.
/// What is slow is not in the page's own request: the head asks the proxy, so it is in the page when the live view is still good in memory, else it arrives after the page as a part in a box of its height.
/// </summary>
[Page("/overview", "proxy.read")]
public sealed class OverviewPage(ReadOverview overview, ReadTodayNumbers today, ReadHead head) : Page
{
    private OverviewData _data = null!;
    private TodayNumbers _today = null!;
    private Proxy.ProxyLiveView? _head;
    private bool _canApply;
    private int _down;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var data = await c.Run(overview, default(None));
        if (!data.Ok) { c.Fail(data.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        var view = await c.Run(head, new HeadIn(CachedOnly: true));
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _data = data.Value; _today = numbers.Value; _head = view.Value.View; _down = view.Value.Down;
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.overview").HeadInBarOnly();
        if (_canApply && PendingAction.Bar(null, _head?.Status.PendingChanges ?? 0) is { } bar) page.Add(bar);
        // ONE stream for the page: the three regions and the feed all name CaddyLive.OverviewPath, and the base opens one connection for that address
        page.Add(new El(Tag.Div,
            new LiveRegion(OverviewHead.Region, "/overview/head", CaddyLive.OverviewPath, _head is { } view ? new OverviewHead(view, _canApply, _down) : new Deferred("/overview/head", 80, 120)),
            new LiveRegion(OverviewNumbers.Region, "/overview/tiles", CaddyLive.OverviewPath, new OverviewNumbers(_data, _today)),
            // the day at the left with the most room, what changed last at the right; on a phone one under the other
            new PanelRow(
                (3, new LiveRegion(TodayChart.Region, "/overview/requests", CaddyLive.OverviewPath, new TodayChart(_today))),
                (2, new El(Tag.Div, new RecentChanges(_data.Recent), new LiveRegion(TodayChart.Region, "/overview/hosts", CaddyLive.OverviewPath, new TodayHosts(_today))).Class("stack")))).Class("stack").Class("l"));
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

/// <summary>The tile of the requests: from memory, so a part that costs the database nothing; the live channel asks for it after every cycle of the access log that read something.</summary>
[Part("/overview/requests", "proxy.read")]
public sealed class OverviewRequestsPart(ReadTodayNumbers read) : Part
{
    private TodayNumbers _numbers = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _numbers = result.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new TodayChart(_numbers);
}

/// <summary>The busiest hosts of the day, asked for with the chart (one signal, two places).</summary>
[Part("/overview/hosts", "proxy.read")]
public sealed class OverviewHostsPart(ReadTodayNumbers read) : Part
{
    private TodayNumbers _numbers = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _numbers = result.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new TodayHosts(_numbers);
}

/// <summary>The tiles of protection, certificates and DDNS: one read of the database, asked for when a write, the protection's numbers or the minute's look say they changed.</summary>
[Part("/overview/tiles", "proxy.read")]
public sealed class OverviewTilesPart(ReadOverview read, ReadTodayNumbers today) : Part
{
    private OverviewData _data = null!;
    private TodayNumbers _today = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        _data = result.Value; _today = numbers.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new OverviewNumbers(_data, _today);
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
