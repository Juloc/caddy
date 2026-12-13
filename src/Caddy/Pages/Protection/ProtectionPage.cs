using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// Protection, the first tab: the span of the head (today or the last days, in the address), the numbers and the chart of the refused requests (the chart arrives after the page, in a box of a fixed height), whether the proxy runs the guard at all, the addresses the
/// limiter refuses on its own, and the blocks in force, twenty-five to a page by cursor, with the choice of rows for releasing several at once. One call, one trip; every rule of blocking is the stores' (nothing is decided here).
/// </summary>
[Page("/protection", "protection.read")]
public sealed class ProtectionPage(ReadBlocksPage read, ReadSuggestions suggest, TimeProvider clock) : Page
{
    private BlocksPageData _data = null!;
    private SuggestionsData _suggestions = new([], []);
    private bool _canWrite, _all;
    private string _here = "/protection", _span = "today";
    private DateTimeOffset _now;
    private const int Brief = 5;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        _all = c.Query("all") == "1";
        _here = c.Here;
        _now = clock.GetUtcNow();
        _span = ProtectionSpan.Clean(c.Query(BackSpans.Param));
        var result = await c.Run(read, new BlocksQuery(_span, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        if (!_data.Continued && await c.Run(suggest, default(None)) is { Ok: true } found) _suggestions = found.Value;     // the section under the blocks (kept in memory, no trip)
    }

    private void Address(ref Html h, BlockView b) => ProtectionWords.Address(ref h, b.Address, b.Country);

    private static void Why(ref Html h, BlockView b) => ProtectionWords.Why(ref h, b.Source, b.Rule, b.RuleNumbers, b.Reason);

    private static void From(ref Html h, BlockView b)
    {
        h.Open(Tag.Span); h.Class("pr-from"u8);
        if (b.Source == "auto") { Icon.Write(ref h, "shield"); if (b.Rule is not null && h.Texts.Has("pr.name." + b.Rule)) h.T("pr.name." + b.Rule); else h.T("pr.from.rule"); }
        else if (b.Source == "manual") { Icon.Write(ref h, "user"); h.T("pr.from.manual"); }
        else { Icon.Write(ref h, "download"); h.T("prot.source.import"); }
        h.Close(Tag.Span);
    }

    private void Ends(ref Html h, BlockView b)
    {
        h.Open(Tag.Span); h.Class("pr-ends"u8);
        if (ProtectionWords.Forever(b.ExpiresAt)) { h.Open(Tag.Span); h.T("pr.no_end"); h.Close(Tag.Span); h.Close(Tag.Span); return; }
        var left = b.ExpiresAt - _now;
        h.Open(Tag.Span); if (left > TimeSpan.Zero) ProtectionWords.Span(ref h, left); else h.T("pr.ending"); h.Close(Tag.Span);
        var total = (int)Math.Max(1, (b.ExpiresAt - b.CreatedAt).TotalMinutes);
        new Meter((int)Math.Max(0, left.TotalMinutes), total) { Bare = true, Tone = "danger", MinPercent = 3, LabelKey = "pr.col.ends" }.Write(ref h);
        h.Close(Tag.Span);
    }

    private void Buttons(ref Html h, BlockView b)
    {
        if (!_canWrite) return;
        // "Never block again" first, and an invisible place of the same size where a row has none, so "Release" stands in one column in every row
        if (b.Source == "auto") RowAction.Link(ref h, "/protection/blocks/", b.Id, "/never", "prot.never", "shield");
        else { h.Open(Tag.Span); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8); h.Class("pr-act-gap"u8); h.Set(Attr.AriaHidden, "true"); Icon.Write(ref h, "shield"); h.Close(Tag.Span); }
        RowAction.Post(ref h, "/protection/blocks/", b.Id, "/release", "prot.release", "x", RowKind.Main, "go", "1", _here);       // the main action of a block row: it stays beside the row on a phone (an x: the block is taken away; a tick read as "done")
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Blocks);
        if (_canWrite) page.Action(new LinkButton("/protection/blocks/new", "prot.new", ButtonKind.Primary) { IconName = Ic.Plus });
        var head = _data.Head;
        if (!_data.Continued)
        {
            page.Add(ProtectionHeadView.Spans("/protection", head.Span));
            // one bar for what is wrong with the guard: a list that could not be written is said in the same bar as the state of the guard (the part reads it from the address)
            page.Add(head.FileError is not null ? new Deferred("/protection/guard?file=1", 80) : new Deferred("/protection/guard", 40));
            page.Add(ProtectionHeadView.Numbers(head));
            page.Add(new FoldCard(head.Span == "today" ? "pr.chart" : "pr.chart.days", ProtectionHeadView.Chart(head.Span)));      // closed: the chart takes no room until it is asked for
            if (_data.Limiter.Count > 0) page.Add(new LimiterCard(_data.Limiter, _now, _canWrite));
        }
        // the first page shows five rows and the way to all of them (twenty-five to a page by cursor); a page that was reached by a cursor, or asked for all, shows what it has
        var brief = !_all && !_data.Continued;
        IReadOnlyList<BlockView> rows = brief ? _data.Rows.Take(Brief).ToList() : _data.Rows;
        page.Add(new Table<BlockView>(rows, Columns(), "prot.no_blocks")
        {
            LabelKey = "pr.tab.blocks",
            Empty = new EmptyState(Ic.Shield, "prot.no_blocks", "prot.no_blocks_text"),
            Actions = _canWrite ? Buttons : null,
            Selection = _canWrite ? new TableSelection<BlockView>("/protection/blocks/bulk", "id", static (ref Html h, BlockView b) => h.SetValue(Attr.Value, b.Id), new BulkAction("prot.release", "release", "x")) : null,
        });
        if (brief && (_data.Rows.Count > Brief || _data.Next is not null)) page.Add(new El(Tag.Div, new El(Tag.A, new Say("pr.show_all", ("n", head.ActiveBlocks.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Class("btn").Class("ghost").Class("wide").Set(Attr.Href, "/protection?" + (_span == "today" ? "" : BackSpans.Param + "=" + _span + "&") + "all=1")).Class("pager"));
        else page.Add(new Pager(_data.Next is { } next ? "/protection?" + (_span == "today" ? "" : BackSpans.Param + "=" + _span + "&") + "after=" + next : null));
        if (!_data.Continued) page.Add(new SuggestionsSection(_suggestions, _canWrite).Section());
    }

    private Column<BlockView>[] Columns() =>
    [
        new("prot.address", Address),
        new("prot.reason", static (ref Html h, BlockView b) => Why(ref h, b)) { OwnLine = true },
        new("pr.col.from", static (ref Html h, BlockView b) => From(ref h, b)) { From = ColumnFrom.L, PhoneHide = true },
        new("pr.col.since", static (ref Html h, BlockView b) => { h.Open(Tag.Span); h.Class("muted"u8); h.Ago(b.CreatedAt); h.Close(Tag.Span); }) { From = ColumnFrom.Xl, PhoneHide = true },
        new("pr.col.ends", Ends),
    ];
}

/// <summary>The addresses the limiter refuses on its own now (its escalation lives in the proxy's memory and ends by itself or with a reload of the proxy), and the way to the reload.</summary>
internal sealed class LimiterCard(IReadOnlyList<LimiterBlock> items, DateTimeOffset now, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("panel"u8); h.Class("pr-limiter"u8);
        h.Open(Tag.Div); h.Class("pr-limiter-head"u8);
        h.Open(Tag.H3); h.Class("section-title"u8); h.T("pr.limiter_blocks"); h.Close(Tag.H3);
        if (canWrite) new LinkButton("/protection/reload", "prot.reload", ButtonKind.Quiet) { IconName = Ic.Refresh }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("pr-note"u8); h.T("pr.limiter_blocks_note"); h.Close(Tag.P);
        h.Open(Tag.Ul); h.Class("pr-limiter-list"u8);
        foreach (var l in items)
        {
            h.Open(Tag.Li);
            ProtectionWords.Address(ref h, l.Address, l.Country);
            h.Open(Tag.Span); h.Class("muted"u8); h.T("pr.ends_in"); h.Text(" "); ProtectionWords.Span(ref h, l.Until - now); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }
}
