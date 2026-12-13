using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The old address of the unknown sign-ins: they are a section of "Ausnahmen" now (user test C5), so it leads there.</summary>
[Page("/protection/signins", "protection.read")]
public sealed class ProtectionSignInsPage : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/protection/exceptions#signins"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}

/// <summary>
/// The section "Unbekannte Anmeldungen" under the exceptions: sign-ins to Caddy and through the gate from addresses that are not on the owner's fixed list of own addresses, newest first (the newest hundred), and below it the fixed list itself. Each row has two
/// actions, "Mine" (puts the address on the fixed list: never blocked, never limited) and "Block" (a normal block of a day); both dismiss the row. Nothing is blocked by itself (ARCHITECTURE.md, "Own addresses and unknown sign-ins").
/// </summary>
internal sealed class SignInsSection(SignInsData data, bool canWrite)
{
    private static void Where(ref Html h, SignInView s)
    {
        h.Open(Tag.Span); h.Class("pr-addr-cell"u8);
        h.Open(Tag.Span); h.Class("mono"u8); h.Class("pr-addr"u8); if (s.Host == SignIns.OwnHost) h.T("pr.si.own_host"); else h.Text(s.Host); h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    private static void Hint(ref Html h, SignInView s)
    {
        if (s.LooksLikeYours) h.T("pr.si.looks");
    }

    private static void Times(ref Html h, SignInView s)
    {
        h.At(s.FirstSeen); h.Text(" - "); h.At(s.LastSeen);
    }

    private void Buttons(ref Html h, SignInView s)
    {
        if (!canWrite) return;
        PostButton.Write(ref h, "/protection/signins/mine", "pr.si.mine", ButtonKind.Neutral, Ic.Check, false, ("host", s.Host), ("key", s.Key));
        PostButton.Write(ref h, "/protection/signins/block", "pr.si.block", ButtonKind.QuietDanger, Ic.Lock, false, ("host", s.Host), ("key", s.Key));
    }

    private void FixedButtons(ref Html h, FixedView f)
    {
        if (!canWrite) return;
        PostButton.Write(ref h, "/protection/signins/unlist", "pr.ex.remove", ButtonKind.Neutral, Ic.Trash, false, ("address", f.Key));
    }

    public IComponent Section() => new PageSection("signins", "pr.tab.signins",
        canWrite ? new LinkButton("/protection/signins/add", "pr.si.add", ButtonKind.Neutral) { IconName = Ic.Plus } : null,
        new El(Tag.P, new T("pr.si.note")).Class("pr-note"),
        new Table<SignInView>(data.Rows, [
            new("prot.address", static (ref Html h, SignInView s) => ProtectionWords.Address(ref h, s.Address, s.Country)),
            new("pr.si.where", static (ref Html h, SignInView s) => Where(ref h, s)) { From = ColumnFrom.M, PhoneHide = true },
            new("pr.si.seen", static (ref Html h, SignInView s) => Times(ref h, s)) { From = ColumnFrom.M, PhoneHide = true },
            new("pr.si.count", static (ref Html h, SignInView s) => h.Text(s.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))) { From = ColumnFrom.M, PhoneHide = true },
            new("pr.si.hint", static (ref Html h, SignInView s) => Hint(ref h, s)) { OwnLine = true },
        ], "pr.si.none")
        {
            LabelKey = "pr.tab.signins",
            Empty = new EmptyState(Ic.CheckCircle, "pr.si.none", "pr.si.none_text"),
            Actions = Buttons,
        },
        new El(Tag.P, new T("pr.si.fixed_note")).Class("pr-note"),
        new Table<FixedView>(data.Fixed, [
            new("prot.address", static (ref Html h, FixedView f) => { h.Open(Tag.Span); h.Class("mono"u8); h.Class("pr-addr"u8); h.Text(f.Key); h.Close(Tag.Span); }),
            new("prot.note", static (ref Html h, FixedView f) => h.Text(f.Note)) { OwnLine = true },
        ], "pr.si.fixed_none") { LabelKey = "pr.si.fixed_head", Empty = new EmptyState(Ic.Shield, "pr.si.fixed_none", "pr.si.fixed_none_text"), Actions = FixedButtons });
}

/// <summary>The "Mine" button of a row: the address goes on the fixed list. No page of its own (a get answers 405).</summary>
[Page("/protection/signins/mine", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class SignInMinePage(MarkSignInOwn mark) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(mark, new SignInKeyIn(form.Get("host"), form.Get("key")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions#signins", "hint.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>The "Block" button of a row: a normal block of a day. No page of its own.</summary>
[Page("/protection/signins/block", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class SignInBlockPage(BlockSignIn block) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(block, new SignInKeyIn(form.Get("host"), form.Get("key")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions#signins", "hint.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>The remove button of the fixed list. No page of its own.</summary>
[Page("/protection/signins/unlist", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class SignInUnlistPage(RemoveFixedAddress remove) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(remove, new AddressIn(form.Get("address")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions#signins", "hint.deleted") : PageResult.Fail(result.Error!);
    }
}

/// <summary>"Add an own address" to the fixed list: an address (an IPv6 address stands for its /64) and a note. The service names the wrong field.</summary>
[Page("/protection/signins/add", "protection.write")]
public sealed class SignInAddPage(AddFixedAddress add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, new TrustedIn(form.Get("address"), form.Get("note")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions#signins", "hint.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.si.add").Back("/protection/exceptions#signins");
        page.Layout("narrow stack");
        page.Add(new Card(null,
            new Form("/protection/signins/add",
                new FormControl("address", "prot.address", Form, ControlKind.Text, 60).Placeholder("pr.address.ph").Raw().Required(),
                new FormControl("note", "prot.note", Form, ControlKind.Text, 100),
                new El(Tag.P, new T("pr.si.fixed_note")).Class("pr-note"),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }, new LinkButton("/protection/exceptions#signins", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions"))));
    }
}
