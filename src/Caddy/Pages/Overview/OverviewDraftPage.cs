using Base.Service;
using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>Not for the repository: the overview with made-up records, to judge both states with full data (<c>?state=ok|problem</c>).</summary>
[Page("/overview/draft", "proxy.read")]
public sealed class OverviewDraftPage(ReadOverview read, TargetProbes probes) : Page
{
    private OverviewModel _model = null!;

    public override async ValueTask Load(PageContext c)
    {
        // the links of the made-up rows borrow the ids of real rows of this installation, so each button opens something
        var real = await c.Run(read, default(None));
        if (!real.Ok) { c.Fail(real.Error!); return; }
        var routeIds = probes.Routes.Select(r => r.Id).ToList();
        var revisionIds = real.Value.Recent.Select(r => r.Id).ToList();
        var domainIds = real.Value.Jobs.Select(j => j.DomainId).ToList();
        Guid RouteId(int n) => routeIds.Count > 0 ? routeIds[n % routeIds.Count] : Guid.Empty;
        Guid DomainId(int n) => domainIds.Count > 0 ? domainIds[n % domainIds.Count] : Guid.Empty;
        Guid RevisionId(int n) => revisionIds.Count > 0 ? revisionIds[n % revisionIds.Count] : Guid.Empty;
        var problem = c.Query("state") == "problem";
        var now = DateTimeOffset.UtcNow;
        Guid Id(int n) => Guid.Parse($"00000000-0000-7000-8000-{n:x12}");
        var status = new ProxyStatus(true, Id(1), now.AddHours(-0.4), 0, false, "ok", [], new CertificateSummary(0, 0, 0), 0);
        if (problem) status = status with { Certificates = new CertificateSummary(1, 0, 0) };
        var view = new ProxyLiveView(status, 20, 8, false, 4);
        DownRoute[] down = problem
            ? [new(RouteId(0), "fotos.example.com", "192.0.2.21:2283", now.AddMinutes(-23)), new(RouteId(1), "medien.example.com", "192.0.2.30:8096", now.AddHours(-2))]
            : [];
        Revision R(int n, double hours, string actor, params Change[] changes) => new(RevisionId(n), now.AddHours(-hours), null, actor, "", "apply", null, "applied", null, null, "d", now.AddHours(-hours), changes);
        Revision[] recent =
        [
            R(21, 0.4, "Alex Beispiel", new Change("route.added", "rezepte.example.com", [], Id(31))),
            R(23, 3, "Alex Beispiel", new Change("route.changed", "fotos.example.com", ["upstreamPort"], Id(32))),
            new(RevisionId(2), now.AddHours(-7), null, "Automatisch", "", "shield", null, "applied", null, null, "d", now, []),
            R(24, 22, "Sam Beispiel", new Change("domain.added", "example.org", [], Id(33))),
            R(25, 30, "Sam Beispiel", new Change("route.removed", "alt.example.com", [], Id(34))),
            R(26, 49, "Alex Beispiel", new Change("route.disabled", "test.example.com", [], Id(35))),
            R(27, 55, "Alex Beispiel", new Change("route.added", "notizen.example.net", [], Id(36))),
            R(28, 74, "Sam Beispiel", new Change("route.changed", "kamera.example.com", ["upstreamPort"], Id(37))),
            R(29, 96, "Sam Beispiel", new Change("domain.changed", "example.net", ["challenge"], Id(38))),
            R(30, 120, "Alex Beispiel", new Change("route.added", "zeit.example.org", [], Id(39))),
            R(31, 144, "Alex Beispiel", new Change("route.enabled", "drucker.example.com", [], Id(40))),
            R(32, 190, "Sam Beispiel", new Change("route.added", "musik.example.com", [], Id(42))),
        ];
        OverviewCert[] certs = problem
            ? [new("www.example.com", CertificateRules.Warning, now.AddDays(7.1)), new("example.com", CertificateRules.Ok, now.AddDays(41)), new("cloud.example.com", CertificateRules.Ok, now.AddDays(58)), new("fotos.example.com", CertificateRules.Ok, now.AddDays(63)), new("medien.example.com", CertificateRules.Ok, now.AddDays(71))]
            : [new("www.example.com", CertificateRules.Ok, now.AddDays(36)), new("example.com", CertificateRules.Ok, now.AddDays(41)), new("cloud.example.com", CertificateRules.Ok, now.AddDays(58)), new("fotos.example.com", CertificateRules.Ok, now.AddDays(63)), new("medien.example.com", CertificateRules.Ok, now.AddDays(71))];
        OverviewJob[] jobs =
        [
            new("haus.example.com", problem ? "error" : "ok", "203.0.113.5", now.AddMinutes(-4), DomainId(0)),
            new("vpn.example.com", "ok", "203.0.113.5", now.AddMinutes(-4), DomainId(0)),
            new("example.org", "ok", "203.0.113.5", now.AddMinutes(-4), DomainId(0)),
            new("example.net", "ok", "203.0.113.5", now.AddMinutes(-4), DomainId(0)),
            new("kamera.example.com", "ok", "203.0.113.5", now.AddMinutes(-4), DomainId(0)),
        ];
        OverviewBlock[] blocks =
        [
            new(Id(51), "198.51.100.9", "Scanning", now.AddDays(6), "manual", Country: "NL"),
            new(Id(52), "198.51.100.44", "Zu viele Anmeldeversuche", now.AddHours(5), "manual", Country: "US"),
            new(Id(53), "198.51.100.171", "Anfragen auf fremde Pfade", now.AddMinutes(35), "manual", Country: "RU"),
            new(Id(54), "203.0.113.77", "Scanning", now.AddDays(2), "manual", Country: "CN"),
            new(Id(55), "203.0.113.180", "Zu viele Anmeldeversuche", now.AddHours(11), "manual", Country: "BR"),
        ];
        var hour = now.Hour;
        long[] Curve(int scale, int shift) => [.. Enumerable.Range(0, 24).Select(i => i <= hour ? (long)(scale * (1.4 + Math.Sin((i + shift) / 2.6))) + (i * 7 % 11) : 0)];
        var series = new[] { new TodayCounters.HostHours("fotos.example.com", Curve(60, 0)), new TodayCounters.HostHours("cloud.example.com", Curve(44, 3)), new TodayCounters.HostHours("medien.example.com", Curve(28, 6)) };
        var rest = Curve(16, 9);
        var total = new long[24];
        for (var i = 0; i < 24; i++) total[i] = series.Sum(s => s.Hours[i]) + rest[i];
        TodayCounters.HostCount[] hosts = [.. series.Select(s => new TodayCounters.HostCount(s.Host, s.Hours.Sum(), 0)), new("notizen.example.net", rest.Sum() / 2, 0), new("rezepte.example.com", rest.Sum() / 3, 0)];
        var numbers = new TodayNumbers(total.Sum(), problem ? 0.072 : 0.004, total, hosts, series);
        int[] turned = [.. Enumerable.Range(0, 24).Select(i => i <= hour ? (i * 5 % 13) + 2 : 0)];
        var data = new OverviewData(recent, 8, problem ? 1 : 0, 0, 0, certs, jobs, problem ? 1 : 0, 5, 5, 1, turned.Sum(), turned, blocks) { CertsSoon = problem ? [certs[0]] : [] };
        _model = new OverviewModel(new HeadAnswer(view, down, 20), data, numbers, true);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.overview");
        OverviewLayout.Add(page, _model, null);
    }
}
