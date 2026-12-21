using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The old tab "DNS" of a domain: the DNS records are the first section of its page now (user test C11); the search and the cursor go along.</summary>
[Page("/domains/{id:guid}/dns", "dns.read")]
public sealed class DnsTabPage : Page
{
    public override ValueTask Load(PageContext c) { DomainTabs.Lead(c, "dns"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}

/// <summary>The changes that wait as one folded line ("2 changes waiting" and "Preview and apply" at its end); open, each change in words with "Take back" and "Discard". Nothing has been sent to the provider.</summary>
internal sealed class StagedPanel(Guid domain, string domainName, IReadOnlyList<StagedItem> items, bool canWrite) : IComponent
{
    private sealed class Count(int n) : IComponent { public void Write(ref Html h) { h.Plural("dp.pending", n); h.Text(" "); } }

    private sealed class Changes(Guid domain, string domainName, IReadOnlyList<StagedItem> items, bool canWrite) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
            foreach (var item in items)
            {
                h.Open(Tag.Div); h.Class("cluster"u8); h.Class("between"u8);
                h.Open(Tag.Span);
                var changes = DnsRules.Describe(item.Ops);
                for (var i = 0; i < changes.Count; i++) { if (i > 0) h.Text(" "); DnsText.Change(ref h, changes[i], domainName); }
                h.Close(Tag.Span);
                if (canWrite) PostButton.Write(ref h, "/domains/" + domain + "/dns/unstage", "dp.revert", ButtonKind.Quiet, Ic.X, false, ("item", item.Id.ToString()));
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
            if (canWrite)
            {
                h.Open(Tag.Div); h.Class("cluster"u8);
                new PostButton("/domains/" + domain + "/dns/discard", "dp.discard") { Mini = false }.Write(ref h);
                h.Close(Tag.Div);
            }
        }
    }

    public void Write(ref Html h)
    {
        new FoldCard("dp.pending.other", new Changes(domain, domainName, items, canWrite))
        {
            TitleText = "",
            Lead = new Count(items.Count),
            Actions = canWrite ? [new PostButton("/domains/" + domain + "/dns/review", "dp.review") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Check }] : [],
        }.Write(ref h);
    }
}
