using System.Buffers;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base.Ui;
using Caddy.Pages;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>The one line under the heading of the overview: for every state its colour, its sentence, its addition and its one button, in both languages; and the second step, which stands under the line.</summary>
public class OverviewStateLineTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 5, 7, TimeSpan.Zero);
    private static readonly Guid Live = Guid.Parse("00000000-0000-7000-8000-000000000001");

    private static string Write(string language, IComponent? c)
    {
        if (c is null) return "";
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Sets[language]);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Plain(string language, IComponent? c) => WebUtility.HtmlDecode(Regex.Replace(Write(language, c), "<[^>]+>", "")).Trim();

    private static ProxyStatus Status(bool reachable = true, string banner = "none", int pending = 0, bool drift = false, bool behind = false, bool live = true) =>
        new(reachable, live ? Live : null, live ? At : null, pending, drift, banner, [], new CertificateSummary(0, 0, 0), 0, behind);

    private static OverviewStateLine Line(ProxyStatus s, int down = 0, int probed = 20, int certs = 8, int expiring = 0, int routes = 20, bool canApply = true, int expired = 0, int trouble = 0) =>
        OverviewStateLine.Of(
            new HeadAnswer(new ProxyLiveView(s, routes, 4, false), [.. Enumerable.Range(0, down).Select(i => new DownRoute(Guid.CreateVersion7(), $"h{i}.example.com", "192.0.2.21:80", At))], probed),
            new OverviewData([], certs, expiring, 0, 0, [], [], trouble, 0, 0, 0, 0, [], []) { CertsExpired = expired }, canApply)!;

    private static void Says(OverviewStateLine line, NoticeKind kind, (string De, string En) title, (string De, string En) detail, string? action, string? second = null)
    {
        Assert.Equal(kind, line.Kind);
        Assert.Equal(title.De, Plain("de", line.Title)); Assert.Equal(title.En, Plain("en", line.Title));
        Assert.Equal(detail.De, Plain("de", line.Detail)); Assert.Equal(detail.En, Plain("en", line.Detail));
        Button(line.Action, action); Button(line.Second, second);
    }

    // the button by its address: a link's href or a form's action
    private static void Button(IComponent? part, string? address)
    {
        if (address is null) { Assert.Null(part); return; }
        Assert.Matches($"(href|action)=\"{Regex.Escape(address)}\"", Write("en", part));
    }

    [Fact]
    public void All_is_well_says_how_much_is_reachable_and_valid_and_has_no_button()
    {
        Says(Line(Status()), NoticeKind.Ok, ("Alles läuft", "Everything is running"), ("20 Routen erreichbar, 8 Zertifikate gültig", "20 routes reachable, 8 certificates valid"), null);
        Says(Line(Status(), probed: 1, certs: 1), NoticeKind.Ok, ("Alles läuft", "Everything is running"), ("1 Route erreichbar, 1 Zertifikat gültig", "1 route reachable, 1 certificate valid"), null);
    }

    [Fact]
    public void A_part_that_is_zero_or_not_known_yet_is_left_out()
    {
        Assert.Equal("8 certificates valid", Plain("en", Line(Status(), probed: 0).Detail));
        Assert.Equal("20 routes reachable", Plain("en", Line(Status(), certs: 0).Detail));
        Assert.Null(Line(Status(), probed: 0, certs: 0).Detail);
        Assert.Null(Line(Status(), down: 2, probed: 2).Detail);                    // none of them answers: the sentence says it
        Assert.Null(OverviewStateLine.Of(new HeadAnswer(null, []), new OverviewData([], 0, 0, 0, 0, [], [], 0, 0, 0, 0, 0, [], []), true));
    }

    [Fact]
    public void Routes_that_do_not_answer_are_red_with_check_again_and_a_certificate_only_when_one_runs_out()
    {
        Says(Line(Status(), down: 2, expiring: 1), NoticeKind.Danger, ("2 Routen antworten nicht", "2 routes do not answer"),
            ("18 von 20 erreichbar, 1 Zertifikat läuft bald ab", "18 of 20 reachable, 1 certificate runs out soon"), "/overview/recheck");
        Says(Line(Status(), down: 1), NoticeKind.Danger, ("1 Route antwortet nicht", "1 route does not answer"), ("19 von 20 erreichbar", "19 of 20 reachable"), "/overview/recheck");
        // what waits stays reachable, under the line
        Says(Line(Status(pending: 1), down: 1), NoticeKind.Danger, ("1 Route antwortet nicht", "1 route does not answer"), ("19 von 20 erreichbar, 1 Änderung wartet", "19 of 20 reachable, 1 change waiting"), "/overview/recheck", "/apply");
    }

    [Fact]
    public void A_proxy_that_does_not_answer_or_whose_last_apply_failed_is_red_with_check_again_and_the_way_back_under_the_line()
    {
        var back = "/apply/back/" + Live.ToString("D");
        var good = ("letzte gute Fassung 1. Dez. 2026, 09:05", Plain("en", new SayAt("ov.last_good", "time", At)));
        Says(Line(Status(reachable: false), down: 2), NoticeKind.Danger, ("Proxy antwortet nicht", "Proxy does not answer"), good, "/overview/recheck", back);
        Says(Line(Status(banner: "failed")), NoticeKind.Danger, ("Letztes Anwenden fehlgeschlagen", "The last apply failed"), good, "/overview/recheck", back);
        Says(Line(Status(banner: "unknown")), NoticeKind.Danger, ("Unklar, was der Proxy ausführt", "Unclear what the proxy runs"), good, "/overview/recheck", back);
        Says(Line(Status(reachable: false, live: false)), NoticeKind.Danger, ("Proxy antwortet nicht", "Proxy does not answer"), ("", ""), "/overview/recheck");
        Assert.Null(Line(Status(banner: "failed"), canApply: false).Second);
    }

    [Fact]
    public void An_empty_proxy_is_red_with_the_way_to_load_its_state_again()
    {
        var line = Line(Status(banner: "empty"));
        Assert.Equal(NoticeKind.Danger, line.Kind); Assert.Equal("Der Proxy läuft ohne Konfiguration", Plain("de", line.Title)); Assert.StartsWith("Er leitet gerade nichts weiter", Plain("de", line.Detail));
        Button(line.Action, "/apply"); Assert.Null(line.Second);
    }

    [Fact]
    public void What_waits_or_runs_out_is_amber_with_the_step_that_belongs_to_it()
    {
        var facts = ("20 Routen erreichbar, 8 Zertifikate gültig", "20 routes reachable, 8 certificates valid");
        Says(Line(Status(pending: 1)), NoticeKind.Warn, ("1 Änderung wartet", "1 change waiting"), facts, "/apply");
        Says(Line(Status(pending: 3)), NoticeKind.Warn, ("3 Änderungen warten", "3 changes waiting"), facts, "/apply");
        Says(Line(Status(drift: true)), NoticeKind.Warn, ("Der Proxy weicht von der letzten Fassung ab", "The proxy differs from the last version"), facts, "/apply");
        Says(Line(Status(behind: true)), NoticeKind.Warn, ("Der Proxy läuft mit einer älteren Form der Konfiguration", "The proxy runs an older form of the configuration"),
            ("Anwenden übernimmt die Neuerung dieser Version, an den Routen ändert sich nichts", "Applying takes over what is new in this version; no route changes"), "/apply");
        Says(Line(Status(), expiring: 2), NoticeKind.Warn, ("2 Zertifikate laufen ab", "2 certificates are running out"), ("20 Routen erreichbar", "20 routes reachable"), null);
        Assert.Null(Line(Status(pending: 1), canApply: false).Action);
    }

    [Fact]
    public void A_certificate_that_has_run_out_is_not_said_to_run_out()
    {
        Says(Line(Status(), expiring: 1, expired: 1), NoticeKind.Warn, ("1 Zertifikat ist abgelaufen", "1 certificate has run out"), ("20 Routen erreichbar", "20 routes reachable"), null);
        Says(Line(Status(), expiring: 3, expired: 2), NoticeKind.Warn, ("2 Zertifikate sind abgelaufen", "2 certificates have run out"), ("20 Routen erreichbar, 1 Zertifikat läuft bald ab", "20 routes reachable, 1 certificate runs out soon"), null);
        Assert.Equal("19 of 20 reachable, 1 certificate has run out", Plain("en", Line(Status(), down: 1, expiring: 1, expired: 1).Detail));
    }

    [Fact]
    public void An_own_address_in_trouble_is_amber_and_never_all_is_well()
    {
        Says(Line(Status(), trouble: 1), NoticeKind.Warn, ("Deine eigene Adresse wird gerade nicht aktuell gehalten", "Your own address is not being kept up to date"), ("20 Routen erreichbar, 8 Zertifikate gültig", "20 routes reachable, 8 certificates valid"), null);
    }

    [Fact]
    public void A_proxy_with_no_route_yet_is_ready()
        => Says(Line(Status(live: false), routes: 0, probed: 0, certs: 0), NoticeKind.Ok, ("Bereit", "Ready"), ("noch keine Route", "no route yet"), null);
}
