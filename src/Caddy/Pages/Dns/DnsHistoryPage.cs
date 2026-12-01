using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The history of the DNS changes of a domain as a timeline: what was written, deleted or made again by an undo, by a job or by a test, who did it, how it ended, and, for a change from the last 24 hours that can be undone, "Undo". Forty entries to a page by cursor, newest first.
/// </summary>
[Page("/domains/{id:guid}/dns/history", "dns.read")]
public sealed class DnsHistoryPage(ReadDnsChanges read, TimeProvider clock) : Page
{
    private DnsHistory _history = null!;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("dns.write");
        var result = await c.Run(read, new DomainPageIn(c.RouteGuid("id") ?? Guid.Empty, 40, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _history = result.Value;
    }

    public override void Define(PageBody page)
    {
        var d = _history.Head.Domain;
        page.TitleOf(d.Name).Sub("dn.history").Back(DnsText.Tab(d.Id));
        if (_history.Changes.Items.Count == 0) page.Add(new EmptyState(Ic.Clock, "records.history.empty"));
        else page.Add(new ChangeTimeline(d.Id, _history.Changes.Items, _canWrite, clock.GetUtcNow()));
        page.Add(new Pager(_history.Changes.Next is { } next ? $"/domains/{d.Id}/dns/history?after={next}" : null));
    }
}

/// <summary>
/// The timeline of changes as the base's <see cref="Timeline"/>: a heading per day, a card per change with its words, its time, who and how it ended, "Undo" as a link button for a change that can be undone, and "Undone" for one that was.
/// The entries are made when the component is written: the title and the line under it are pieces of words the base writes in the reader's language (<c>TitleParts</c>, <c>MetaParts</c>); the moment is the entry's own (<c>At</c>).
/// </summary>
internal sealed class ChangeTimeline(Guid domain, IReadOnlyList<DnsChangeRow> rows, bool canWrite, DateTimeOffset now) : IComponent
{
    public static bool Undoable(DnsChangeRow c, DateTimeOffset now) =>
        c.Result is not ("failed" or "sending" or "refused") && c.UndoneBy is null && c.Kind is not ("test" or "ddns") && now - c.At < DnsRows.GoneFor;

    public void Write(ref Html h)
    {
        var entries = new TimelineEntry[rows.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var c = rows[i];
            Words[] meta = c.Result != "applied"
                ? [Words.Data(c.Actor), Words.Key("records.kind." + c.Kind), Words.Key("dn.result." + c.Result)]
                : [Words.Data(c.Actor), Words.Key("records.kind." + c.Kind)];
            var state = c.Result is "applied" ? "ok" : c.Result is "partial" or "unknown" ? "warn" : "danger";
            // one change or several: the base joins the pieces of the title with " · " in the reader's language
            var title = new Words[Math.Max(c.Changes.Count, 1)];
            if (c.Changes.Count == 0) title[0] = Words.Data("—");
            for (var k = 0; k < c.Changes.Count; k++) title[k] = Words.Key(c.Changes[k].Code, Values(c, c.Changes[k]));
            var entry = new TimelineEntry(null, state, null) { TitleParts = title, MetaParts = meta };
            entries[i] = entry with
            {
                At = c.At,
                BodyKey = c.UndoneBy is not null ? "records.undone" : null,
                Actions = c.UndoneBy is null && canWrite && Undoable(c, now) ? [new TimelineAction($"/domains/{domain}/dns/undo/{c.Id}", "dn.undo")] : null,
            };
        }
        new Timeline("dn.history", entries).Write(ref h);
    }

    private static (string Name, string Value)[] Values(DnsChangeRow c, DnsChange x) =>
        [("name", DnsRules.FullName(c.DomainName, x.Name)), ("type", x.Type), ("before", x.Before ?? ""), ("after", x.After ?? "")];
}
