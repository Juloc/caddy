using Base.Ui;

namespace Caddy.Pages;

/// <summary>The old tab "Routes" of a domain: a section of its page now (user test C11).</summary>
[Page("/domains/{id:guid}/routes", "proxy.read")]
public sealed class DomainRoutesPage : Page
{
    public override ValueTask Load(PageContext c) { DomainTabs.Lead(c, "routes"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}
