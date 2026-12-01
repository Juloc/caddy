using Base.Service;

namespace Base.Ui;

/// <summary>
/// A file drop (<c>fileDrop()</c> of 0.x): a real <c>&lt;input type="file"&gt;</c> in a real form (<c>multipart/form-data</c>, the session's token as the first field), so it works without script: the browser's own control, a
/// button that sends. With script (<c>FileDrop.js</c>) the control becomes the look of 0.x: a dashed field you can drop files on (it lights up while you drag over it), a button that opens the chooser, the list of the
/// chosen files with their sizes and a button to remove each, and a file that does not match <see cref="Accept"/> is refused in words. The chosen files stay in the real input, so the form sends them as usual.
/// <b>What an upload endpoint needs</b> (this component only draws the control): the page that takes the post must say how large a body it takes (<c>[Page(..., MaxBody = ...)]</c>; the default is 64 KiB, which is
/// enough for no file) and read the files from <c>c.Request.Form.Files</c> (<c>FormData</c> holds only the text fields); it must check size, name and type itself (SEC-04 is satisfied by the token field of this form,
/// which comes first, but a file's name and content type come from the client), store the file outside the files it serves, and answer with a redirect like any form.
/// </summary>
/// <param name="action">The page that takes the post.</param>
/// <param name="name">The name of the field the files are sent under.</param>
public sealed class FileDrop(string action, string name) : IComponent
{
    /// <summary>The big line (a text key).</summary>
    public string TitleKey { get; init; } = "drop.title";

    /// <summary>A quiet line under it (the formats): a text key; none when null.</summary>
    public string? HintKey { get; init; }

    /// <summary>As the input's <c>accept</c> (<c>.csv,.txt</c>, <c>image/*</c>); a file that does not match is refused by the browser's chooser and by the script's drop.</summary>
    public string Accept { get; init; } = "";

    public bool Multiple { get; init; }

    /// <summary>The label of the sending button (a text key).</summary>
    public string SubmitKey { get; init; } = "drop.upload";

    /// <summary>The id of the input on its page (the label is tied to it); two drops on one page need two.</summary>
    public string Id { get; init; } = "drop";

    private static readonly Attr Enctype = Attr.Of("enctype"), AcceptAttr = Attr.Of("accept"), MultipleAttr = Attr.Of("multiple"), DataRefused = Attr.Data("refused"), DataRemove = Attr.Data("remove"),
        DataAccept = Attr.Data("accept"), DataIcons = Attr.Data("icons"), DataPack = Attr.Data("pack"), DataMultiple = Attr.Data("multiple"), DataSize = Attr.Data("size-b"), DataSizeK = Attr.Data("size-k"), DataSizeM = Attr.Data("size-m");

    public void Write(ref Html h)
    {
        h.Use("c/FileDrop.css"); h.Use("c/FileDrop.js");
        h.Open(Tag.Form); h.Class("drop-form"u8); h.Set(Attr.Method, "post"); h.Set(Attr.Action, action); h.Set(Enctype, "multipart/form-data");
        // the token comes first: the server can refuse a post before it reads a file
        if (h.FormToken is { } token) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, RequestChecks.TokenField); h.Set(Attr.Value, token); }
        h.Open(Tag.BDrop); h.Class("drop"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, TitleKey);
        h.AttrT(DataRefused, "drop.refused"); h.AttrT(DataRemove, "drop.remove"); h.AttrT(DataSize, "drop.size_b"); h.AttrT(DataSizeK, "drop.size_k"); h.AttrT(DataSizeM, "drop.size_m");
        h.Set(DataIcons, h.Icons.File); if (h.Icons.Filled) h.Set(DataPack, "filled");
        if (Accept.Length > 0) h.Set(DataAccept, Accept);
        if (Multiple) h.Flag(DataMultiple);
        h.Open(Tag.Span); h.Class("drop-mark"u8); h.Set(Attr.AriaHidden, "true"); Icon.Write(ref h, "upload"); h.Close(Tag.Span);
        h.Open(Tag.P); h.Class("drop-title"u8); h.T(TitleKey); h.Close(Tag.P);
        if (HintKey is not null) { h.Open(Tag.P); h.Class("drop-hint"u8); h.T(HintKey); h.Close(Tag.P); }
        // with script the label is the button (it opens the chooser by itself); without script the input shows as the browser draws it (FileDrop.css)
        h.Open(Tag.Label); h.Class("btn"u8); h.Class("primary"u8); h.Class("drop-pick"u8); h.Set(Attr.For, Id);
        Icon.Write(ref h, "upload"); h.Open(Tag.Span); h.T(Multiple ? "drop.choose_many" : "drop.choose"); h.Close(Tag.Span);
        h.Close(Tag.Label);
        h.Open(Tag.Input); h.Class("drop-input"u8); h.Set(Attr.Id, Id); h.Set(Attr.Type, "file"); h.Set(Attr.NameOf, name);
        if (Accept.Length > 0) h.Set(AcceptAttr, Accept);
        if (Multiple) h.Flag(MultipleAttr);
        h.Open(Tag.Ul); h.Class("drop-files"u8); h.Flag(Attr.Hidden); h.Close(Tag.Ul);
        h.Open(Tag.P); h.Class("drop-error"u8); h.Set(Attr.Role, "alert"); h.Flag(Attr.Hidden); h.Close(Tag.P);
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("primary"u8); h.Class("drop-send"u8); h.Set(Attr.Type, "submit"); h.T(SubmitKey); h.Close(Tag.Button);
        h.Close(Tag.BDrop);
        h.Close(Tag.Form);
    }
}
