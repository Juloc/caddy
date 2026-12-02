using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before a domain is deleted (DIALOG-01). A domain that routes still use is refused by the service (the table's own rule) and the page says so.</summary>
[Page("/domains/{id:guid}/delete", "proxy.write", MaxBody = 4096)]
public sealed class DomainDeletePage(ReadDomain read, DeleteDomain delete) : Page
{
    private DomainHead _head = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _head = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, new ById(id));
        return result.Ok ? PageResult.Redirect("/domains", "domain.deleted") : PageResult.Redirect($"/domains/{id}/edit", result.Error!.Code == "domain.in_use" ? "dm.in_use_hint" : null);
    }

    public override void Define(PageBody page) =>
        page.Title("domain.delete_title").AddDialog(new Confirm("domain.delete_title", "domain.delete_text", "name", _head.Domain.Name, "common.delete", $"/domains/{_head.Domain.Id}/delete", $"/domains/{_head.Domain.Id}/edit") { IconName = Ic.Trash });
}
