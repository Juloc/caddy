using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before a provider is deleted for good with its stored keys (DIALOG-01). A provider a domain still uses is refused by the service (the table's own rule), and the page says so.</summary>
[Page("/providers/{id:guid}/delete", "dns.write", MaxBody = 4096)]
public sealed class ProviderDeletePage(ReadProvider read, DeleteProvider delete) : Page
{
    private ProviderRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return result.Ok ? PageResult.Redirect("/providers", "hint.deleted") : PageResult.Redirect("/providers/" + (c.RouteGuid("id") ?? Guid.Empty) + "/edit", result.Error!.Code == "provider.in_use" ? "pv.in_use_hint" : null);
    }

    public override void Define(PageBody page) =>
        page.Title("provider.delete_title").AddDialog(new Confirm("provider.delete_title", "provider.delete_text", "name", _row.Provider.Label, "common.delete", $"/providers/{_row.Provider.Id}/delete", $"/providers/{_row.Provider.Id}/edit") { IconName = Ic.Trash });
}
