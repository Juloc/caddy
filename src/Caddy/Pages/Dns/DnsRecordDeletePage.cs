using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Delete record": the row's button posts it at once (a message with "Rückgängig"); this page is the question for a record a route answers on (it needs the person's tick), with what it means (the record is deleted at the provider when the change is applied, it takes about the zone's time to live to be gone everywhere, it can be undone for 24 hours). A record a route answers on needs the person's tick.
/// The post puts the deletion on the list of changes that wait; nothing is sent.
/// </summary>
[Page("/domains/{id:guid}/dns/records/{rid}/delete", "dns.write")]
public sealed class DnsRecordDeletePage(ReadListedRecord listed, StageDnsDelete stage) : Page
{
    private Guid _domain;
    private RecordView _record = null!;
    private int _ttl = 300;

    public override async ValueTask Load(PageContext c)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        var zone = await c.Run(listed, new StageDeleteIn(_domain, c.Route("rid"), null));
        if (!zone.Ok) { c.Fail(zone.Error!); return; }
        if (zone.Value.Record is not { Editable: true } record) { c.Redirect(DnsText.Tab(_domain) + "?refresh=1"); return; }
        (_record, _ttl) = (record, zone.Value.Ttl);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(stage, new StageDeleteIn(id, c.Route("rid"), form.Get("ack") == "1"));
        // at once: the deletion waits on the list of changes (nothing is sent), and "Rückgängig" takes it off again
        return result.Ok ? PageResult.Redirect(DnsText.Tab(id), "dns.deleted_staged", null, new HintAction($"/domains/{id}/dns/unstage?item={result.Value.Id}", "common.undo", Post: true)) : result.Error!.Code == "invalid" && result.Error.Fields?.ContainsKey("ack") == true ? PageResult.ShowAgain(result.Error) : DnsRecordForm.Refusal(id, result.Error);
    }

    public override void Define(PageBody page)
    {
        const string formId = "dialog-form";
        var back = DnsText.Tab(_domain);
        List<IComponent> body =
        [
            new El(Tag.P, new Say("dn.delete.text", ("type", _record.Type), ("name", _record.FullName), ("value", _record.Destination))),
            new El(Tag.P, new Say("dn.delete.gone", ("minutes", DnsText.Minutes(_ttl)))).Class("muted"),
            new El(Tag.P, new T("dn.what.undo")).Class("muted"),
            new El(Tag.P, new T("dp.what.queued")).Class("muted"),
        ];
        var fields = new List<IComponent>();
        if (_record.CarriesRoute)
        {
            body.Add(new Notice("danger", new Say("dn.warn.delete_route", ("name", _record.FullName))));
            fields.Add(new FormCheck("ack", "dn.ack.delete", Form));
        }
        page.Title("records.delete_title").AddDialog(new DialogCard("records.delete_title", back,
            [.. body, new Form($"/domains/{_domain}/dns/records/{Uri.EscapeDataString(_record.Id!)}/delete", [.. fields]) { Id = formId, Layout = "" }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("dp.queue_delete", ButtonKind.Danger) { FormId = formId, IconName = Ic.Trash }], 's'));
    }
}
