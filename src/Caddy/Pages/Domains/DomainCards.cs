using Base.Ui;
using Caddy.Dns;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains as folding cards over the whole width (<see cref="RecordCard"/>): the name with the tag of its certificate, how it is proved, three numbers and the pencil; open, its routes, certificates and DynDNS in three columns.
/// Everything is written with the page from the one read of the list (no call per card); the DynDNS column only for who may see it.
/// </summary>
internal sealed class DomainCards(IReadOnlyList<DomainRow> rows, bool[] open, bool canEdit, bool canDns) : IComponent
{
    public const string Set = "fold-domains";

    public void Write(ref Html h)
    {
        for (var i = 0; i < rows.Count; i++) Of(rows[i], open[i]).Write(ref h);
    }

    private RecordCard Of(DomainRow r, bool isOpen)
    {
        var d = r.Domain;
        var routes = "/routes?d=" + Uri.EscapeDataString(d.Name);
        List<RecordColumn> columns = [new("dm.col.routes", new Markup((ref Html h) => Routes(ref h, r, routes))), new("dm.col.certs", new Markup((ref Html h) => Certificates(ref h, r)))];
        if (r.Ddns is not null) columns.Add(new("dm.col.ddns", new Markup((ref Html h) => Ddns(ref h, r))));
        return new RecordCard(d.Name)
        {
            Open = isOpen,
            Off = !d.Enabled,
            Data = [.. Folds.Data(d.Id, Set), .. d.Enabled ? Array.Empty<(string, string)>() : [("data-off", "1")]],
            Tag = new Markup((ref Html h) =>
            {
                CertBadge.Short(ref h, r.Soonest);
                if (!d.Enabled) Badge.Write(ref h, "route.filter.off", BadgeKind.No, "power");
            }),
            Sub = new Markup((ref Html h) =>
            {
                h.Use("p/Fold.js");
                h.T(d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short");
                h.Text(" · ");
                if (d.Challenge != "dns") h.Text("HTTP"); else h.Text(r.ProviderLabel ?? "DNS");
            }),
            Numbers =
            [
                Num(r.Routes, "dm.n.routes", routes),
                Num(r.Down, "dm.n.down", r.Down > 0 ? routes + "&f=down" : null),
                Num(r.Jobs, "dm.n.jobs", r.Jobs > 0 ? $"/domains/{d.Id}#ddns" : null),
            ],
            Keys = canEdit ? [new LinkButton($"/domains/{d.Id}/edit", "dm.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true }] : [],
            Columns = [.. columns],
            Foot = new MoreLink($"/domains/{d.Id}", "dm.more"),
        };
    }

    private static CardNumber Num(int n, string labelKey, string? href = null) => new(new Markup((ref Html h) => h.Num(n)), labelKey, href);

    private static void Routes(ref Html h, DomainRow r, string all)
    {
        var d = r.Domain;
        if (r.Hosts is not { Count: > 0 } hosts) { new Muted("dm.no_routes").Write(ref h); return; }
        foreach (var x in hosts)
        {
            var route = x.Route!;
            var name = (x.Label.Length == 0 ? d.Name : x.Label + "." + d.Name) + (x.Path == "/" ? "" : x.Path);
            new CardLine(new AddressText(name), new Markup((ref Html w) => DomainRoutesSection.Target(ref w, route)), new Markup((ref Html w) => Health.Pill(ref w, x.Target))) { Href = "/routes/" + x.RouteId.ToString("D") }.Write(ref h);
        }
        if (r.Routes > hosts.Count) new LinkButton(all, "dm.all_routes", ButtonKind.Neutral) { Mini = true, Words = [("n", r.Routes.ToString(System.Globalization.CultureInfo.InvariantCulture))] }.Write(ref h);
    }

    private static void Certificates(ref Html h, DomainRow r)
    {
        if (r.Certs is not { Count: > 0 } certs) { new Muted("dm.certs.none").Write(ref h); return; }
        foreach (var c in certs)
        {
            var renews = c.State is CertificateRules.Ok or CertificateRules.Warning && c.Error is null;
            new CardLine(new AddressText(c.Subject),
                new T(c.State == CertificateRules.Missing ? "dm.cert.missing" : renews ? "dm.cert.renews" : "dm.cert.late"),
                c.NotAfter is { } until ? new Markup((ref Html w) => { w.T(c.DaysLeft is < 0 ? "dm.cert.ran_out" : "dm.cert.until"); w.Text(" "); w.On(until); }) : null).Write(ref h);
        }
    }

    private void Ddns(ref Html h, DomainRow r)
    {
        var jobs = r.Ddns!;
        if (jobs.Count == 0) { new Muted(r.Domain.DnsProviderId is null ? "dm.ddns.no_provider" : "dm.ddns.none").Write(ref h); return; }
        foreach (var j in jobs)
        {
            new CardLine(new AddressText(j.FullName),
                new Markup((ref Html w) => { if (j.LastRunAt is { } at) { w.T("dm.ddns.checked"); w.Text(" "); w.Ago(at); } else w.T("ddns.not_run"); }),
                new Markup((ref Html w) => Address(ref w, j))) { Href = canDns ? "/ddns/" + j.Id.ToString("D") : null }.Write(ref h);
        }
        if (r.Jobs > jobs.Count) new MoreLink($"/domains/{r.Domain.Id}#ddns", "dm.ddns.all").Write(ref h);
    }

    /// <summary>The address a job set last as a tag, while all is well with it; else its state in words.</summary>
    private static void Address(ref Html h, DdnsJob j)
    {
        if (!j.Enabled) StateTag.Write(ref h, "hidden", "dd.paused", icon: "pause", even: false);
        else if (j.State == "ok" && j.LastValue is { } value) StateTag.Write(ref h, "ok", text: value, icon: Ic.CheckCircle, even: false);
        else StateTag.Write(ref h, j.State == "new" ? "hidden" : j.State is "uncertain" or "error" ? "warn" : "blocked", "ddns.state." + j.State, icon: j.State == "new" ? Ic.Clock : Ic.Alert, even: false);
    }
}
