using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the page of a domain shows at its top: the heading (the name, the way back, one "Edit" that never changes) and the facts under it (provider, proof and plan, the certificate that runs out first, the extra wildcards, the routes, the DDNS address). The rest of the page is sections (user test C11).</summary>
internal static class DomainFrame
{
    public static void Add(PageBody page, DomainHead head, bool canEdit, params IComponent[] more)
    {
        var id = head.Domain.Id;
        page.TitleOf(head.Domain.Name).Back("/domains").Layout("stack l");
        // all actions of the page in ONE bar: the one main step (Edit), then the others
        List<IComponent> actions = [];
        if (canEdit) actions.Add(new LinkButton($"/domains/{id}/edit", "dp.edit", ButtonKind.Primary) { IconName = Ic.Edit });
        actions.AddRange(more);
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]));
        page.Add(new DomainFacts(head));
    }
}

/// <summary>The certificate of a domain as a badge: how long it lasts, in the colour of its state (the same rules as the certificate list), or "pending" while none was served yet.</summary>
internal static class CertBadge
{
    public static void Write(ref Html h, CertificateRow? c)
    {
        if (c is null || c.State == CertificateRules.Missing) { Badge.Write(ref h, "cert.state.missing", ""); return; }
        var kind = c.State switch { CertificateRules.Ok => BadgeKind.Ok, CertificateRules.Warning => BadgeKind.Gone, _ => BadgeKind.Danger };
        Badge.Of(new Piece((ref Html w) =>
        {
            if (c.State == CertificateRules.Expired || c.DaysLeft is < 0) w.T("cert.state.expired");
            else if (c.DaysLeft is < 1) w.T("cert.last_day");
            else w.Plural("cert.days_left", c.DaysLeft ?? 0);
        }), kind).Write(ref h);
    }

    /// <summary>The tag of a card: how long the certificate that runs out first still holds, red when that is soon.</summary>
    public static void Short(ref Html h, CertificateRow? c)
    {
        if (c is not { DaysLeft: { } days }) { Badge.Write(ref h, "dp.cert.none", BadgeKind.No, Ic.Clock); return; }
        Badge.Of(new Piece((ref Html w) =>
        {
            if (days < 0) w.T("cert.state.expired");
            else if (days < 1) w.T("cert.last_day");
            else w.Plural("dm.cert.valid", days);
        }), c.State switch { CertificateRules.Ok => BadgeKind.Ok, CertificateRules.Warning => BadgeKind.Gone, _ => BadgeKind.Danger }).Write(ref h);
    }

    /// <summary>Until when the certificate that runs out first is valid, as a tag in the colour of its state ("No certificate yet" while there is none).</summary>
    public static void Until(ref Html h, CertificateRow? c)
    {
        if (c is not { NotAfter: { } until }) { Badge.Write(ref h, "dp.cert.none", BadgeKind.No, Ic.Clock); return; }
        Badge.Of(new Piece((ref Html w) => { w.T(c.DaysLeft is < 0 ? "dp.cert.expired_on" : "dp.cert.until_on"); w.Text(" "); w.On(until); }),
            c.State switch { CertificateRules.Ok => BadgeKind.Ok, CertificateRules.Warning => BadgeKind.Gone, _ => BadgeKind.Danger }).Write(ref h);
    }
}

/// <summary>Under the name of a domain: how it is proved and what its certificates cover in one line, its states as tags, and its numbers, each the way to its place. A number is a number, never a tag.</summary>
internal sealed class DomainFacts(DomainHead head) : IComponent
{
    public void Write(ref Html h)
    {
        var d = head.Domain;
        h.Open(Tag.Div); h.Class("stack"u8);
        new Muted(new Piece((ref Html w) =>
        {
            if (head.ProviderLabel is { } provider) { w.Text(provider); w.Text(" · "); }
            w.T(d.Challenge == "dns" ? "dp.proof.dns" : "dp.proof.http"); w.Text(" · "); w.T(d.CertPlan == "wildcard" ? "dp.plan.wildcard" : "dp.plan.single");
            foreach (var label in d.Extra) { w.Text(" · "); new AddressText($"*.{label}.{d.Name}").Write(ref w); }
        })).Write(ref h);
        h.Open(Tag.Div); h.Class("cluster"u8);
        CertBadge.Until(ref h, head.Soonest);
        if (head.DdnsValue is { } ddns) Badge.OfText("DDNS " + ddns, BadgeKind.Ok).Write(ref h);
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", BadgeKind.No, "power");
        h.Close(Tag.Div);
        var numbers = new List<NumberBox>
        {
            new("list", head.Routes, "dm.n.routes", "#routes"),
            new("lock", head.Soonest?.DaysLeft is { } days ? Math.Max(0, days).ToString(System.Globalization.CultureInfo.InvariantCulture) : "–", "dm.n.cert_days", "/certificates?domain=" + Uri.EscapeDataString(d.Name)),
        };
        if (d.Challenge == "dns" || head.Jobs > 0) numbers.Add(new("refresh", head.Jobs, "dm.n.jobs", "#ddns"));
        new NumberStrip("dm.numbers", [.. numbers]).Write(ref h);
        h.Close(Tag.Div);
    }
}
