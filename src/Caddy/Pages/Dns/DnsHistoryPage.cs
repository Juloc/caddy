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
/// The entries are made when the component is written: the line under a title is plain words, made from texts (<see cref="TimelineWords"/>); the moment is the entry's own (<c>At</c>).
/// </summary>
internal sealed class ChangeTimeline(Guid domain, IReadOnlyList<DnsChangeRow> rows, bool canWrite, DateTimeOffset now) : IComponent
{
    public static bool Undoable(DnsChangeRow c, DateTimeOffset now) =>
        c.Result is not ("failed" or "sending" or "refused") && c.UndoneBy is null && c.Kind is not ("test" or "ddns") && now - c.At < DnsRows.GoneFor;

    public void Write(ref Html h)
    {
        var texts = h.Texts;
        var entries = new TimelineEntry[rows.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var c = rows[i];
            var meta = c.Actor + " · " + TimelineWords.Say(texts, "records.kind." + c.Kind) + (c.Result != "applied" ? " · " + TimelineWords.Say(texts, "dn.result." + c.Result) : "");
            var state = c.Result is "applied" ? "ok" : c.Result is "partial" or "unknown" ? "warn" : "danger";
            // one change is a text key with its values; several are joined into one line of words (an entry's title is one key)
            var entry = c.Changes.Count == 1 ? new TimelineEntry(null, state, null, Meta: meta) { TitleKey = c.Changes[0].Code, TitleValues = Values(c, c.Changes[0]) }
                : new TimelineEntry(null, state, c.Changes.Count == 0 ? "—" : string.Join(" · ", c.Changes.Select(x => TimelineWords.Say(texts, x.Code, Values(c, x)))), Meta: meta);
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
