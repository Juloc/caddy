using Base.Ui;
using Caddy.Live;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>The last changes of the proxy as a feed that follows the stream: the three newest revisions at load, a new row on top when an apply ends. A link leads on to the whole history.</summary>
internal sealed class RecentChanges(IReadOnlyList<Revision> revisions) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<FeedItem>(revisions.Count);
        foreach (var r in revisions) rows.Add(RevisionFeed.Item(h.Texts, r));
        new LiveFeed("ov.recent", rows) { TitleKey = "ov.recent", Stream = CaddyLive.OverviewPath, Max = 6 }.Write(ref h);
    }
}
