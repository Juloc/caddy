using Base.Service;
using Base.Ui;

namespace StartApp.Items;

/// <summary>
/// One entry: its note, its state and when it was made, with a way back to the list. A person who may write sees the edit icon, the question before deleting, and the button that ticks it off or opens it again
/// (a small form that posts). Another person's entry is 404.
/// </summary>
[Page("/items/{id:guid}", "items.read")]
public sealed class ItemPage(ReadItem read, Base.Web.Files.ListFiles files) : Page
{
    private ItemRow _item = new(Guid.Empty, "", "", false, default);
    private bool _canWrite;
    private string _here = "/";
    private string? _from;
    private IReadOnlyList<AttachmentEntry> _files = [];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _here = c.Here;
        _from = RequestChecks.LocalOrNull(c.QueryOnce("from"));      // the place the person came from (decision 570); the shell ignores one this person may not see
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _item = result.Value;
        // the files of this entry (decision 407): the owner key is the entry's address, so the part of the base needs nothing of this app's tables
        var attached = await c.Run(files, new Base.Web.Files.FileQuery(OwnerKey(_item.Id)));
        if (attached.Ok) _files = Base.Web.Files.FileEntries.Of(attached.Value.Files);
    }

    private static string OwnerKey(Guid id) => "item:" + id;

    private sealed class Stamped(DateTimeOffset at) : IComponent
    {
        public void Write(ref Html h) => h.Stamp(at);
    }

    private sealed class DueDay(DateOnly due) : IComponent
    {
        public void Write(ref Html h) => h.ShortDate(due);
    }

    /// <summary>The note on the page: a set-in textarea that grows with its text. The page reads, so the field is not edited here; "Edit" in the top bar opens the form in a dialog.</summary>
    private sealed class Note(string text) : IComponent
    {
        private static readonly Attr ReadOnly = Attr.Of("readonly");

        public void Write(ref Html h)
        {
            h.Open(Tag.Textarea); h.Class("textarea"u8); h.Set(Attr.Rows, "3"); h.Flag(ReadOnly); h.AttrT(Attr.AriaLabel, "items.col.note");
            if (text.Length > 0) h.Text(text); h.Close(Tag.Textarea);
        }
    }

    /// <summary>The files of the entry. With none and the right to add, an empty box: the tile, the sentence and one button that adds (the file goes up as soon as it is chosen); else the list and the drop of <see cref="Attachments"/>.</summary>
    private IComponent Receipts(Guid id) =>
        _files.Count == 0 && _canWrite
            ? new FileDrop(FilePaths.Upload, "file") { Id = "attach", TitleKey = "items.no_files", SendOnChoose = true, Hidden = [("owner", OwnerKey(id)), ("return", _here)] }
            : new Attachments(OwnerKey(id), _files, _here) { CanUpload = _canWrite };

    public override void Define(PageBody page)
    {
        var id = _item.Id;
        // the item page of the base (decision 812): a head with the symbol tile, the name, when it was made (with the time) and the state at the right; the facts as rows; the note and the files in boxes of their own
        var facts = new List<ItemFact> { new("items.col.state", new Badge(ItemWords.State(_item.Done), ItemWords.StateBadge(_item.Done))), new("items.created", new Stamped(_item.CreatedAt)) };
        if (_item.Due is { } due) facts.Add(new ItemFact("items.col.due", new DueDay(due)));
        new ItemSpec
        {
            TitleKey = "items.entry",
            BackHref = "/",
            Place = _from,                          // "/items/{id}?from=/timeline" is held by the Timeline, not by the list (decision 570)
            Head = new ItemHead { Lead = new Lead(Ic.Bookmark), NameText = _item.Title, Sub = new Stamped(_item.CreatedAt) },
            Facts = facts,
            FactsTitleKey = "items.details",
            Sections = [ItemSection.Plain(new T("items.col.note"), new Note(_item.Note)), new ItemSection("items.files", Receipts(id))],
        }.Apply(page);
        if (!_canWrite) return;
        // the page's actions are in the top bar (LOOK-SPEC Part 12): Edit opens the form in a dialog, the rest stands behind the three dots
        page.Add(new ActionBar(null, null,
            new LinkButton($"/items/{id}/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new PostButton($"/items/{id}/done", _item.Done ? "items.mark_open" : "items.mark_done") { Kind = ButtonKind.Quiet, Mini = false, IconName = _item.Done ? Ic.Refresh : Ic.Check, Fields = [("next", _here), ("done", _item.Done ? "0" : "1")] },
            new PostButton($"/items/{id}/trash", "common.delete") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash, Fields = [("next", "/")] }));
    }
}
