using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The line above the list of routes that says whether anything waits for an apply, and leads to the preview: it compares everything that is saved with the live revision, which a list must not do in its own request (PERF-01), so it arrives after the page
/// in a box of a fixed height (SHELL-02). Without script its place is a plain link to this address.
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the pending changes are counted over the stores of the routes and the saved state.
[Budget(Trips = 7)]
[Part("/routes/pending", "proxy.read")]
public sealed class RoutesPendingPart(CountPending count) : Part
{
    /// <summary>The place of the bar on a page (a box of a fixed height that the part replaces); the page links the bar's stylesheet, for the part brings none with it.</summary>
    public static Deferred Bar() => new("/routes/pending", 40) { Uses = ["p/RoutesPending.css"] };

    private int _count;
    private bool _canApply;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var result = await c.Run(count, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _count = result.Value.Count;
    }

    public override string TitleKey => "nav.routes";

    public override IComponent Define() => new Line(_count, _canApply);

    private sealed class Line(int count, bool canApply) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/RoutesPending.css");
            h.Open(Tag.Div); h.Class("rt-pending"u8); if (count > 0) h.Class("wait"u8);
            Icon.Write(ref h, count > 0 ? Ic.Refresh : Ic.CheckCircle);
            h.Open(Tag.Span); h.Class("grow"u8);
            if (count > 0) h.Plural("apply.pending", count); else h.T("apply.nothing_waits");
            h.Close(Tag.Span);
            if (count > 0 && canApply) new LinkButton("/apply", "apply.review", ButtonKind.Primary).Write(ref h);
            h.Close(Tag.Div);
        }
    }
}
