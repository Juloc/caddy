using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the guard refused, newest first: the time, the address (with its country), what it was and the host that was asked. Twenty-five to a page by cursor; the events are kept 90 days. One call, one trip.</summary>
[Page("/protection/events", "protection.read")]
public sealed class ProtectionEventsPage(ReadEventsPage read, ReadBlocksPage numbers, ReadProtectionChart chart) : Page
{
    private ProtectionTop _top = ProtectionTop.None;
    private EventsPageData _data = new([], null);
    private string _q = "";

    public override async ValueTask Load(PageContext c)
    {
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        var result = await c.Run(read, new EventsQuery(c.Query("after"), _q));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _top = await ProtectionTop.Load(c, numbers, chart);
    }

    private static void Kind(ref Html h, EventRow e) => h.T(e.Kind == "rate_limit" ? "pr.ev.rate" : e.Kind is "blocked" or "list_block" ? "pr.ev.blocked" : "prot.event.other");

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Events, _top);
        page.Add(new Table<EventRow>(_data.Rows, [
            // who, what for, which host and when, each a column of its own; on a phone the address is the title and the rest stands under it
            new("prot.address", static (ref Html h, EventRow e) => ProtectionWords.Address(ref h, e.Address, e.Country)) { Wrap = true, KeepWide = true },
            new("prot.reason", static (ref Html h, EventRow e) => Kind(ref h, e)) { Width = ColumnWidth.Medium },
            new("pr.col.host", static (ref Html h, EventRow e) => new AddressText(e.Host ?? "").Write(ref h)) { OwnLine = true, Wrap = true },
            new("pr.col.time", static (ref Html h, EventRow e) => h.At(e.At)) { Width = ColumnWidth.Medium },
        ], "pr.ev.none")
        {
            LabelKey = "pr.tab.events",
            Explorer = true,
            Key = "events",
            Head = new FilterBar("pr.search", "/protection/events", []) { SearchValue = _q, SearchPlaceholderKey = "pr.search_events" },
            Empty = new EmptyState("activity", "pr.ev.none", "pr.ev.none_text"),
        });
        page.Add(new Pager(_data.Next is { } next ? "/protection/events?" + (_q.Length > 0 ? "q=" + Uri.EscapeDataString(_q) + "&" : "") + "after=" + next : null));
    }
}
