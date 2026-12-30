using Base.Ui;

namespace Caddy.Pages;

/// <summary>Which folding cards of the domains and the apps (the base's <see cref="RecordCard"/>) are open: kept in a cookie per page (Fold.js writes it), so the page comes as it was left and nothing moves after it is drawn; a first visit opens the first one.</summary>
internal static class Folds
{
    /// <summary>Whether this card comes open: what the cookie of its set says, or the first of the page while there is none.</summary>
    public static bool IsOpen(PageContext c, string set, int index, Guid id) =>
        c.Request.Cookies[set] is { } kept ? kept.Split('.').Contains(id.ToString("N")) : index == 0;

    /// <summary>What a card of a set carries for Fold.js.</summary>
    public static (string, string)[] Data(Guid id, string set) => [("data-fold", id.ToString("N")), ("data-fold-set", set)];
}

/// <summary>Writes Fold.js onto the page that shows such cards.</summary>
internal sealed class FoldScript : IComponent
{
    public void Write(ref Html h) => h.Use("p/Fold.js");
}
