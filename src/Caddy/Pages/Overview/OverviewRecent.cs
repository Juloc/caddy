using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>"Recently changed": the newest applies as raised rows (what, when and by whom, the kind of change as a tag); a row leads to the page of that revision, the button to the whole history.</summary>
internal sealed class RecentChanges(IReadOnlyList<Revision> revisions) : IComponent
{
    /// <summary>As many as fit beside the chart.</summary>
    public const int Shown = 5;

    public void Write(ref Html h)
    {
        var texts = h.Texts;
        new RowWell("ov.recent", [.. revisions.Take(Shown).Select(r => Row(texts, r))])
        {
            OnPhone = 4,
            Foot = new LinkButton("/routes/history", "ov.recent.all", ButtonKind.Tonal) { IconName = Ic.Clock },
            Empty = new EmptyState(Ic.Clock, "ov.recent.none") { Compact = true },
        }.Write(ref h);
    }

    private static ListRow Row(TextSet texts, Revision r)
    {
        var one = r.Changes is { Count: 1 } list ? list[0] : null;
        var icon = r.Kind == "shield" ? Ic.Shield : r.Kind == "gateways" ? Ic.Refresh : r.Changes is { Count: > 0 } c ? c[0].Code.Split('.')[0] switch { "domain" => Ic.Globe, "provider" => Ic.Key, _ => Ic.Link } : Ic.Check;
        var name = r.Kind == "shield" ? null : one?.Subject ?? RevisionWords.Title(texts, r);
        return new(new Lead(icon), name is null ? new T("ov.recent.lists") : new El(Tag.Span, new Text(name)).Set(Attr.Title, name),
            new Piece((ref Html h) => { h.Ago(r.CreatedAt); h.Text(" · "); h.Text(RevisionWords.Actor(h.Texts, r.ActorName)); }),
            new Piece((ref Html h) => Kind(ref h, r))) { Href = "/apply/" + r.Id.ToString("D") };
    }

    private static void Kind(ref Html h, Revision r)
    {
        if (r.State != "applied") { StateTag.Write(ref h, r.State == "applying" ? "waiting" : "warn", "rev.state." + r.State); return; }
        var codes = r.Changes?.Select(static c => c.Code.Split('.')[^1]).Distinct().ToList() ?? [];
        var (kind, key, icon) = r.Kind is "shield" or "gateways" ? ("info", "ov.kind.renewed", Ic.Refresh)
            : codes is ["added"] ? ("ok", "ov.kind.added", Ic.Plus)
            : codes is ["removed"] ? ("danger", "ov.kind.removed", Ic.Trash)
            : codes is ["enabled"] ? ("ok", "ov.kind.enabled", Ic.Check)
            : codes is ["disabled"] ? ("no", "ov.kind.disabled", Ic.Pause)
            : ("wait", "ov.kind.changed", Ic.Edit);
        Badge.Write(ref h, key, kind, icon);
    }
}
