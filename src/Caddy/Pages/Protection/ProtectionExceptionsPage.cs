using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>One line of the exceptions: an address of the list in the settings, one of the never-block list (with its note), or a kind of address that is exempt by itself (this server, the DDNS addresses, the signed-in devices).</summary>
internal sealed record ExRow(string Kind, string Address, string Note, bool Ignored = false)
{
    public const string List = "list", Trusted = "trusted", Fixed = "fixed", Auto = "auto";
}

/// <summary>
/// The addresses that are never blocked and never slowed by the rate limit: the list of the settings (at most fifty), the never-block list (twenty to a page by cursor) and, as three lines that cannot be changed, what is exempt by itself. A row of the first two has its remove button
/// (a small form); the add form is its own page. Every rule of an exception is the stores': the page only lists.
/// </summary>
[Page("/protection/exceptions", "protection.read")]
[Budget(Calls = 6, Trips = 12)]       // the lists, the sign-ins, the numbers and the chart of the card, and what runs in the proxy
public sealed class ProtectionExceptionsPage(ReadExceptions read, ReadSignIns signIns, ReadProtectionHead numbers, ReadProtectionChart chart) : Page
{
    private ExceptionsData _data = new([], [], null, false);
    private bool _canWrite;
    private List<ExRow> _rows = [];
    private SignInsData _signIns = new([], []);
    private ProtectionTop _top = ProtectionTop.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        var result = await c.Run(read, new ExceptionsQuery(c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        // an entry that is a gateway address of a Docker network is left out of the configuration (section 13): the line says so
        var gateways = _data.Gateways is { } g ? g.Found.Concat(g.Own).ToArray() : [];
        bool Ignored(string address) => Caddy.Proxy.GatewayEntries.IsGateway(address, gateways);
        _rows = [.. _data.Allowlist.Select(a => new ExRow(ExRow.List, a, "", Ignored(a))), .. _data.Trusted.Select(t => new ExRow(ExRow.Trusted, t.Address, t.Note, Ignored(t.Address)))];
        if (!_data.Continued && await c.Run(signIns, default(None)) is { Ok: true } found) _signIns = found.Value;      // the section under the list
        _rows.AddRange(_signIns.Fixed.Select(f => new ExRow(ExRow.Fixed, f.Key, f.Note, Ignored(f.Key))));       // the fixed list of own addresses is part of this list (it stood under the sign-ins)
        _top = await ProtectionTop.Load(c, numbers, chart);
    }

    private static void Address(ref Html h, ExRow r)
    {
        new CutText(new MonoText(r.Address)) { Title = r.Address }.Write(ref h);
    }

    private static void Note(ref Html h, ExRow r)
    {
        new CutText(new Markup((ref Html w) =>
        {
            if (r.Ignored) new Muted("pr.ex.ignored").Write(ref w);
            else if (r.Kind == ExRow.List) w.T("pr.ex.list");
            else w.Text(r.Note);
        })).Write(ref h);
    }

    private static void Origin(ref Html h, ExRow r) => h.T("pr.from.manual");

    private void Buttons(ref Html h, ExRow r)
    {
        if (!_canWrite) return;
        if (r.Kind == ExRow.Fixed) { PostButton.Write(ref h, "/protection/signins/unlist", "pr.ex.remove", ButtonKind.Quiet, Ic.Trash, true, ("address", r.Address)); return; }
        PostButton.Write(ref h, "/protection/exceptions/remove", "pr.ex.remove", ButtonKind.Quiet, Ic.Trash, true, ("kind", r.Kind), ("address", r.Address));
    }

    /// <summary>The gateways of the Docker networks (section 13): the ones the app found and the owner's own list, with the line that says what they are and the way to the page that changes the own list, as a row of settings.</summary>
    private IComponent GatewayCard(GatewayLists gateways)
    {
        var all = gateways.Found.Concat(gateways.Own).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new SettingRow("pr.gw.title", all.Length == 0 ? new Muted("pr.gw.none") : new MonoText(string.Join(", ", all)), "pr.gw.text", _canWrite ? "/protection/gateways" : null, "pr.gw.edit");
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Exceptions, _top);
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/protection/exceptions/new", "pr.ex.add", ButtonKind.Primary) { IconName = Ic.Plus }, new LinkButton("/protection/exceptions/own", "pr.ex.add_own", ButtonKind.Quiet) { IconName = Ic.Plus }));
        if (_rows.Count == 0) page.Add(new EmptyRow(Ic.Shield, "pr.ex.none"));
        else page.Add(new Table<ExRow>(_rows, [
            new("prot.address", static (ref Html h, ExRow r) => Address(ref h, r)) { Width = ColumnWidth.Address },
            new("pr.col.what", static (ref Html h, ExRow r) => Note(ref h, r)),
            new("pr.col.origin", static (ref Html h, ExRow r) => Origin(ref h, r)) { Width = ColumnWidth.Medium, From = ColumnFrom.M, PhoneHide = true },
        ], "pr.tab.exceptions")
        {
            LabelKey = "pr.tab.exceptions", Explorer = true, Key = "pr-exceptions", OneLineRows = true, SideBySide = true, Actions = _canWrite ? Buttons : null, ShowActionsOnPhone = true,
            Foot = _data.Next is { } next ? new Pager(ProtectionFrame.Keep("/protection/exceptions?after=" + next, _top.Span)) : null,
        });
        page.Add(new Muted("prot.trusted_hint"));
        if (!_data.Continued) page.Add(new AutoLine());
        if (!_data.Continued && _data.Gateways is { } gateways) page.Add(GatewayCard(gateways));
        if (!_data.Continued) page.Add(new SignInsSection(_signIns, _canWrite).Section());
    }
}

