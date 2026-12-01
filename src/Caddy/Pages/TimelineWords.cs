using System.Globalization;
using System.Text;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The words of a timeline entry's line under the title (<see cref="TimelineEntry.Meta"/>) and of a title that joins several texts or counts. The base writes the moment (<c>At</c>) and a title that is one key with values
/// (<c>TitleKey</c>, <c>TitleValues</c>) itself; <c>Meta</c> is a key without values or plain words, and a title cannot join several keys. // stopgap: belongs in base (CODE-07): <c>MetaKey</c> with values, and a title of
/// several keys or a count, would need none of this.
/// </summary>
internal static class TimelineWords
{
    /// <summary>The text of a key with the values put in for <c>{name}</c> (plain text: the timeline encodes it when it writes it).</summary>
    public static string Say(TextSet texts, string key, params (string Name, string Value)[] values)
    {
        var s = Encoding.UTF8.GetString(texts.Get(key));
        foreach (var (name, value) in values) s = s.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return s;
    }

    public static string Plural(TextSet texts, string key, int n) =>
        Encoding.UTF8.GetString(texts.GetPlural(key, n)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
