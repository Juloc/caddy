using Base.Web;

namespace Caddy.Live;

/// <summary>
/// The live streams of 0.x on the base's live channel (1.0, step 7d). The base maps each one with the guard of a page (a session, the permission, the same-origin fetch), keeps at most four open per person (a fifth is refused with 429), ends one after
/// fifteen minutes (the browser reconnects and the session is looked at again), sends a comment line while nothing happens and gives the request's database connection back before it waits: a stream holds none. What goes into them is
/// <see cref="LiveBeat"/>'s: the overview's streams take signals (the name of a region that has changed) and the rows of the feed of changes; the two logs take the rows of the access log. 0.x had four streams that sent the whole state once and then the
/// changes from memory every second; the overview's values are now asked for by the page's own parts, in the language of the request.
/// </summary>
public static class CaddyLive
{
    public const string OverviewPath = "/api/live/overview", LogPath = "/api/live/log", LogAllPath = "/api/live/log-all", ProxyLogPath = "/api/live/proxylog";

    public static IEndpointRouteBuilder MapCaddyLive(this IEndpointRouteBuilder app)
    {
        app.MapLiveStream(OverviewPath, "proxy.read", c => LiveTopics.For(LiveTopics.Overview, c.Language));
        // the live log: the requests of everybody else, or all of them with the owner's own (the person's choice on the statistics page, in the address)
        app.MapLiveStream(LogPath, "stats.read", c => LiveTopics.For(LiveTopics.Log, c.Language));
        app.MapLiveStream(LogAllPath, "stats.read", c => LiveTopics.For(LiveTopics.LogAll, c.Language));
        // the log page: one stream per chip (?cat=), lines as events of the base's live log (language-free: the words are the proxy's own, the level word is the page's)
        app.MapLiveStream(ProxyLogPath, "stats.read", c => LiveTopics.ProxyLog(c["cat"]), [LiveValue.OneOf("cat", [.. Caddy.Services.ReadProxyLog.Cats], optional: true)]);
        return app;
    }
}
