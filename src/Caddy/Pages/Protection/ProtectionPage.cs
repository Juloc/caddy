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
    private string _here = "/protection", _span = "today", _q = "";
    private DateTimeOffset _now;
    private const int Brief = 5;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        _all = c.Query("all") == "1";
        _here = c.Here;
        _now = clock.GetUtcNow();
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _span = ProtectionSpan.Clean(c.Query(BackSpans.Param));
        var result = await c.Run(read, new BlocksQuery(_span, c.Query("after"), _q));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        if (!_data.Continued && await c.Run(suggest, default(None)) is { Ok: true } found) _suggestions = found.Value;     // the section under the blocks (kept in memory, no trip)
    }

    private void Address(ref Html h, BlockView b) => ProtectionWords.Address(ref h, b.Address, b.Country);

    private static void Why(ref Html h, BlockView b) => ProtectionWords.Why(ref h, b.Source, b.Rule, b.RuleNumbers, b.Reason);

    private static void From(ref Html h, BlockView b)
    {
        h.Open(Tag.Span); h.Class("line"u8);
        if (b.Source == "auto") { Icon.Write(ref h, "shield"); if (b.Rule is not null && h.Texts.Has("pr.name." + b.Rule)) h.T("pr.name." + b.Rule); else h.T("pr.from.rule"); }
        else if (b.Source == "manual") { Icon.Write(ref h, "user"); h.T("pr.from.manual"); }
        else { Icon.Write(ref h, "download"); h.T("prot.source.import"); }
        h.Close(Tag.Span);
    }

    private void Ends(ref Html h, BlockView b)
    {
        h.Open(Tag.Span); h.Class("stack"u8); h.Class("s"u8);
        if (ProtectionWords.Forever(b.ExpiresAt)) { h.Open(Tag.Span); h.T("pr.no_end"); h.Close(Tag.Span); h.Close(Tag.Span); return; }
        var left = b.ExpiresAt - _now;
        h.Open(Tag.Span); if (left > TimeSpan.Zero) ProtectionWords.Span(ref h, left); else h.T("pr.ending"); h.Close(Tag.Span);
        var total = (int)Math.Max(1, (b.ExpiresAt - b.CreatedAt).TotalMinutes);
        new Meter((int)Math.Max(0, left.TotalMinutes), total) { Bare = true, MinPercent = 3, LabelKey = "pr.col.ends" }.Write(ref h);
        h.Close(Tag.Span);
    }

    private void Buttons(ref Html h, BlockView b)
    {
        if (!_canWrite) return;
        // the same "⋯" as in the rows of the routes; "Never block again" is there for a block the guard made itself
        var row = "/protection/blocks/" + b.Id.ToString("D");
        var release = MenuItem.Post("prot.release", row + "/release", Ic.X, false, ("go", "1"), ("next", _here));
        (b.Source == "auto" ? new Menu("table.row_menu", release, MenuItem.Link("prot.never", row + "/never", "shield")) : new Menu("table.row_menu", release)).Write(ref h);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Blocks);
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/protection/blocks/new", "prot.new", ButtonKind.Primary) { IconName = Ic.Plus }));
        var head = _data.Head;
        if (!_data.Continued)
        {
            // what is wrong with the guard stands beside the spans, so nothing moves when it has nothing to say (the usual case); a list that could not be written is said in the same bar (the part reads it from the address)
            page.Add(new El(Tag.Div, ProtectionHeadView.Spans("/protection", head.Span), new Deferred(head.FileError is not null ? "/protection/guard?file=1" : "/protection/guard", 40)).Class("cluster"));
            page.Add(ProtectionHeadView.Numbers(head));
            page.Add(ProtectionHeadView.Chart(head.Span));
            if (_data.Limiter.Count > 0) page.Add(new LimiterCard(_data.Limiter, _now, _canWrite));
        }
        // the first page shows five rows and the way to all of them (twenty-five to a page by cursor); a page that was reached by a cursor, or asked for all, shows what it has
        var brief = !_all && !_data.Continued && _q.Length == 0;
        IReadOnlyList<BlockView> rows = brief ? _data.Rows.Take(Brief).ToList() : _data.Rows;
        page.Add(new Table<BlockView>(rows, Columns(), "prot.no_blocks")
        {
            LabelKey = "pr.tab.blocks",
            Explorer = true,
            Key = "blocks",
            Head = new FilterBar("pr.search", "/protection", []) { SearchValue = _q, SearchPlaceholderKey = "pr.search", Keep = _span == "today" ? [] : [(BackSpans.Param, _span)] },
            Empty = new EmptyState(Ic.Shield, "prot.no_blocks", "prot.no_blocks_text"),
            Actions = _canWrite ? Buttons : null,
            Selection = _canWrite ? new TableSelection<BlockView>("/protection/blocks/bulk", "id", static (ref Html h, BlockView b) => h.SetValue(Attr.Value, b.Id), new BulkAction("prot.release", "release", "x")) : null,
        });
        if (brief && (_data.Rows.Count > Brief || _data.Next is not null)) page.Add(new El(Tag.Div, new LinkButton("/protection?" + (_span == "today" ? "" : BackSpans.Param + "=" + _span + "&") + "all=1", "pr.show_all", ButtonKind.Quiet) { Words = [("n", head.ActiveBlocks.ToString(System.Globalization.CultureInfo.InvariantCulture))] }).Class("cluster").Class("center"));
        else page.Add(new Pager(_data.Next is { } next ? "/protection?" + (_span == "today" ? "" : BackSpans.Param + "=" + _span + "&") + (_q.Length > 0 ? "q=" + Uri.EscapeDataString(_q) + "&" : "") + "after=" + next : null));
        if (!_data.Continued && _suggestions.Items.Count > 0) page.Add(new SuggestionsSection(_suggestions, _canWrite).Section());
    }

    private Column<BlockView>[] Columns() =>
    [
        new("prot.address", Address) { Wrap = true, KeepWide = true },
        new("prot.reason", static (ref Html h, BlockView b) => Why(ref h, b)) { OwnLine = true, Wrap = true },
        new("pr.col.from", static (ref Html h, BlockView b) => From(ref h, b)) { From = ColumnFrom.L, PhoneHide = true, Width = ColumnWidth.Medium },
        new("pr.col.since", static (ref Html h, BlockView b) => { var at = b.CreatedAt; new Muted(new Markup((ref Html w) => w.Ago(at))).Write(ref h); }) { From = ColumnFrom.Xl, PhoneHide = true },
        new("pr.col.ends", Ends) { Width = ColumnWidth.Narrow },
    ];
}

/// <summary>The addresses the limiter refuses on its own now (its escalation lives in the proxy's memory and ends by itself or with a reload of the proxy), and the way to the reload.</summary>
internal sealed class LimiterCard(IReadOnlyList<LimiterBlock> items, DateTimeOffset now, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<IComponent>();
        foreach (var l in items)
        {
            var address = l.Address; var country = l.Country; var until = l.Until;
            rows.Add(new Base.Ui.ListRow(null, new Markup((ref Html w) => ProtectionWords.Address(ref w, address, country)), null,
                new Muted(new Markup((ref Html w) => { w.T("pr.ends_in"); w.Text(" "); ProtectionWords.Span(ref w, until - now); }))));
        }
        new Card("pr.limiter_blocks", new Muted("pr.limiter_blocks_note"), new RowList(rows))
        {
            Action = canWrite ? new LinkButton("/protection/reload", "prot.reload", ButtonKind.Quiet) { IconName = Ic.Refresh } : null,
        }.Write(ref h);
    }
}
