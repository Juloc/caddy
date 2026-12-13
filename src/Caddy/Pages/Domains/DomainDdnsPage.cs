using Base.Ui;

namespace Caddy.Pages;

/// <summary>The old tab "DDNS" of a domain: a section of its page now (user test C11).</summary>
[Page("/domains/{id:guid}/ddns", "dns.read")]
public sealed class DomainDdnsPage : Page
{
    public override ValueTask Load(PageContext c) { DomainTabs.Lead(c, "ddns"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}
