using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Block an address" (0.x: the dialog): the address, why, and for how long, or until it is released. The service checks every rule of blocking (a wrong address, a reason, a length, the address the person is using now, the owner's addresses, the never-block list, one that is
/// blocked already) and names each; nothing is checked in the page. A suggestion leads here with the form filled in (<c>address</c>, <c>reason</c>, <c>minutes</c> in the address).
/// </summary>
[Page("/protection/blocks/new", "protection.write")]
public sealed class BlockNewPage(CreateBlock create) : Page
{
    public const string Forever = "forever";
    private static readonly int[] Durations = [15, 60, 360, 1440, 10080, 43200];

    private string _address = "", _reason = "", _minutes = "60";

    public override ValueTask Load(PageContext c)
    {
        _address = (c.Query("address") ?? "").Trim();
        if (_address.Length > 100) _address = "";
        _reason = (c.Query("reason") ?? "").Trim();
        if (_reason.Length > 300) _reason = "";
        _minutes = c.QueryInt("minutes") is { } m && Durations.Contains(m) ? m.ToString(CultureInfo.InvariantCulture) : "60";
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var minutes = form.Get("minutes");
        var forever = minutes == Forever;
        // a length that is none of the choices is the service's refusal (a number out of its range) or the field's: it never becomes a block
        var parsed = int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : (int?)null;
        if (!forever && parsed is null) return FormFail.Of(new Error(ErrorKind.Invalid, "invalid", "Please check the marked fields.", new Dictionary<string, string> { ["minutes"] = Validator.NotValid }));
        var result = await c.Run(create, new BlockIn(form.Get("address"), form.Get("reason"), forever ? null : parsed, forever ? true : null));
        return result.Ok ? PageResult.Redirect("/protection", "prot.blocked") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("prot.new").Back("/protection");
        page.Add(new ProtectionStyle());
        page.Layout("narrow stack");
        Choice[] choices = [.. Durations.Select(m => new Choice(m.ToString(CultureInfo.InvariantCulture), "pr.dur." + m)), new Choice(Forever, "pr.forever")];
        page.Add(new Card(null,
            new Form("/protection/blocks/new",
                new FormControl("address", "prot.address", Form, ControlKind.Text, 100, _address).Placeholder("pr.address.ph").Raw().Required(),
                new FormControl("reason", "prot.reason", Form, ControlKind.Text, BlockList.MaxReason, _reason).Required(),
                new FormSelect("minutes", "prot.minutes", Form, choices, _minutes),
                new El(Tag.P, new T("pr.block.what_note")).Class("pr-note"),
                new El(Tag.P, new T("pr.block.safe")).Class("pr-note"),
                new El(Tag.P, new T("pr.block.release")).Class("pr-note"),
                new El(Tag.Div, new Button("prot.block") { IconName = Ic.Shield }, new LinkButton("/protection", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions"))));
    }
}

/// <summary>The "release" of one block (the button of its row): the block ends now. No page of its own (a get answers 405); the person returns to the list as they left it.</summary>
[Page("/protection/blocks/{id:guid}/release", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class BlockReleasePage(ReleaseBlock release) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(release, new ById(c.RouteGuid("id") ?? Guid.Empty));
        var id = c.RouteGuid("id") ?? Guid.Empty;
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/protection", "prot.released", null, new HintAction($"/protection/blocks/{id}/reopen", "common.undo", Post: true)) : PageResult.Fail(result.Error!);
    }
}

/// <summary>"Rückgängig" after a release: the block runs again until its own end.</summary>
[Page("/protection/blocks/{id:guid}/reopen", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class BlockReopenPage(ReopenBlock reopen) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(reopen, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (result.Ok) return PageResult.Redirect("/protection", "prot.reopened");
        return PageResult.Redirect("/protection", result.Error!.Code switch
        {
            "block.reopen_old" => "prot.reopen_old",
            "block.exists" => "prot.reopen_exists",
            "block.allowlisted" or "block.trusted" or "block.fixed" => "prot.reopen_protected",
            _ => "prot.reopen_gone",
        });
    }
}

/// <summary>The question before "never block this address again" (DIALOG-01): the block ends, and no rule, no person and no import blocks the address again until it is taken off the list of exceptions.</summary>
[Page("/protection/blocks/{id:guid}/never", "protection.write", MaxBody = 4096)]
public sealed class BlockNeverPage(ReadBlock read, TrustBlockedAddress trust) : Page
{
    private BlockView _block = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _block = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(trust, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return result.Ok ? PageResult.Redirect("/protection", "prot.never_done") : PageResult.Fail(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("prot.never_title").AddDialog(new Confirm("prot.never_title", "prot.never_text", "address", _block.Address, "prot.never", $"/protection/blocks/{_block.Id}/never", "/protection", danger: false));
}

/// <summary>
/// The chosen blocks of the list released together (the table's selection posts the rows as <c>id</c> and the action as <c>do</c>). All of them and the file written once; what is not an id is dropped, and none chosen leads back to the list. A release asks no question, as the
/// release of one does not.
/// </summary>
[Page("/protection/blocks/bulk", "protection.write", PostOnly = true, MaxBody = 64 * 1024)]
public sealed class BlocksBulkPage(ReleaseBlocks release) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = form.GetAll("id").Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().Take(500).ToList();
        if (ids.Count == 0 || form.Get(TableSelection<BlockView>.ActionField) != "release") return PageResult.Redirect("/protection");
        var result = await c.Run(release, new BlockIds(ids));
        return result.Ok ? PageResult.Redirect("/protection", "prot.released") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// The question before the proxy loads its running configuration again (DIALOG-01): nothing in it changes, but every block the limiter made by itself is cleared (they live in the proxy's memory) and the proxy answers a moment later. It calls the proxy, so it is its own
/// service.
/// </summary>
[Page("/protection/reload", "protection.write", MaxBody = 4096)]
public sealed class ReloadLimiterPage(ReloadLimiter reload) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(reload, default(None));
        return result.Ok ? PageResult.Redirect("/protection", "prot.reloaded") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("prot.reload_title").AddDialog(new Confirm("prot.reload_title", "prot.reload_text", null, null, "prot.reload", "/protection/reload", "/protection") { IconName = Ic.Refresh });
}
