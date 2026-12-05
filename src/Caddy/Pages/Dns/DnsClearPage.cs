using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Resolve" a record whose change the provider did not confirm (the answer could not be read back, so it is not known what it holds): look at the provider (the tab reads the records again), send the change again (it goes on the list of changes that wait, so it is previewed
/// and applied like any other, never sent behind the person's back), or forget the note (nothing changes at the record).
/// </summary>
[Page("/domains/{id:guid}/dns/clear/{change:guid}", "dns.write", MaxBody = 4096)]
public sealed class DnsClearPage(ReadDnsChange read, RestageDnsChange restage, DismissDnsChange dismiss) : Page
{
    private DnsChangeRow _change = null!;
    private Guid _domain;

    public override async ValueTask Load(PageContext c)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(c.RouteGuid("change") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.DomainId != _domain) { c.Fail(Error.NotFound()); return; }
        _change = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var domain = c.RouteGuid("id") ?? Guid.Empty;
        var change = c.RouteGuid("change") ?? Guid.Empty;
        var found = await c.Run(read, new ById(change));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        if (found.Value.DomainId != domain) return PageResult.Fail(Error.NotFound());
        switch (form.Get("do"))
        {
            case "resend":
            {
                var r = await c.Run(restage, new ById(change));
                return r.Ok ? PageResult.Redirect(DnsText.Tab(domain), "dns.staged_hint") : DnsRecordForm.Refusal(domain, r.Error!);
            }
            case "forget":
            {
                var r = await c.Run(dismiss, new ById(change));
                return r.Ok ? PageResult.Redirect(DnsText.Tab(domain), "dn.forgotten_hint") : PageResult.From(r.Error!);
            }
            default: return PageResult.Redirect(DnsText.Tab(domain) + "?refresh=1");
        }
    }

    private sealed class Choice(string labelKey, string lineKey, string value, bool main) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/DnsTabPage.css");
            h.Open(Tag.Button); h.Class("dns-choice"u8); if (main) h.Class("main"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "do"); h.Set(Attr.Value, value);
            h.Open(Tag.Strong); h.T(labelKey); h.Close(Tag.Strong);
            h.Open(Tag.Span); h.T(lineKey); h.Close(Tag.Span);
            h.Close(Tag.Button);
        }
    }

    private sealed class What(DnsChangeRow change) : IComponent
    {
        public void Write(ref Html h)
        {
            var op = change.Changes.FirstOrDefault(x => x.Code != "dns.deleted");
            h.Open(Tag.Span);
            if (op is not null) DnsText.Change(ref h, op, change.DomainName);
            h.Close(Tag.Span);
        }
    }

    public override void Define(PageBody page)
    {
        var back = DnsText.Tab(_domain);
        var name = _change.Changes.FirstOrDefault()?.Name ?? "";
        page.Title("dn.clear_title").AddDialog(new DialogCard("dn.clear_title", back,
        [
            new Notice("warn", new T("dn.clear.unconfirmed_intro"), new Text(" "), new What(_change)),
            new Form($"/domains/{_domain}/dns/clear/{_change.Id}", new Choice("dn.clear.look", "dn.clear.look_line", "look", true), new Choice("dn.clear.resend", "dn.clear.resend_line2", "resend", false), new Choice("dn.clear.forget", "dn.clear.forget_line", "forget", false)) { Layout = "stack" },
        ], [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'm'));
        _ = name;
    }
}
