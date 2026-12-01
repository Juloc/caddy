using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The history of applies as a timeline (0.x: the second tab of the routes): a card for every revision with what it changed in words, how it ended, who made it, a link to its page and, for an earlier applied state, "back to this one". Twenty to a page by cursor,
/// newest first; the revision that runs now says so.
/// </summary>
[Page("/routes/history", "proxy.read")]
public sealed class RoutesHistoryPage(ReadHistory read) : Page
{
    private HistoryList _history = new(new Page<Revision>([], null), null);
    private bool _canApply;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var result = await c.Run(read, new PageIn(ReadHistory.PerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _history = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.routes");
        page.Add(new Tabs("rt.tabs", new NavLink("/routes", "nav.routes"), new NavLink("/routes/history", "rt.history", true)));
        if (_history.Revisions.Items.Count == 0) { page.Add(new EmptyState(Ic.Clock, "routes_history.empty")); return; }
        page.Add(new RevisionHistory("rt.history", _history.Revisions.Items, _history.LiveId, _canApply));
        page.Add(new Pager(_history.Revisions.Next is { } next ? "/routes/history?after=" + next : null));
    }
}

/// <summary>
/// The revisions as the base's <see cref="Timeline"/>: a title that links to the revision's page, "back to this one" as a link button, and the changes in words and the reason of a failure in the part that folds open (open for a
/// revision that did not end well). The entries are made when the component is written: the title (a count of changes is <c>Words.Count</c>) and the line under it are pieces of words the base writes in the reader's language; the moment is the entry's own (<c>At</c>).
/// </summary>
internal sealed class RevisionHistory(string labelKey, IReadOnlyList<Revision> revisions, Guid? liveId, bool canApply) : IComponent
{
    public void Write(ref Html h)
    {
        var texts = h.Texts;
        var entries = new TimelineEntry[revisions.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var r = revisions[i];
            var live = r.Id == liveId;
            Words[] meta = live
                ? [Words.Data(RevisionWords.Actor(texts, r.ActorName)), Words.Key("rev.state." + r.State), Words.Key("rt.live_now")]
                : [Words.Data(RevisionWords.Actor(texts, r.ActorName)), Words.Key("rev.state." + r.State)];
            var hasDetail = r.Changes is { Count: > 0 } || (r.State != "applied" && (r.ErrorCode is not null || r.ErrorDetail is not null));
            var state = r.State switch { "applied" or "applying" => "ok", "rolled_back" => "warn", _ => "danger" };
            var entry = new TimelineEntry(null, state, null) { TitleParts = [Title(texts, r)], MetaParts = meta };
            entries[i] = entry with
            {
                At = r.CreatedAt,
                Href = "/apply/" + r.Id.ToString("D"),
                Actions = canApply && r.State == "applied" && r.Kind != "adopt" && !live ? [new TimelineAction("/apply/back/" + r.Id.ToString("D"), "history.back", Ic.Refresh)] : null,
                Detail = hasDetail ? new RevisionDetail(r) : null,
                DetailOpen = r.State != "applied",
            };
        }
        new Timeline(labelKey, entries).Write(ref h);
    }

    /// <summary>The title of a revision: its reason, else the one host it changed, else "n changes", else what kind it is.</summary>
    private static Words Title(TextSet texts, Revision r)
    {
        if (r.Reason.Length > 0 && RevisionWords.Reason(texts, r.Reason) is { Length: > 0 } reason) return Words.Data(reason);
        if (r.Changes is { Count: 1 } one) return Words.Data(one[0].Subject);
        if (r.Changes is { Count: > 1 } many) return Words.Count("rt.changes_n", many.Count);
        return texts.Has("rev.kind." + r.Kind) ? Words.Key("rev.kind." + r.Kind) : Words.Data(r.Kind);
    }
}

/// <summary>What a revision's card folds: the first changes in words with their before and after, a count of the rest and the reason of a failure.</summary>
internal sealed class RevisionDetail(Revision r) : IComponent
{
    /// <summary>The changes a card of the timeline lists; the rest is a count, and the revision's own page has them.</summary>
    private const int MaxChanges = 5;

    public void Write(ref Html h)
    {
        h.Use("p/RoutesHistoryPage.css");
        h.Open(Tag.Div); h.Class("rt-rev"u8);
        if (r.Changes is { Count: > 0 } changes)
        {
            h.Open(Tag.Ul); h.Class("rt-changes"u8);
            var shown = 0;
            foreach (var c in changes)
            {
                if (shown++ == MaxChanges) break;          // the page of the revision has the rest: a card of the timeline stays a card
                h.Open(Tag.Li); h.Open(Tag.Span); ChangeWords.Write(ref h, c); h.Close(Tag.Span);
                if (c.Before is not null || c.After is not null)
                {
                    h.Open(Tag.Span); h.Class("rt-ba"u8); h.Class("mono"u8);
                    if (c.Before is not null) h.Text(c.Before);
                    if (c.Before is not null && c.After is not null) h.Text(" → ");
                    if (c.After is not null) h.Text(c.After);
                    h.Close(Tag.Span);
                }
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            if (changes.Count > MaxChanges) { h.Open(Tag.P); h.Class("muted"u8); h.Plural("apply.more_changes", changes.Count - MaxChanges); h.Close(Tag.P); }
        }
        if (r.State != "applied" && (r.ErrorCode is not null || r.ErrorDetail is not null))
        {
            h.Open(Tag.P); h.Class("rt-reason"u8);
            if (r.ErrorCode is null || !h.TryT("err." + r.ErrorCode)) { if (r.ErrorCode is not null) h.Text(r.ErrorCode); }
            if (r.ErrorDetail is { Length: > 0 } detail) { h.Text(": "); h.Text(detail); }
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}
