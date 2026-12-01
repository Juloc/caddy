using Base.Ui;
using Caddy.Live;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>A grid of the page: a div with the given class (the stylesheet of the page lays it out).</summary>
internal sealed class Grid(string classes, params IComponent[] children) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class(classes);
        foreach (var child in children) child.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The last changes of the proxy as a feed that follows the stream: the three newest revisions at load, a new row on top when an apply ends. A link leads on to the whole history.</summary>
internal sealed class RecentChanges(IReadOnlyList<Revision> revisions) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<FeedItem>(revisions.Count);
        foreach (var r in revisions) rows.Add(RevisionFeed.Item(h.Texts, r));
        new LiveFeed("ov.recent", rows) { TitleKey = "ov.recent", Stream = CaddyLive.OverviewPath, Max = 6 }.Write(ref h);
        h.Open(Tag.Div); h.Class("ov-recent-more"u8);
        new LinkButton("/routes/history", "ov.recent.all", ButtonKind.Quiet).Write(ref h);
        h.Close(Tag.Div);
    }
}
