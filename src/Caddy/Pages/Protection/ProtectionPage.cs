using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// Protection, the first tab: the span of the head (today or the last days, in the address), the card with the chart and its numbers, the suggestions when there are some, the blocks in force (one row each, with a search and the choice of where they came from, twenty-five to a page by cursor, several released at once)
/// and below them the addresses the limiter refuses on its own. Every rule of blocking is the stores' (nothing is decided here).
/// </summary>
[Page("/protection", "protection.read")]
[Budget(Calls = 6, Trips = 12, Kb = 200)]       // the blocks, the suggestions, the chart (90 days on the card are large), and what runs in the proxy (its gateway opens connections of its own)
public sealed class ProtectionPage(ReadBlocksPage read, ReadSuggestions suggest, ReadProtectionHead numbers, ReadProtectionChart chart, TimeProvider clock) : Page
{
    private BlocksPageData _data = null!;
    private ProtectionTop _top = ProtectionTop.None;
    private SuggestionsData _suggestions = new([], []);
    private bool _canWrite;
    private string _here = "/protection", _span = "today", _q = "", _from = "";
    private DateTimeOffset _now;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        _here = c.Here;
        _now = clock.GetUtcNow();
        _span = ProtectionSpan.Clean(c.Query(BackSpans.Param));
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _from = c.Query("from") is "manual" or "auto" or "import" ? c.Query("from")! : "";
        var result = await c.Run(read, new BlocksQuery(_span, c.Query("after"), _q, _from));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _top = await ProtectionTop.Load(c, numbers, chart, _data.Head);
        if (!_data.Continued && await c.Run(suggest, default(None)) is { Ok: true } found) _suggestions = found.Value;     // kept in memory, no trip
    }

    private static void Why(ref Html h, BlockView b)
    {
        new CutText(new Markup((ref Html w) => ProtectionWords.Why(ref w, b.Source, b.Rule, b.RuleNumbers, b.Reason))).Write(ref h);
    }

    private static void From(ref Html h, BlockView b)
    {
        new MarkedText(new Markup((ref Html w) =>
        {
            if (b.Source == "auto")
            {
                Icon.Write(ref w, "shield");
                new CutText(new T(b.Rule is not null && w.Texts.Has("pr.name." + b.Rule) ? "pr.name." + b.Rule : "pr.from.rule")).Write(ref w);
            }
            else if (b.Source == "manual") { Icon.Write(ref w, "user"); w.T("pr.from.manual"); }
            else { Icon.Write(ref w, "download"); w.T("prot.source.import"); }
        })).Write(ref h);
    }

    private void Ends(ref Html h, BlockView b)
    {
        var now = _now;
        new TwoLines(new Markup((ref Html h) =>
        {
                    if (ProtectionWords.Forever(b.ExpiresAt)) { h.Open(Tag.Span); h.T("pr.no_end"); h.Close(Tag.Span); return; }
            var left = b.ExpiresAt - now;
            h.Open(Tag.Span); if (left > TimeSpan.Zero) ProtectionWords.Span(ref h, left); else h.T("pr.ending"); h.Close(Tag.Span);
            var total = (int)Math.Max(1, (b.ExpiresAt - b.CreatedAt).TotalMinutes);
            new Meter((int)Math.Max(0, left.TotalMinutes), total) { Bare = true, MinPercent = 3, LabelKey = "pr.col.ends" }.Write(ref h);
        })).Write(ref h);
    }

    private void Net(ref Html h, BlockView b)
    {
        if (_data.Traffic.TryGetValue(b.Address, out var t)) h.Text((b.Address.Contains(':') ? "IPv6 /" : "IPv4 /") + ProtectionWords.Number(t.Prefix));
    }

    private void Refused(ref Html h, BlockView b) => h.Number(_data.Traffic.TryGetValue(b.Address, out var t) ? t.Refused : 0);

    private void Buttons(ref Html h, BlockView b)
    {
        if (!_canWrite) return;
        var release = MenuItem.Post("prot.release", "/protection/blocks/" + b.Id.ToString("D") + "/release", Ic.X, false, ("go", "1"), ("next", _here));
        // "Never block again" first, for a block the guard made itself
        MenuItem[] items = b.Source == "auto" ? [MenuItem.Link("prot.never", "/protection/blocks/" + b.Id.ToString("D") + "/never", "shield"), release] : [release];
        new Menu("table.row_menu", items).Write(ref h);
    }

    private string Address(string? after)
    {
        var parts = new List<string>(4);
        if (_span != "today") parts.Add(BackSpans.Param + "=" + _span);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        if (_from.Length > 0) parts.Add("from=" + _from);
        if (after is not null) parts.Add("after=" + after);
        return parts.Count == 0 ? "/protection" : "/protection?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Blocks, _top);
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/protection/blocks/new", "prot.new", ButtonKind.Primary) { IconName = Ic.Plus }));
        if (!_data.Continued && _suggestions.Items.Count > 0) page.Add(new SuggestionsSection(_suggestions, _canWrite).Section());
        var filtered = _q.Length > 0 || _from.Length > 0;
        var head = new FilterBar("pr.search", "/protection",
            [FilterItem.Select("from", "pr.col.from", [new Choice("", "pr.from.any"), new Choice("manual", "pr.from.manual"), new Choice("auto", "pr.from.auto"), new Choice("import", "pr.from.list")], _from)])
        {
            SearchValue = _q, SearchPlaceholderKey = "pr.search", PhoneOnAsk = true, Keep = _span == "today" ? [] : [(BackSpans.Param, _span)],
        };
        if (_data.Rows.Count == 0 && !filtered && !_data.Continued) page.Add(new EmptyRow(Ic.Shield, "prot.no_blocks"));
        else page.Add(new Table<BlockView>(_data.Rows, Columns(), "prot.no_blocks")
        {
            LabelKey = "pr.tab.blocks",
            Explorer = true,
            Key = "pr-blocks",
            OneLineRows = true,
            SideBySide = true,
            Head = head,
            Foot = _data.Next is { } next ? new Pager(Address(next)) : null,
            Actions = _canWrite ? Buttons : null,
            ShowActionsOnPhone = true,
            Selection = _canWrite ? new TableSelection<BlockView>("/protection/blocks/bulk", "id", static (ref Html h, BlockView b) => h.SetValue(Attr.Value, b.Id), new BulkAction("prot.release", "release", "x")) : null,
        });
        if (!_data.Continued && _data.Limiter.Count > 0) page.Add(new LimiterCard(_data.Limiter, _now, _canWrite));
    }

    private Column<BlockView>[] Columns() =>
    [
        new("prot.address", static (ref Html h, BlockView b) => ProtectionWords.Flagged(ref h, b.Address, b.Country)) { Width = ColumnWidth.Address },
        new("prot.reason", static (ref Html h, BlockView b) => Why(ref h, b)),
        new("pr.col.from", static (ref Html h, BlockView b) => From(ref h, b)) { Width = ColumnWidth.Mid, From = ColumnFrom.M, PhoneHide = true },
        new("pr.col.since", static (ref Html h, BlockView b) => { var at = b.CreatedAt; new Muted(new Markup((ref Html w) => w.Ago(at))).Write(ref h); }) { Width = ColumnWidth.Tight, From = ColumnFrom.Xl, PhoneHide = true },
        new("pr.col.country", static (ref Html h, BlockView b) => ProtectionWords.Land(ref h, b.Country)) { Width = ColumnWidth.Tight, From = ColumnFrom.Xl, PhoneHide = true },
        new("pr.col.net", Net) { Width = ColumnWidth.Tight, From = ColumnFrom.Xl, PhoneHide = true },
        new("pr.col.refused", Refused) { Width = ColumnWidth.Tight, From = ColumnFrom.Xl, End = true, PhoneHide = true },
        new("pr.col.ends", Ends) { Width = ColumnWidth.Tight, PhoneKeep = true },
    ];
}

/// <summary>What stands where a list has nothing: one short sentence with its sign, in the tray of a table.</summary>
internal sealed class EmptyRow(string icon, string key) : IComponent
{
    public void Write(ref Html h) => new QuietLine(icon, new T(key)) { Plate = true }.Write(ref h);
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
