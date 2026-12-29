using Base.Ui;

namespace Caddy.Pages;

/// <summary>A <see cref="FoldRow"/> whose value in the head is made of words in the reader's language: the words are known only while the window is written. The fields are made with the window (a <see cref="ShownWhen"/> in them registers itself then).</summary>
internal sealed class WordsRow(string labelKey, string icon, RowValueWords value, FormState state, string[] names, bool open, params IComponent[] fields) : IComponent
{
    public void Write(ref Html h) => new FoldRow(labelKey, fields) { Icon = icon, Value = value(ref h), State = state, Names = names, Open = open, EmptyKey = "rt.row.empty" }.Write(ref h);
}

internal delegate string RowValueWords(ref Html h);

/// <summary>
/// How a route stands, as ONE line at the top of its window: whether the target answers, whether a change waits, a certificate that runs out, and the key that opens the address.
/// </summary>
internal sealed class RouteStatusLine(RouteNode n) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cluster"u8);
        if (n.Target is { } t) Health.Pill(ref h, t);
        RoutesPage.State(ref h, n);
        if (n.CertDays is { } days)
            StateTag.Write(ref h, "warn", text: h.Plain("rt.note.cert") + " " + (days < 0 ? h.Plain("rt.mark.expired") : days < 1 ? h.Plain("rt.mark.less_day") : h.Plain("rt.mark.days").Replace("{n}", days.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)), icon: Ic.Alert, even: false);
        if (RoutesPage.AddressOf(n) is { } address) new LinkButton(address, "rt.open", ButtonKind.Quiet) { IconName = Ic.External, Mini = true, NewTab = true }.Write(ref h);
        h.Close(Tag.Div);
    }
}
