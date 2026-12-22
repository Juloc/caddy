using System.Globalization;
using Base.Ui;
using Caddy.Live;
using Caddy.Proxy;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// The head of the overview: one line that says what the proxy does (running, something waits, a fault, empty, ready), with the one step that belongs to it. It has the same height in every state, so what lies below does not move when the state changes
/// (SHELL-02); on a phone the buttons wrap under the text. Written by the page (when the proxy's status is at hand) and by the part that arrives after it (when it is not), and again by the part when the live channel says it changed.
/// </summary>
internal sealed class OverviewHead(ProxyLiveView view, bool canApply, int down = 0) : IComponent
{
    public const string Region = "head";

    private readonly record struct Model(string Kind, string Icon, Action<Html> Title, Action<Html> Sub, string[] Buttons);

    public void Write(ref Html h)
    {
        var s = view.Status with { PendingChanges = 0 };     // what waits for an apply is the page's action "Review changes (n)", not the head's news (the owner)
        const int expiring = 0;     // running-out certificates are the orange certificate tile, not a box in the head (the owner, 22 Dec)
        string kind, icon;
        if (!s.Reachable || s.Banner is "failed" or "unknown") { kind = "danger"; icon = Ic.Alert; }
        else if (s.Banner == "empty") { kind = "danger"; icon = Ic.Alert; }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind || expiring > 0 || down > 0) { kind = "warn"; var plain = s.PendingChanges == 0 && !s.Drift && !s.ConfigBehind; icon = plain && expiring > 0 ? Ic.Clock : plain && down > 0 ? Ic.Alert : Ic.Refresh; }
        else if (s.LiveRevisionId is null && view.Routes == 0) { kind = "accent"; icon = "spark"; }
        else { kind = "ok"; icon = Ic.CheckCircle; }
        var text = new Piece((ref Html w) =>
        {
            w.Open(Tag.Strong); Title(ref w, s, expiring); w.Close(Tag.Strong);
            w.Open(Tag.Div); Sub(ref w, s, expiring); w.Close(Tag.Div);
        });
        // one line: the words at the left, the one step at the right
        new Notice(kind, new El(Tag.Div, new El(Tag.Div, text).Class("grow"), new Piece((ref Html w) => Actions(ref w, s, expiring))).Class("line")) { IconName = icon }.Write(ref h);
    }

    private void Title(ref Html h, ProxyStatus s, int expiring)
    {
        if (!s.Reachable) h.T("ov.fault");
        else if (s.Banner == "failed") h.T("ov.failed");
        else if (s.Banner == "unknown") h.T("ov.unknown");
        else if (s.Banner == "empty") h.T("ov.empty");
        else if (s.PendingChanges > 0) h.Plural("ov.pending", s.PendingChanges);
        else if (s.Drift) h.T("ov.drift");
        else if (s.ConfigBehind) h.T("ov.config_behind");
        else if (expiring > 0) h.Plural("ov.expiring", expiring);
        else if (down > 0) h.Plural("ov.down", down);
        else if (s.LiveRevisionId is null && view.Routes == 0) h.T("ov.ready");
        else h.T("ov.ok");
    }

    private void Sub(ref Html h, ProxyStatus s, int expiring)
    {
        var fault = !s.Reachable || s.Banner is "failed" or "unknown";
        if (fault) { if (s.AppliedAt is { } good) h.T("ov.last_good", "time", RevisionFeed.Time(h.Texts, good)); return; }
        // a target that does not answer is a line of its own in the head (it is the title when nothing else is)
        var title = s.PendingChanges > 0 || s.Drift || s.ConfigBehind || expiring > 0;
        if (down > 0 && title) { h.Plural("ov.down", down); h.Text(" · "); }
        if (s.Banner == "empty") { h.T("ov.empty.sub"); return; }
        if (s.LiveRevisionId is null && view.Routes == 0 && s.PendingChanges == 0 && !s.Drift && !s.ConfigBehind && expiring == 0) { h.T("ov.no_route"); return; }
        if (expiring > 0 && (s.PendingChanges > 0 || s.Drift || s.ConfigBehind)) { h.Plural("ov.expiring", expiring); return; }
        if (s.ConfigBehind && s.PendingChanges == 0 && !s.Drift) { h.T("ov.config_behind.sub"); return; }
        var wrote = false;
        if (s.AppliedAt is { } at) { h.T("ov.applied", "time", RevisionFeed.Time(h.Texts, at)); wrote = true; }
        if (wrote) h.Text(" · ");
        h.Plural("ov.routes", view.Routes);
        if (view.AppRoutes > 0) { h.Text(" · "); h.T("ov.from_apps", ("n", view.AppRoutes)); }
        h.Text(" · "); h.Plural("ov.domains", view.Domains);
    }

    private void Actions(ref Html h, ProxyStatus s, int expiring)
    {
        var fault = !s.Reachable || s.Banner is "failed" or "unknown";
        if (!fault && s.Banner != "empty" && s.PendingChanges == 0 && !s.Drift && !s.ConfigBehind && expiring == 0 && down == 0) return;
        h.Open(Tag.Div); h.Class("cluster"u8);
        if (fault)
        {
            new PostButton("/overview/recheck", "ov.recheck") { Kind = ButtonKind.Tonal, Mini = false }.Write(ref h);
            if (s.LiveRevisionId is { } live && canApply) new LinkButton("/apply/back/" + live.ToString("D"), "ov.rollback", ButtonKind.Quiet).Write(ref h);
        }
        else if (s.Banner == "empty") { if (canApply) new LinkButton("/apply", "ov.restore", ButtonKind.Primary) { IconName = Ic.Check }.Write(ref h); }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind) { if (canApply) new LinkButton("/apply", "ov.apply", ButtonKind.Primary).Write(ref h); }
        else if (expiring > 0) new LinkButton("/certificates", "ov.certs", ButtonKind.Primary).Write(ref h);
        else new LinkButton("/routes?f=down", "ov.down_show", ButtonKind.Primary).Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The day so far: the requests of every hour as a chart. From memory, one live region; the number of the day stands in the strip above.</summary>