/// <summary>What is exempt by itself (this server and the front proxies, the DDNS addresses, the signed-in devices) as one grey line under the list: nothing there can be changed, so it takes no rows.</summary>
internal sealed class AutoLine : IComponent
{
    public void Write(ref Html h)
    {
        new Muted(new Markup(static (ref Html w) =>
        {
            w.T("pr.ex.auto_line"); w.Text(" ");
            string[] keys = ["pr.ex.server", "pr.ex.ddns", "pr.ex.devices"];
            for (var i = 0; i < keys.Length; i++) { if (i > 0) w.Text(", "); w.T(keys[i]); }
        })).Write(ref h);
    }
}

/// <summary>"Add an exception": an address (or a network) that is never blocked and never slowed, with a note. The service checks both and names the wrong field.</summary>
[Page("/protection/exceptions/new", "protection.write")]
public sealed class ExceptionNewPage(AddTrusted add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, new TrustedIn(form.Get("address"), form.Get("note")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions", "hint.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.ex.add");
        page.AddDialog(ProtectionDialog.Of("pr.ex.add", "/protection/exceptions", "f-1",
            new Form("/protection/exceptions/new",
                new FormControl("address", "prot.address", Form, ControlKind.Text, 100).Placeholder("pr.address.ph").Raw().Required(),
                new FormControl("note", "prot.note", Form, ControlKind.Text, 100),
                new Muted("prot.trusted_hint")) { Id = "f-1" }));
    }
}

/// <summary>"Add an own address": one address or network on the list of the settings (the exempt list; the rule of the setting allows fifty and nothing wider than a /8 or a /32). The wrong value stands at the field.</summary>
[Page("/protection/exceptions/own", "protection.write")]
public sealed class ExceptionOwnNewPage(AddAllowed add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, new AddressIn(form.Get("address")));
        return result.Ok ? PageResult.Redirect("/protection/exceptions", "pr.next_apply") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.ex.own_head");
        page.AddDialog(ProtectionDialog.Of("pr.ex.own_head", "/protection/exceptions", "f-2",
            new Form("/protection/exceptions/own",
                new FormControl("address", "prot.address", Form, ControlKind.Text, 60).Placeholder("pr.address.ph").Raw().Required(),
                new Muted("pr.ex.own_hint")) { Id = "f-2" }));
    }
}

/// <summary>The remove button of an exception's row: <c>kind</c> says which list (the never-block list, or the list of the settings) and <c>address</c> which line. No page of its own (a get answers 405).</summary>
[Page("/protection/exceptions/remove", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class ExceptionRemovePage(RemoveTrusted removeTrusted, RemoveAllowed removeAllowed) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var address = new AddressIn(form.Get("address"));
        var result = form.Get("kind") switch
        {
            ExRow.Trusted => await c.Run(removeTrusted, address),
            ExRow.List => await c.Run(removeAllowed, address),
            _ => (Result<None>)Error.Invalid("invalid", "This is not a line that can be removed."),
        };
        return result.Ok ? PageResult.Redirect("/protection/exceptions", "hint.deleted") : PageResult.Fail(result.Error!);
    }
}
