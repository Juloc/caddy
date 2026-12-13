using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// A section of a page with an address to jump to (<c>/protection/rules#lists</c>): an optional heading with an optional action at its end, then the parts. Stopgap for base: a page section with an anchor (the pattern sheet has pages "with sections" but base has no part for it yet).
/// </summary>
internal sealed class PageSection(string id, string? titleKey, IComponent? action, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/PageSection.css");
        h.Open(Tag.Section); h.Class("pg-section"u8); h.Set(Attr.Id, id);
        if (titleKey is not null)
        {
            h.Open(Tag.Div); h.Class("pg-section-head"u8);
            h.Open(Tag.H2); h.Class("section-title"u8); h.T(titleKey); h.Close(Tag.H2);
            action?.Write(ref h);
            h.Close(Tag.Div);
        }
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Section);
    }
}
