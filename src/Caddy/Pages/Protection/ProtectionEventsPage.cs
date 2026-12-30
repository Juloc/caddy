using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the guard refused, newest first: the address (with its flag), what it was, the host that was asked and the time. A search and the choice of kind, ten to a page by cursor; the events are kept 90 days.</summary>
[Page("/protection/events", "protection.read")]
[Budget(Calls = 5, Trips = 12)]       // the events, the numbers and the chart of the card, and what runs in the proxy
public sealed class ProtectionEventsPage(ReadEventsList read, ReadProtectionHead numbers, ReadProtectionChart chart) : Page
{
    private EventsPageData _data = new([], null);
    private ProtectionTop _top = ProtectionTop.None;
    private bool _canWrite;
    private string _q = "", _kind = "", _span = "today";
    private bool _continued;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        _span = Caddy.Services.ProtectionSpan.Clean(c.Query(BackSpans.Param));
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _kind = c.Query("kind") is "rate" or "blocked" ? c.Query("kind")! : "";
        _continued = c.Query("after") is not null;
        var result = await c.Run(read, new EventsListIn(c.Query("after"), _q, _kind));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _top = await ProtectionTop.Load(c, numbers, chart);
    }

    private static void Kind(ref Html h, EventRow e)
    {
        new MarkedText(new Markup((ref Html w) =>
        {
            Icon.Write(ref w, e.Kind == "rate_limit" ? "bolt" : "x-circle");
            new CutText(new T(e.Kind == "rate_limit" ? "pr.ev.rate" : e.Kind is "blocked" or "list_block" ? "pr.ev.blocked" : "prot.event.other")).Write(ref w);
        })).Write(ref h);
    }

    private static void Host(ref Html h, EventRow e)
    {
        new CutText(new MonoText(e.Host ?? "")) { Title = e.Host ?? "" }.Write(ref h);
    }

    private void Buttons(ref Html h, EventRow e)
    {
        if (!_canWrite || e.Address is null) return;
        new Menu("table.row_menu", MenuItem.Link("prot.block", "/protection/blocks/new?address=" + Uri.EscapeDataString(e.Address), Ic.Shield)).Write(ref h);
    }

    private string Address(string after)
    {
        var parts = new List<string>(4);
        if (_span != "today") parts.Add(BackSpans.Param + "=" + _span);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        if (_kind.Length > 0) parts.Add("kind=" + _kind);
        parts.Add("after=" + after);
        return "/protection/events?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Events, _top);
        var filtered = _q.Length > 0 || _kind.Length > 0;
        if (_data.Rows.Count == 0 && !filtered && !_continued) { page.Add(new EmptyRow("activity", "pr.ev.none")); return; }
        page.Add(new Table<EventRow>(_data.Rows, [
            new("prot.address", static (ref Html h, EventRow e) => ProtectionWords.Flagged(ref h, e.Address, e.Country)) { Width = ColumnWidth.Address },
            new("prot.reason", static (ref Html h, EventRow e) => Kind(ref h, e)) { Width = ColumnWidth.Medium },
            new("pr.col.request", static (ref Html h, EventRow e) => Host(ref h, e)) { PhoneHide = true },
            new("pr.col.country", static (ref Html h, EventRow e) => ProtectionWords.Land(ref h, e.Country)) { Width = ColumnWidth.Medium, From = ColumnFrom.Xl, PhoneHide = true },
            new("pr.col.time", static (ref Html h, EventRow e) => h.At(e.At)) { Width = ColumnWidth.Medium, PhoneKeep = true },
        ], "pr.ev.none")
        {
            LabelKey = "pr.tab.events",
            Explorer = true,
            Key = "pr-events",
            OneLineRows = true,
            SideBySide = true,
            Head = new FilterBar("pr.search_events", "/protection/events",
                [FilterItem.Select("kind", "prot.reason", [new Choice("", "pr.ev.any"), new Choice("rate", "pr.ev.rate"), new Choice("blocked", "pr.ev.blocked")], _kind)])
            {
                SearchValue = _q, SearchPlaceholderKey = "pr.search_events", PhoneOnAsk = true, Keep = _span == "today" ? [] : [(BackSpans.Param, _span)],
            },
            Foot = _data.Next is { } next ? new Pager(Address(next)) : null,
            Actions = _canWrite ? Buttons : null,
            ShowActionsOnPhone = true,
        });
    }
}
