using Base.Ui;

namespace Caddy.Pages;

/// <summary>The old tab "Certificates" of a domain: its certificates are on the list beside Domains now, filtered to the domain (user test C2).</summary>
[Page("/domains/{id:guid}/certs", "proxy.read")]
public sealed class DomainCertsPage : Page
{
    public override ValueTask Load(PageContext c) { DomainTabs.Lead(c, "certs"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}
