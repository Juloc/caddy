using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// What only the proxy can say about an apply, after the page: whether it answers, whether it runs nothing, whether it runs something other than the last apply left (then the person must accept the difference before the apply goes over it), and the
/// technical change folded. The proxy answers as slowly as it does and the page does not wait for it (PERF-01); without script its place is a plain link to this address (PAGE-01), and a refused apply shows the difference by itself.
/// </summary>
// Budget (PERF-02): base 2 counts every connection of a request; the part reads the plan on the request's one batch, and the shield's build reads a list's networks and the country file's digest on its own connections when its cache does not hold them (a stopgap of the stores, docs/migration-1.0.md), and the settings read the owner's own addresses (the home network, ARCHITECTURE 13): 9 trips measured by the walkthrough.
[Budget(Trips = 9)]
[Part("/apply/live", "proxy.apply")]
public sealed class ApplyLivePart(ReadApplyLive read) : Part
{
    private ApplyLive _live = new(true, false, false, []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new PlanIn(c.QueryGuid("back")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _live = result.Value;
    }

    public override string TitleKey => "apply.title";

    public override IComponent Define() => new View(_live);

    /// <summary>The lines of the technical change a page shows: the rest of a very large change (an import) is a count; the revision keeps the whole document.</summary>
    private const int MaxLines = 400;

    private sealed class View(ApplyLive live) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/ApplyPage.css");
            h.Open(Tag.Div); h.Class("stack"u8);
            if (!live.LiveReadable) new Notice("danger", new T("apply.unreachable")).Write(ref h);
            if (live.LiveEmpty) new Notice("warn", new T("apply.empty")).Write(ref h);
            if (live.Drift)
            {
                // the box belongs to the form of the page (it stands outside it, in this part): the apply goes over a difference only when it is ticked
                new Notice("warn", new T("apply.drift")).Write(ref h);
                h.Open(Tag.Label); h.Class("check"u8);
                h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "acceptDrift"); h.Set(Attr.Value, "1"); h.Set(Attr.FormId, "apply-form");
                h.Open(Tag.Span); h.T("apply.drift_accept"); h.Close(Tag.Span);
                h.Close(Tag.Label);
            }
            var lines = 0;
            foreach (var l in live.Diff) if (l.Op != DiffOp.Same) lines++;
            if (lines == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("apply.no_json"); h.Close(Tag.P); }
            else
            {
                // the base's folding card (its chevron and its touch target) holds the technical change
                var title = System.Text.Encoding.UTF8.GetString(h.Texts.Get("apply.json")).Replace("{n}", lines.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                new FoldCard("apply.json", new Technical(live.Diff)) { TitleText = title }.Write(ref h);
            }
            h.Close(Tag.Div);
        }
    }

    /// <summary>The lines of the technical change, as the diff of the live configuration and the built one.</summary>
    private sealed class Technical(IReadOnlyList<DiffLine> diff) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Pre); h.Class("diff"u8); h.Set(Attr.Tabindex, "0");
            var written = 0;
            foreach (var l in diff)
            {
                if (written++ == MaxLines) break;
                h.Open(Tag.Span); h.Class("diff-line"u8); h.Class(l.Op == DiffOp.Added ? "added" : l.Op == DiffOp.Removed ? "removed" : "same");
                h.Text(l.Op == DiffOp.Added ? "+ " : l.Op == DiffOp.Removed ? "- " : "  "); h.Text(l.Text); h.Text("\n");
                h.Close(Tag.Span);
            }
            h.Close(Tag.Pre);
            if (diff.Count > MaxLines) { h.Open(Tag.P); h.Class("muted"u8); h.T("apply.json_more", ("n", diff.Count - MaxLines)); h.Close(Tag.P); }
        }
    }
}
