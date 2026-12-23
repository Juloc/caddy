using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The overview, the start page of the app: the state in one line under the heading, under it (only when something does) the list of what needs the person, today's requests by hour beside the last changes and four cards (requests, protection, certificates, own address).
/// Everything is in the page's own answer (nothing arrives later). With script the page follows the live channel (<see cref="CaddyLive.OverviewPath"/>): a region that changed asks its own part for new markup (the same component as at load, in the person's language) and puts it in place.
/// The menu's badges are on every page, from the counts Caddy keeps in memory (<see cref="Caddy.Live.MenuCounts"/>); this page's read keeps them current too.
/// The trips of the budget: the head asks the proxy when its view is not good any more (the queries of the status, each on its own connection).
/// </summary>
[Budget(Trips = 19)]
[Page("/overview", "proxy.read")]
public sealed class OverviewPage(ReadOverview overview, ReadTodayNumbers today, ReadHead head) : Page
{
    private OverviewModel _model = null!;

    public override async ValueTask Load(PageContext c)
    {
        var data = await c.Run(overview, default(None));
        if (!data.Ok) { c.Fail(data.Error!); return; }
        var numbers = await c.Run(today, default(None));
        if (!numbers.Ok) { c.Fail(numbers.Error!); return; }
        var view = await c.Run(head, new HeadIn());
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _model = new OverviewModel(view.Value, data.Value, numbers.Value, c.Allows("proxy.apply"));
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.overview");
        OverviewLayout.Add(page, _model, CaddyLive.OverviewPath);
    }
}

/// <summary>The head's own address: the state line and the list of what needs the person.</summary>
[Budget(Trips = 19)]
[Part("/overview/head", "proxy.read")]
public sealed class OverviewHeadPart(ReadHead head, ReadOverview overview) : Part
{
    private HeadAnswer _head = null!;
    private OverviewData _data = null!;
    private bool _canApply;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var data = await c.Run(overview, default(None));
        if (!data.Ok) { c.Fail(data.Error!); return; }
        var result = await c.Run(head, new HeadIn());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _head = result.Value; _data = data.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new OverviewState(_head, _data, _canApply);
}

/// <summary>The chart of today's requests: from memory, so a part that costs the database nothing; the live channel asks for it after every cycle of the access log that read something.</summary>
[Part("/overview/chart", "proxy.read")]
public sealed class OverviewChartPart(ReadTodayNumbers read) : Part
{
    private TodayNumbers _numbers = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _numbers = result.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new RequestsChart(_numbers);
}

/// <summary>The card of the requests, from memory too.</summary>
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
    public override IComponent Define() => new RequestsCard(_numbers);
}

/// <summary>The last changes: one read of the database, asked for when a write or an apply said they changed.</summary>
[Part("/overview/recent", "proxy.read")]
public sealed class OverviewRecentPart(ReadOverview read) : Part
{
    private OverviewData _data = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new RecentChanges(_data.Recent);
}

/// <summary>The cards of protection, certificates and the own address: one read of the database.</summary>
[Part("/overview/tiles", "proxy.read")]
public sealed class OverviewTilesPart(ReadOverview read) : Part
{
    private OverviewData _data = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override string TitleKey => "nav.overview";
    public override IComponent Define() => new DataCards(_data);
}

/// <summary>"Check again": the proxy's status is thrown away and asked for anew; the person comes back to the overview.</summary>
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