internal sealed class TodayChart(TodayNumbers today) : IComponent
{
    public const string Region = "requests";

    public void Write(ref Html h)
    {
        var so = HoursSoFar(today.Hours, h.Context.Now);
        if (so.Length > 2) so = so[..^1];     // the hour that runs is not over: it would always look like a fall
        // no chart without data (UI-29): the sentence says it; one hour alone is no curve
        if (so.Length > 1 && so.Any(static v => v > 0))
        {
            var texts = h.Texts;
            var day = new DateTimeOffset(h.Context.Now.UtcDateTime.Date, TimeSpan.Zero);
            var points = new ChartPoint[so.Length];
            for (var i = 0; i < so.Length; i++)
            {
                var label = TimeZoneInfo.ConvertTime(day.AddHours(i), h.Context.Zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                points[i] = new ChartPoint(label, [so[i]], label);
            }
            new Chart("ov-chart", [new ChartSeries(System.Text.Encoding.UTF8.GetString(texts.Get("ov.req.series")))], points) { TitleKey = "ov.req.title", Height = 400 }.Write(ref h);
        }
        else new Card("ov.req.title", new Muted("ov.req.none")).Write(ref h);
    }

    /// <summary>The share of errors as the number of a text ("3,5"): one decimal below ten percent, none above.</summary>
    internal static string Pct(TextSet texts, double rate)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        var value = rate * 100;
        return new string(b[..Format.Number(b, value, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]);
    }

    /// <summary>The hours of the day up to the one it is now (the hours to come hold nothing): the curve is of the day so far.</summary>
    internal static double[] HoursSoFar(IReadOnlyList<long> hours, DateTimeOffset now)
    {
        var n = Math.Min(hours.Count, now.UtcDateTime.Hour + 1);
        var values = new double[n];
        for (var i = 0; i < n; i++) values[i] = hours[i];
        return values;
    }
}

/// <summary>The busiest hosts of the day, short lines beside the chart: the same region and the same memory as the chart.</summary>
internal sealed class TodayHosts(TodayNumbers today) : IComponent
{
    public void Write(ref Html h)
    {
        if (today.Hosts.Count == 0) return;
        new El(Tag.Div, new BlockTitle(new T("ov.req.hosts")), new ValuesBox([.. today.Hosts.Select(static host => new ValueLine(new AddressText(host.Host), new Piece((ref Html w) => w.Number((int)Math.Min(host.Requests, int.MaxValue)))))])).Class("stack").Class("s").Write(ref h);
    }
}

/// <summary>The four numbers of the day in one strip, each a link to its page: requests, refused, certificates, DDNS. What is wrong is the number and its words; the pages behind them have the rest.</summary>
internal sealed class OverviewNumbers(OverviewData data, TodayNumbers today) : IComponent
{
    public const string Region = "tiles";

    public void Write(ref Html h)
    {
        var t = h.Texts;
        var certs = data.CertsDelivered + data.CertsMissing;
        var certWords = certs == 0 ? Say(t, "ov.cert.none") : data.CertsExpiring > 0 ? Fill(t, "ov.cert.expiring", "n", data.CertsExpiring) : data.CertsMissing > 0 ? Fill(t, "ov.cert.missing", "n", data.CertsMissing) : Say(t, "ov.cert.all_valid");
        var jobWords = data.Jobs.Count == 0 ? Say(t, "ov.ddns.setup") : data.JobsTrouble > 0 ? Fill(t, "ov.ddns.trouble", "n", data.JobsTrouble) : Say(t, "ov.ddns.ok");
        new NumberStrip("ov.numbers",
            new NumberBox(Ic.Activity, (int)Math.Min(today.Requests, int.MaxValue), "ov.req.title", "/statistics") { Tone = today.Requests == 0 || today.ErrorRate < 0.02 ? "info" : today.ErrorRate < 0.05 ? "warn" : "danger", Sub = today.Requests > 0 ? Say(t, "ov.req.errors").Replace("{pct}", TodayChart.Pct(t, today.ErrorRate), StringComparison.Ordinal) : Say(t, "ov.req.none") },
            new NumberBox(Ic.Shield, data.TurnedAway, "ov.prot.number", "/protection") { Tone = "accent", Sub = Fill(t, data.ActiveBlocks == 1 ? "ov.prot.active.one" : "ov.prot.active.other", "n", data.ActiveBlocks) },
            new NumberBox(Ic.Lock, data.CertsDelivered, "ov.cert.title", "/certificates") { Tone = data.CertsExpiring > 0 || data.CertsMissing > 0 ? "warn" : "ok", Sub = certWords },
            new NumberBox(Ic.Refresh, data.JobsTotal, "ov.ddns.number", "/domains") { Tone = data.JobsTrouble > 0 ? "danger" : "ok", Sub = jobWords }) { Many = true }.Write(ref h);     // the same coloured tiles as the statistics and the protection (the owner)
    }

    private static string Say(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    private static string Fill(TextSet texts, string key, string name, int value) => Say(texts, key).Replace("{" + name + "}", value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
