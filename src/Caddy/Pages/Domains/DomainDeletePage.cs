using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before a domain is deleted (DIALOG-01). A domain that routes still use cannot be deleted (the table's own rule): the page says so, links the routes and has no delete button.</summary>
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

    public override void Define(PageBody page)
    {
        var id = _head.Domain.Id;
        if (_head.Routes > 0)
        {
            // the table's own rule says no, so the question says it at once, links the routes and offers no delete
            page.Title("domain.blocked_title").AddDialog(new DialogCard("domain.blocked_title", $"/domains/{id}/edit",
                [new El(Tag.P, new Plural("domain.blocked_routes", _head.Routes)).Class("muted"),
                 new El(Tag.P, new El(Tag.A, new T("domain.blocked_link")).Set(Attr.Href, $"/domains/{id}/routes"))],
                [], [new LinkButton($"/domains/{id}/edit", "common.back", ButtonKind.Quiet) { IconName = Ic.X }], size: 's'));
            return;
        }
        page.Title("domain.delete_title").AddDialog(new Confirm("domain.delete_title", "domain.delete_text", "name", _head.Domain.Name, "common.delete", $"/domains/{_head.Domain.Id}/delete", $"/domains/{_head.Domain.Id}/edit") { IconName = Ic.Trash });
    }
}

/// <summary>A text with a count, in its one or other form (<c>key.one</c>, <c>key.other</c>).</summary>
internal sealed class Plural(string key, int n) : IComponent
{
    public void Write(ref Html h) => h.Plural(key, n);
}
