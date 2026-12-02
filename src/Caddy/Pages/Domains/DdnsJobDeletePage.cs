using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before a DDNS job is deleted: the record stays as it is, it is only no longer kept up to date.</summary>
[Page("/ddns/{id:guid}/delete", "dns.write", MaxBody = 4096)]
public sealed class DdnsJobDeletePage(ReadDdnsJob read, DeleteDdnsJob delete) : Page
{
    private DdnsJob _job = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _job = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        var result = await c.Run(delete, new ById(id));
        return result.Ok ? PageResult.Redirect($"/domains/{found.Value.DomainId}/ddns", "hint.deleted") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("ddns.delete_title").AddDialog(new Confirm("ddns.delete_title", "ddns.delete_text", null, null, "common.delete", $"/ddns/{_job.Id}/delete", $"/ddns/{_job.Id}") { IconName = Ic.Trash });
}
