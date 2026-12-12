using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// Stopgap for base: a row of tabs or chips that swipes sideways has a soft edge in the base's CSS (<c>.swipe.more-left/.more-right</c>) but nothing sets it, and the chosen tab is only scrolled into view by a CSS feature some browsers lack, so on a phone the
/// first tab was cut and nothing said that more lies to the right (user test U14, S11). <c>SwipeRows.js</c> sets the two classes and scrolls the chosen tab into view. Until base's own script does it, the two classes below stand in the namespace of the pages
/// in place of the base's: same arguments, same markup, plus the script (a class of this namespace wins over the one a <c>using</c> brings in).
/// </summary>
internal static class SwipeRows
{
    public const string Script = "p/SwipeRows.js";
}

/// <summary>The base's tabs, with the script of <see cref="SwipeRows"/> (stopgap for base).</summary>
public sealed class Tabs(string labelKey, params NavLink[] items) : IComponent
{
    public bool Small { get; init; }

    public void Write(ref Html h)
    {
        h.Use(SwipeRows.Script);
        new Base.Ui.Tabs(labelKey, items) { Small = Small }.Write(ref h);
    }
}

/// <summary>The base's chips, with the script of <see cref="SwipeRows"/> (stopgap for base).</summary>
public sealed class Chips(string labelKey, params Chip[] items) : IComponent
{
    public bool ShowLabel { get; init; }

    public void Write(ref Html h)
    {
        h.Use(SwipeRows.Script);
        new Base.Ui.Chips(labelKey, items) { ShowLabel = ShowLabel }.Write(ref h);
    }
}

/// <summary>Any component of the base that makes a row which swipes (the span chooser), with the script of <see cref="SwipeRows"/> (stopgap for base).</summary>
internal sealed class WithSwipe(IComponent inner) : IComponent
{
    public void Write(ref Html h) { h.Use(SwipeRows.Script); inner.Write(ref h); }
}
