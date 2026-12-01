using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Edit record" as a dialog page. It starts from the list the part of the tab showed (a GET never calls the provider); when that list is older than five minutes the person is led back to the tab, which reads it again. The change is put on the list of changes that
/// wait and checked against the live zone only by the preview. A new name or type makes another record: the old one is deleted and the new one made, and the preview says so.
/// </summary>
[Page("/domains/{id:guid}/dns/records/{rid}/edit", "dns.write")]
public sealed class DnsRecordEditPage(ReadDomain read, ReadListedRecord listed, StageDnsRecord stage) : Page
{
    private DomainHead _head = null!;
    private RecordView _record = null!;
    private int _ttl = 300;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _head = found.Value;
        var zone = await c.Run(listed, new StageDeleteIn(id, c.Route("rid"), null));
        if (!zone.Ok) { c.Fail(zone.Error!); return; }
        if (zone.Value.Record is not { Editable: true } record) { c.Redirect(DnsText.Tab(id) + "?refresh=1"); return; }
        (_record, _ttl) = (record, zone.Value.Ttl);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(stage, new StageRecordIn(id, c.Route("rid"), form.Get("name"), form.Get("type"), form.Get("destination"), form.Get("ack") == "1"));
        return result.Ok ? PageResult.Redirect(DnsText.Tab(id), "dns.staged_hint") : DnsRecordForm.Refusal(id, result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("records.edit").AddDialog(DnsRecordForm.Dialog("records.edit", $"/domains/{_head.Domain.Id}/dns/records/{Uri.EscapeDataString(_record.Id!)}/edit", DnsText.Tab(_head.Domain.Id), Form, _head.Domain.Name, _record.Type, _record.Name, _record.Destination, _record.CarriesRoute, _record.FullName, _ttl, "dp.queue"));
}
