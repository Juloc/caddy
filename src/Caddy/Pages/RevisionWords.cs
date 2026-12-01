using System.Globalization;
using System.Text;
using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The reason and the actor of a revision in the reader's language (I18N-01). What the app stores as data (<see cref="RevisionReason"/>) and the old English sentences it stored before are said with texts; what a person wrote is shown as it is.
/// A timeline puts these into its entries as <c>Words.Data</c>; the words themselves are plain strings because a reason joins its items with "; " (a <c>Words[]</c> joins with " · ") and the overview's <see cref="FeedItem"/> takes plain strings.
/// // stopgap: belongs in base (CODE-07): a <c>FeedItem</c> with <c>Words</c>, and a <c>Words</c> list with its own separator, would need none of this.
/// </summary>
internal static class RevisionWords
{
    public static string Reason(TextSet texts, string stored) => Parse(texts, stored, "rev.reason.", stored);

    public static string Actor(TextSet texts, string stored) => Parse(texts, stored, "rev.actor.", stored);

    private static string Parse(TextSet texts, string stored, string prefix, string fallback)
    {
        if (RevisionReason.Parse(stored) is not { } data) return stored.Length > 0 && stored[0] == RevisionReason.Mark ? "" : fallback;
        if (data.Code is { } code) return texts.Has(prefix + code) ? Say(texts, prefix + code) : code;
        if (data.Items is not { Count: > 0 } items) return "";
        var parts = items.Select(i => One(texts, i)).ToList();
        if (data.More > 0) parts.Add(Plural(texts, "rev.reason.app_more", data.More));
        return string.Join("; ", parts);
    }

    private static string One(TextSet texts, ReasonItem i) => i.Kind switch
    {
        "added" or "changed" => Say(texts, "rev.reason.app_asked", ("app", i.App), ("host", i.Host), ("mode", Say(texts, i.Protected ? "rev.reason.protected" : "rev.reason.public"))),
        "removed" => Say(texts, "rev.reason.app_removed", ("app", i.App), ("host", i.Host)),
        _ => Say(texts, "rev.reason.app_off", ("app", i.App), ("host", i.Host)),
    };

    /// <summary>The text of a key with the values put in for <c>{name}</c> (plain text: the one who writes it encodes it).</summary>
    private static string Say(TextSet texts, string key, params (string Name, string Value)[] values)
    {
        var s = Encoding.UTF8.GetString(texts.Get(key));
        foreach (var (name, value) in values) s = s.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return s;
    }

    /// <summary>The text of a plural key with <c>{n}</c> filled in.</summary>
    public static string Plural(TextSet texts, string key, int n) =>
        Encoding.UTF8.GetString(texts.GetPlural(key, n)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
