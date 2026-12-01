using Base.Ui;

namespace Caddy.Pages;

/// <summary>The address of a domain (<c>/domains/{id}</c>) leads to its first tab, the DNS records. The tabs are pages of their own; this one reads nothing.</summary>
[Page("/domains/{id:guid}", "proxy.read")]
public sealed class DomainPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect($"/domains/{c.RouteGuid("id") ?? Guid.Empty}/dns");
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}
