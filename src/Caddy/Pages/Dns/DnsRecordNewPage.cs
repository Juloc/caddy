using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>"New record" as a dialog page: the change is checked (every wrong field at once, FORM-02) and put on the list of changes that wait; nothing is sent to the provider. A domain without a provider has no records, so its page leads back to the tab.</summary>
[Page("/domains/{id:guid}/dns/new", "dns.write")]
public sealed class DnsRecordNewPage(ReadDomain read, ReadListedRecord listed, StageDnsRecord stage) : Page
{
    private DomainHead _head = null!;
    private int _ttl = 300;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _head = found.Value;
        if (_head.Domain.DnsProviderId is null || _head.Parent is not null) { c.Redirect(DnsText.Tab(id)); return; }
        var zone = await c.Run(listed, new StageDeleteIn(id, null, null));
        if (zone.Ok) _ttl = zone.Value.Ttl;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(stage, new StageRecordIn(id, null, form.Get("name"), form.Get("type"), form.Get("destination"), null));
        return result.Ok ? PageResult.Redirect(DnsText.Tab(id), "dns.staged_hint") : DnsRecordForm.Refusal(id, result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("dn.new").AddDialog(DnsRecordForm.Dialog("dn.new", $"/domains/{_head.Domain.Id}/dns/new", DnsText.Tab(_head.Domain.Id), Form, _head.Domain.Name, "A", "", "", false, "", _ttl, "dp.queue"));
}
