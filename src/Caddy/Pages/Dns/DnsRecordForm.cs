using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The dialog of a record, shared by "new record" and "edit record": type, name and value on the left, what happens on the right (nothing is written now: the change waits on the list until the person previews and applies it). A record a route answers on asks for the
/// person's tick before it is changed, and says why. The TTL is the zone's, set at the provider, so it is not a field (0.x showed it disabled).
/// </summary>
internal static class DnsRecordForm
{
    public const string FormId = "dialog-form";
    private static readonly Choice[] Types = [new("A", "", null, "A"), new("AAAA", "", null, "AAAA"), new("CNAME", "", null, "CNAME"), new("TXT", "", null, "TXT")];

    public static DialogCard Dialog(string titleKey, string action, string back, FormState state, string domainName, string type, string name, string destination, bool carriesRoute, string fullName, int ttl, string mainKey)
    {
        IComponent[] left =
        [
            new FormSelect("type", "dn.col.type", state, Types, type),
            new FormControl("name", "dn.name", state, maxLength: 200, start: name == "@" ? "" : name).Placeholder("dn.name.ph2").Hints("off").Raw().Hint("dn.name.hint"),
            new FormControl("destination", "dn.col.value", state, maxLength: 255, start: destination).Required().Placeholder("dn.value.ph").Hints("off").Raw(),
            .. carriesRoute ? new IComponent[] { new FormCheck("ack", "dn.ack.change", state) } : [],
        ];
        List<IComponent> right = [new El(Tag.H3, new T("dn.what")).Class("section-title")];
        if (carriesRoute) right.Add(new Notice("danger", new Say("dn.warn.change_route", ("name", fullName))));
        right.Add(new El(Tag.P, new T("dp.what.queued")));
        right.Add(new El(Tag.P, new Say("dn.what.propagation", ("minutes", DnsText.Minutes(ttl)))));
        right.Add(new El(Tag.P, new T("dn.what.readback")));
        right.Add(new El(Tag.P, new T("dn.what.undo")));
        return new DialogCard(titleKey, back, [new Form(action, new DialogCols(left, [.. right])) { Id = FormId, Layout = "" }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(mainKey, ButtonKind.Primary) { IconName = Ic.Bookmark, FormId = FormId }], 'l');
    }

    /// <summary>A refusal the person can act on is a hint on the tab; a wrong field shows the form again.</summary>
    public static PageResult Refusal(Guid domain, Error error) => error.Code switch
    {
        "dns.list_stale" => PageResult.Redirect(DnsText.Tab(domain) + "?refresh=1", "dns.list_stale_hint"),
        _ => FormFail.Of(error),
    };
}
