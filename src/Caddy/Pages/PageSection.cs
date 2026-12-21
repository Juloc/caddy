using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// A section of a page with an address to jump to (<c>/protection/rules#lists</c>): an optional heading with an optional action at its end, then the parts. Stopgap for base: a page section with an anchor (the pattern sheet has pages "with sections" but base has no part for it yet).
/// </summary>
internal sealed class PageSection(string id, string? titleKey, IComponent? action, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("stack"u8); h.Set(Attr.Id, id);
        if (titleKey is not null)
        {
            h.Open(Tag.Div); h.Class("cluster"u8); h.Class("between"u8);
            h.Open(Tag.H2); h.Class("section-title"u8); h.T(titleKey); h.Close(Tag.H2);
            action?.Write(ref h);
            h.Close(Tag.Div);
        }
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>Writes one piece of a cell or a value straight into the writer: a part made of a few lines of code, for a place that wants a part (a value of <see cref="Facts"/>, a line of <see cref="ValuesBox"/>).</summary>
internal delegate void PieceWrite(ref Html h);

internal sealed class Piece(PieceWrite write) : IComponent
{
    public void Write(ref Html h) => write(ref h);
}
