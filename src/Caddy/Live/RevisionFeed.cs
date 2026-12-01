using System.Text;
using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Live;

/// <summary>
/// An applied change as a row of the overview's feed "recently changed": its title (the reason, the one host it changed, "n changes", or what kind it is), the colour of its state, who made it and how it ended, when. Written here with the words of a
/// language (<see cref="TextSet"/>), because the page and the stream both make it: the page when it is shown, the stream when a revision ends.
/// </summary>
public static class RevisionFeed
{
    public static FeedItem Item(TextSet texts, Revision r)
    {
        var tone = r.State switch { "applied" => FeedTone.Ok, "rolled_back" => FeedTone.Warn, "applying" => FeedTone.Info, _ => FeedTone.Danger };
        var state = texts.TryGet("rev.state." + r.State, out var s) ? Encoding.UTF8.GetString(s) : r.State;
        return new FeedItem(Title(texts, r), tone, Pages.RevisionWords.Actor(texts, r.ActorName) + " · " + state, Time(texts, r.CreatedAt));
    }

    public static string Time(TextSet texts, DateTimeOffset at)
    {
        Span<char> buffer = stackalloc char[Format.BufferSize];
        return new string(buffer[..Format.DateTime(buffer, at, TimeZoneInfo.Utc, texts.Format)]);
    }

    private static string Title(TextSet texts, Revision r)
    {
        if (r.Reason.Length > 0 && Pages.RevisionWords.Reason(texts, r.Reason) is { Length: > 0 } reason) return reason;
        if (r.Changes is { Count: 1 } one) return one[0].Subject;
        if (r.Changes is { Count: > 1 } many) return Encoding.UTF8.GetString(texts.GetPlural("rt.changes_n", many.Count)).Replace("{n}", many.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return texts.TryGet("rev.kind." + r.Kind, out var k) ? Encoding.UTF8.GetString(k) : r.Kind;
    }
}

/// <summary>
/// Watches the history of applies for the overview's feed: when the proxy was touched (a write, the end of an apply) and the overview is open, the newest revisions are read once (the store's own connection; never a stream's) and each one that is
/// finished and was not told before becomes a row. The first look (at the start of the app) only remembers what is there. Memory of the process only.
/// </summary>
public sealed class OverviewFeed(RevisionStore revisions, LiveBeat beat, ILogger<OverviewFeed> log)
{
    private readonly HashSet<Guid> _told = [];
    private int _running, _again;
    private bool _started;

    /// <summary>
    /// Called when the proxy was touched: looks, if somebody watches, and never blocks or fails the caller. One look runs at a time; a touch that comes while it runs makes it look once more when it is done (it may have read before the change).
    /// </summary>
    public void Touched()
    {
        if (!beat.Watching(LiveTopics.Overview)) return;
        Volatile.Write(ref _again, 1);
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                while (Interlocked.Exchange(ref _again, 0) == 1)
                {
                    try { await LookAsync(); }
                    catch (Exception e) { log.LogWarning(e, "The overview's feed could not look at the history"); }
                }
            }
            finally
            {
                Volatile.Write(ref _running, 0);
                if (Volatile.Read(ref _again) == 1) Touched();             // a touch came between the last look and the end of this one
            }
        });
    }

    /// <summary>One look at the newest revisions. The app's start makes the first one (it only remembers); later ones tell what is new.</summary>
    public async Task LookAsync()
    {
        var newest = (await revisions.ListAsync(new Base.Core.PageRequest(5, null), CancellationToken.None)).Items;
        var fresh = new List<Revision>();
        foreach (var r in newest.OrderBy(r => r.Id))
        {
            if (r.State == "applying") continue;                   // told when it ends
            if (_told.Add(r.Id) && _started) fresh.Add(r);
        }
        _started = true;
        foreach (var r in fresh) beat.OverviewRow(texts => RevisionFeed.Item(texts, r));
        if (fresh.Count > 0) beat.TilesChanged();
    }
}
