using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>"Recently changed": the newest applies as raised rows (what, by whom, the kind of change, when); a row leads to the page of that revision, and a button to the whole history.</summary>
internal sealed class RecentChanges(IReadOnlyList<Revision> revisions) : IComponent
{
    private static readonly Column<Revision>[] Columns =
    [
        new("ov.recent.what", static (ref Html h, Revision r) => What(ref h, r)) { KeepWide = true, Link = static (ref Html h, Revision r) => h.SetUrl(Attr.Href, "/apply/", r.Id, "") },
        new("ov.recent.kind", static (ref Html h, Revision r) => Kind(ref h, r)) { Width = ColumnWidth.Narrow, State = true },
        new("ov.recent.when", static (ref Html h, Revision r) => h.Ago(r.CreatedAt)) { Width = ColumnWidth.Narrow, End = true },
    ];

    /// <summary>As many as fit beside the chart.</summary>
    public const int Shown = 7;

    public void Write(ref Html h) =>
        new Card("ov.recent",
            new Table<Revision>([.. revisions.Take(Shown)], Columns, "ov.recent.none") { Explorer = true, LabelKey = "ov.recent", Empty = new EmptyState(Ic.Clock, "ov.recent.none") { Compact = true } },
            new El(Tag.Div, new LinkButton("/routes/history", "ov.recent.all", ButtonKind.Tonal) { IconName = Ic.Clock }).Class("cluster")).Write(ref h);

    private static void What(ref Html h, Revision r)
    {
        var one = r.Changes is { Count: 1 } list ? list[0] : null;
        var icon = r.Kind == "shield" ? Ic.Shield : r.Kind == "gateways" ? Ic.Refresh : r.Changes is { Count: > 0 } c ? c[0].Code.Split('.')[0] switch { "domain" => Ic.Globe, "provider" => Ic.Key, _ => Ic.Link } : Ic.Check;
        var name = one?.Subject ?? RevisionWords.Title(h.Texts, r);
        var actor = RevisionWords.Actor(h.Texts, r.ActorName);
        var reason = one is not null && r.Reason.Length > 0 ? RevisionWords.Reason(h.Texts, r.Reason) : "";
        Named.Write(ref h, icon, "", name, new Text(reason.Length > 0 ? actor + " · " + reason : actor));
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
        Badge.Write(ref h, key, kind, icon, fixedWidth: true);
    }
}
