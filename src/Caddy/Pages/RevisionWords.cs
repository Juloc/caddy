using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The reason and the actor of a revision in the reader's language (I18N-01). What the app stores as data (<see cref="RevisionReason"/>) and the old English sentences it stored before are said with texts; what a person wrote is shown as it is.
/// Made with the same means as the timelines (<see cref="TimelineWords"/>). // stopgap: belongs in base (CODE-07), with <c>Words.Key(...)</c> of base 1.0.1.
/// </summary>
internal static class RevisionWords
{
    public static string Reason(TextSet texts, string stored) => Parse(texts, stored, "rev.reason.", stored);

    public static string Actor(TextSet texts, string stored) => Parse(texts, stored, "rev.actor.", stored);

    private static string Parse(TextSet texts, string stored, string prefix, string fallback)
    {
        if (RevisionReason.Parse(stored) is not { } data) return stored.Length > 0 && stored[0] == RevisionReason.Mark ? "" : fallback;
        if (data.Code is { } code) return texts.Has(prefix + code) ? TimelineWords.Say(texts, prefix + code) : code;
        if (data.Items is not { Count: > 0 } items) return "";
        var parts = items.Select(i => One(texts, i)).ToList();
        if (data.More > 0) parts.Add(TimelineWords.Plural(texts, "rev.reason.app_more", data.More));
        return string.Join("; ", parts);
    }

    private static string One(TextSet texts, ReasonItem i) => i.Kind switch
    {
        "added" or "changed" => TimelineWords.Say(texts, "rev.reason.app_asked", ("app", i.App), ("host", i.Host), ("mode", TimelineWords.Say(texts, i.Protected ? "rev.reason.protected" : "rev.reason.public"))),
        "removed" => TimelineWords.Say(texts, "rev.reason.app_removed", ("app", i.App), ("host", i.Host)),
        _ => TimelineWords.Say(texts, "rev.reason.app_off", ("app", i.App), ("host", i.Host)),
    };
}
