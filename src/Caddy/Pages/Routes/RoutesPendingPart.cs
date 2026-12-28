using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The line above the list of routes that says whether anything waits for an apply, and leads to the preview: it compares everything that is saved with the live revision, which a list must not do in its own request (PERF-01), so it arrives after the page
/// in a box of a fixed height (SHELL-02). Without script its place is a plain link to this address.
/// </summary>
[Part("/routes/pending", "proxy.read")]
public sealed class RoutesPendingPart(CountPending count) : Part
{
    /// <summary>The place of the bar on a page (a box of a fixed height that the part replaces); .</summary>
    public static Deferred Bar() => new("/routes/pending", 40);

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
            var text = new Piece((ref Html w) => { if (count > 0) w.Plural("apply.pending", count); else w.T("apply.nothing_waits"); });
            // something waits: a notice with its step at the right; nothing waits: one quiet line, no notice (G3)
            if (count > 0 && canApply) Notice.Warn(new El(Tag.Div, new El(Tag.Div, text).Class("grow"), new LinkButton("/apply", "apply.review", ButtonKind.Primary)).Class("line")).Write(ref h);
            else if (count > 0) Notice.Warn(text).Write(ref h);
            else new QuietLine(Ic.CheckCircle, text).Write(ref h);
        }
    }
}
