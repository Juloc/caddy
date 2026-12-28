using Base.Ui;

namespace Caddy.Pages;

/// <summary>One number at the right of a folding card: what it says (markup), its word and, when it leads somewhere, where.</summary>
internal sealed record FoldNumber(IComponent Value, string LabelKey, string? Href = null)
{
    public static FoldNumber Of(int n, string labelKey, string? href = null) => new(new Markup((ref Html h) => h.Num(n)), labelKey, href);
}

/// <summary>One column of an open card: its heading and what stands under it.</summary>
internal sealed record FoldColumn(string TitleKey, IComponent Body);

/// <summary>
/// The card of one thing that folds open, shared by the domains and the apps: base's <see cref="FoldCard"/> (the browser's own <c>&lt;details&gt;</c>, so it works by mouse, touch and keyboard without script) with a head of
/// mark, name, tag, one quiet line, numbers and keys, and up to three columns in the body. Which cards are open is kept in a cookie (Fold.js writes it, <see cref="IsOpen"/> reads it), so the page comes as it was left
/// and nothing moves after it is drawn; a first visit opens the first one.
/// </summary>
internal sealed class FoldItem(Guid id, string set, string name) : IComponent
{
    public IComponent? Lead { get; init; }
    public IComponent? Tag { get; init; }
    public IComponent? Sub { get; init; }
    public FoldNumber[] Numbers { get; init; } = [];
    public IComponent[] Keys { get; init; } = [];
    public FoldColumn[] Columns { get; init; } = [];
    public IComponent? Foot { get; init; }
    public bool Off { get; init; }
    public bool Open { get; init; }

    /// <summary>Whether this card comes open: what the cookie of its set says, or the first of the page while there is none.</summary>
    public static bool IsOpen(PageContext c, string set, int index, Guid id) =>
        c.Request.Cookies[set] is { } kept ? kept.Split('.').Contains(id.ToString("N")) : index == 0;

    public void Write(ref Html h)
    {
        var data = new List<(string, string)> { ("data-fold", id.ToString("N")), ("data-fold-set", set) };
        if (Off) data.Add(("data-off", "1"));
        new FoldCard("", new Markup(Body))
        {
            TitleText = name,
            Lead = Lead,
            Open = Open,
            Data = [.. data],
            Values = new Markup((ref Html w) =>
            {
                w.Use("p/Fold.js");
                if (Tag is not null) { w.Open(Base.Ui.Tag.Span); w.Class("fi-tag"u8); Tag.Write(ref w); w.Close(Base.Ui.Tag.Span); }
                if (Sub is not null) { w.Open(Base.Ui.Tag.Span); w.Class("fi-sub"u8); Sub.Write(ref w); w.Close(Base.Ui.Tag.Span); }
            }),
            Actions = [new Markup(Head)],
        }.Write(ref h);
    }

    private void Head(ref Html h)
    {
        h.Open(Base.Ui.Tag.Span); h.Class("fi-nums"u8);
        foreach (var n in Numbers)
        {
            h.Open(n.Href is null ? Base.Ui.Tag.Span : Base.Ui.Tag.A); h.Class("fi-num"u8); if (n.Href is { } to) h.Set(Attr.Href, to);
            h.Open(Base.Ui.Tag.Span); h.Class("fi-v"u8); n.Value.Write(ref h); h.Close(Base.Ui.Tag.Span);
            h.Open(Base.Ui.Tag.Span); h.Class("fi-l"u8); h.T(n.LabelKey); h.Close(Base.Ui.Tag.Span);
            h.Close(n.Href is null ? Base.Ui.Tag.Span : Base.Ui.Tag.A);
        }
        h.Close(Base.Ui.Tag.Span);
        if (Keys.Length == 0) return;
        h.Open(Base.Ui.Tag.Span); h.Class("fi-keys"u8);
        foreach (var k in Keys) k.Write(ref h);
        h.Close(Base.Ui.Tag.Span);
    }

    private void Body(ref Html h)
    {
        h.Open(Base.Ui.Tag.Div); h.Class("fi-cols"u8);
        foreach (var col in Columns)
        {
            h.Open(Base.Ui.Tag.Div); h.Class("fi-col"u8);
            h.Open(Base.Ui.Tag.H3); h.T(col.TitleKey); h.Close(Base.Ui.Tag.H3);
            col.Body.Write(ref h);
            h.Close(Base.Ui.Tag.Div);
        }
        h.Close(Base.Ui.Tag.Div);
        Foot?.Write(ref h);
    }
}

/// <summary>One line of a column: the name over a quiet second line, a tag or a date at the right; a press leads to <see cref="Href"/> when there is one.</summary>
internal sealed class FoldLine(IComponent name, IComponent? sub = null, IComponent? trail = null) : IComponent
{
    public string? Href { get; init; }

    public void Write(ref Html h)
    {
        var tag = Href is null ? Tag.Div : Tag.A;
        h.Open(tag); h.Class("fi-row"u8); if (Href is { } to) h.Set(Attr.Href, to);
        h.Open(Tag.Span); h.Class("fi-main"u8);
        h.Open(Tag.Strong); name.Write(ref h); h.Close(Tag.Strong);
        if (sub is not null) { h.Open(Tag.Span); h.Class("muted"u8); sub.Write(ref h); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (trail is not null) { h.Open(Tag.Span); h.Class("fi-trail"u8); trail.Write(ref h); h.Close(Tag.Span); }
        h.Close(tag);
    }
}
