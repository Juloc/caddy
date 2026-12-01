namespace Base.Ui;

/// <summary>
/// A round button that ticks a row off in one tap (<c>tickButton()</c> of 0.x): 44 px to press, a 26 px ring in the ink of the accent; hovered it shows the tick, done it is filled. Here it is a small POST form
/// (with the session's token) whose one button posts the state it asks for, <c>done=true</c> or <c>done=false</c>; the page that answers reads it with <see cref="Wanted"/>, changes the row and redirects back, so the result is
/// what the server says and the button needs no script. <paramref name="labelKey"/> says what it does, for a screen reader; the button is <c>aria-pressed</c> while done.
/// </summary>
public sealed class TickButton(string action, bool done, string labelKey) : IComponent
{
    /// <summary>The name of the posted field.</summary>
    public const string Field = "done";

    /// <summary>Fields that travel with the post (which row, where to go back to).</summary>
    public (string Name, string Value)[] Fields { get; init; } = [];

    /// <summary>What the person asked for: true to mark done, false to take the mark off. Anything but <c>true</c> is false.</summary>
    public static bool Wanted(FormData form) => form.Get(Field) == "true";

    public void Write(ref Html h)
    {
        Form.Begin(ref h, action, "");
        foreach (var f in Fields) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, f.Name); h.Set(Attr.Value, f.Value); }
        Button(ref h, done, labelKey);
        h.Close(Tag.Form);
    }

    /// <summary>For a row of a list: the form with an address made of a start, the row's id and an end (no string per row), and the button.</summary>
    public static void Write(ref Html h, string start, Guid id, string end, bool done, string labelKey)
    {
        Form.Begin(ref h, "", start, id, end);
        Button(ref h, done, labelKey);
        h.Close(Tag.Form);
    }

    private static void Button(ref Html h, bool done, string labelKey)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, Field); h.Set(Attr.Value, done ? "false" : "true");
        h.Open(Tag.Button); h.Class("tick-button"u8); if (done) h.Class("done"u8);
        h.Set(Attr.Type, "submit"); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey); h.Set(Attr.AriaPressed, done ? "true" : "false");
        Icon.Write(ref h, Ic.Check);
        h.Close(Tag.Button);
    }
}
