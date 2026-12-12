using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before a provider is deleted for good with its stored keys (DIALOG-01). A provider a domain still uses cannot be deleted (the table's own rule): the page says so and has no delete button.</summary>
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

    public override void Define(PageBody page)
    {
        var id = _row.Provider.Id;
        if (_row.Domains.Count > 0)
        {
            // a domain still uses it: the question says so at once and offers no delete
            page.Title("provider.blocked_title").AddDialog(new DialogCard("provider.blocked_title", $"/providers/{id}/edit",
                [new El(Tag.P, new Say("provider.blocked_text", ("name", _row.Provider.Label), ("names", string.Join(", ", _row.Domains.Select(d => d.Name))))).Class("muted")],
                [], [new LinkButton($"/providers/{id}/edit", "common.back", ButtonKind.Quiet) { IconName = Ic.X }], size: 's'));
            return;
        }
        page.Title("provider.delete_title").AddDialog(new Confirm("provider.delete_title", "provider.delete_text", "name", _row.Provider.Label, "common.delete", $"/providers/{_row.Provider.Id}/delete", $"/providers/{_row.Provider.Id}/edit") { IconName = Ic.Trash });
    }
}
