using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the guard refused, newest first: the time, the address (with its country), what it was and the host that was asked. Ten to a page by cursor; the events are kept 90 days. One call, one trip.</summary>
[Page("/protection/events", "protection.read")]
public sealed class ProtectionEventsPage(ReadEventsPage read) : Page
{
    private EventsPageData _data = new([], null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new PageIn(ReadEventsPage.PerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    private static void Kind(ref Html h, EventRow e) => h.T(e.Kind == "rate_limit" ? "pr.ev.rate" : e.Kind is "blocked" or "list_block" ? "pr.ev.blocked" : "prot.event.other");

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Events);
        page.Add(new Table<EventRow>(_data.Rows, [
            // two lines on a phone: the title (when and what), then the address and the host (the table puts the dot between the cells of the second line)
            new("pr.col.time", static (ref Html h, EventRow e) => { h.Open(Tag.Span); h.Class("pr-time"u8); h.At(e.At); h.Close(Tag.Span); h.Text(" · "); Kind(ref h, e); }),
            new("prot.address", static (ref Html h, EventRow e) => ProtectionWords.Address(ref h, e.Address, e.Country)),
            new("pr.col.request", static (ref Html h, EventRow e) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(e.Host ?? ""); h.Close(Tag.Span); }),
        ], "pr.ev.none")
        {
            LabelKey = "pr.tab.events",
            Empty = new EmptyState("activity", "pr.ev.none", "pr.ev.none_text"),
        });
        page.Add(new Pager(_data.Next is { } next ? "/protection/events?after=" + next : null));
    }
}
