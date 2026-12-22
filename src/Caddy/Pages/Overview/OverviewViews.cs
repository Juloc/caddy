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
        if (kind is "ok" or "accent") return;     // all is well: the page says nothing about the proxy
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

/// <summary>
/// The four cards of the overview, two by two on a wide screen and one under the other on a phone, equal in height in a row: requests today, protection, certificates, DDNS. Each has its number and words, what stands behind the number and, in its head,
/// the way to its page.
/// </summary>
internal sealed class OverviewCards(OverviewData data, TodayNumbers today, TodayNumbers? last24) : IComponent
{
    public const string Requests = "requests", Tiles = "tiles";

    public static IComponent Regions(OverviewData data, TodayNumbers today, TodayNumbers? last24) => new LiveRegion(Requests, "/overview/requests", CaddyLive.OverviewPath, Inner(data, today, last24));

    public static IComponent Inner(OverviewData data, TodayNumbers today, TodayNumbers? last24) => new LiveRegion(Tiles, "/overview/tiles", CaddyLive.OverviewPath, new OverviewCards(data, today, last24));

    /// <summary>The last 24 hours from the statistics, asked only while the day has no request yet; null for a person who may not read the statistics.</summary>
    public static async ValueTask<TodayNumbers?> Last24(PageContext c, ReadStats stats, TodayNumbers today)
    {
        if (today.Requests > 0 || !c.Allows("stats.read")) return null;
        if (await c.Run(stats, new StatsIn("24h", null, true, false)) is not { Ok: true } view) return null;
        var v = view.Value;
        return new TodayNumbers(v.Totals.Requests, v.Totals.ErrorRate, [.. v.Series.Select(static x => x.Requests)], [.. v.Hosts.Take(3).Select(static x => new TodayCounters.HostCount(x.Host, x.Requests, x.Errors))]);
    }

    public void Write(ref Html h)
    {
        var t = h.Texts;
        var now = h.Context.Now;
        new El(Tag.Div,
            new PanelRow((1, RequestsCard(t, now)), (1, ProtectionCard(t, now))),
            new PanelRow((1, CertsCard(t)), (1, DdnsCard(t)))).Class("fb-stack").Write(ref h);     // the gap of the two rows is the gap inside a row
    }

    // the title and the way to the page stand inside the card: a head of the card itself would add a margin above every card
    private static Card Card(string titleKey, string href, params IComponent[] children) =>
        new(null, [new El(Tag.Div, new El(Tag.H2, new T(titleKey)).Class("ct").Class("grow"), new LinkButton(href, "rt.open", ButtonKind.Quiet) { IconName = Ic.Right, IconOnly = true, Mini = true }).Class("line"), .. children]);

    private Card RequestsCard(TextSet t, DateTimeOffset now)
    {
        // a day without a request yet shows the last 24 hours; with none there either, one calm line
        var day = today.Requests == 0 && last24 is { Requests: > 0 } ? last24 : null;
        var shown = day ?? today;
        var title = day is null ? "ov.req.title" : "ov.req.title24";
        if (shown.Requests == 0) return Card(title, "/statistics", new Muted(last24 is null ? "ov.req.none" : "ov.req.none24"));
        var words = Say(t, "ov.req.errors").Replace("{pct}", Pct(t, shown.ErrorRate), StringComparison.Ordinal);
        var parts = new List<IComponent> { new NumberTrio(new TrioItem(new Text(StatsViewBody.Number(t, shown.Requests)), new Text(words))) };
        var hours = day is null ? HoursSoFar(today.Hours, now) : [.. day.Hours.Select(static x => (double)x)];
        if (hours.Length > 2) hours = hours[..^1];     // the hour that runs is not over: it would always look like a fall
        if (hours.Length > 1 && hours.Any(static v => v > 0)) parts.Add(new Spark(hours) { LabelKey = "ov.req.series" });
        if (shown.Hosts.Count > 0) parts.Add(new RowList([.. shown.Hosts.Take(3).Select(host => new ListRow(null, new AddressText(host.Host), null, new Text(StatsViewBody.Number(t, host.Requests))))]));
        return Card(title, "/statistics", [.. parts]);
    }

    private Card ProtectionCard(TextSet t, DateTimeOffset now)
    {
        var parts = new List<IComponent>
        {
            new NumberTrio(
                new TrioItem(new Text(StatsViewBody.Number(t, data.ActiveBlocks)), new T("pr.n.active")),
                new TrioItem(new Text(StatsViewBody.Number(t, data.TurnedAway)), new T("ov.prot.limited"))),
        };
        if (data.LastBlocks.Count == 0) parts.Add(new Muted("ov.prot.none"));
        else parts.Add(new RowList([.. data.LastBlocks.Select(b => (IComponent)new ListRow(null, new MonoText(b.Address),
            new Markup((ref Html w) => ProtectionWords.Why(ref w, b.Source, b.Rule, b.RuleNumbers ?? [], b.Reason)),
            new Markup((ref Html w) => Left(ref w, b.ExpiresAt, now))))]));
        return Card("ov.prot.title", "/protection", [.. parts]);
    }

    private static void Left(ref Html h, DateTimeOffset until, DateTimeOffset now)
    {
        if (ProtectionWords.Forever(until)) { h.T("pr.no_end"); return; }
        var span = until - now;
        var m = Math.Max(1, (int)Math.Round(span.TotalMinutes));
        var hours = (int)Math.Round(m / 60.0);
        var (key, n) = m < 60 ? ("pr.u.min", m) : hours < 48 ? ("pr.u.hour", hours) : ("pr.u.day", (int)Math.Round(hours / 24.0));
        h.T("ov.left", ("v", Fill(h.Texts, key, "n", n)));
    }

    private Card CertsCard(TextSet t)
    {
        var total = data.CertsDelivered + data.CertsMissing;
        var words = total == 0 ? Say(t, "ov.cert.none") : data.CertsExpiring > 0 ? Fill(t, "ov.cert.expiring", "n", data.CertsExpiring) : data.CertsMissing > 0 ? Fill(t, "ov.cert.missing", "n", data.CertsMissing) : Say(t, "ov.cert.all_valid");
        var warn = data.CertsExpiring > 0;
        var parts = new List<IComponent> { new NumberTrio(new TrioItem(new Text(StatsViewBody.Number(t, data.CertsDelivered)), new Text(warn ? "" : words))) };     // a running-out count is the tag alone
        if (warn) parts.Add(new El(Tag.Div, Badge.OfText(words, BadgeKind.Gone)).Class("cluster"));
        if (data.CertsNext.Count > 0) parts.Add(new RowList([.. data.CertsNext.Select(cert => (IComponent)new ListRow(null, new AddressText(cert.Subject), null, new Markup((ref Html w) =>
        {
            if (cert.State == Caddy.Proxy.CertificateRules.Expired) w.T("ov.cert.expired");
            else if (cert.NotAfter is { } end)
            {
                Span<char> b = stackalloc char[Format.BufferSize];
                var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(w.Context.Now, w.Context.Zone).DateTime);
                w.T("ov.cert.until", ("date", new string(b[..Format.ShortDate(b, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, w.Context.Zone).DateTime), today, w.Texts.Format)])));
            }
        })))]));
        return Card("ov.cert.title", "/certificates", [.. parts]);
    }

    private Card DdnsCard(TextSet t)
    {
        var words = data.Jobs.Count == 0 ? Say(t, "ov.ddns.setup") : data.JobsTrouble > 0 ? Fill(t, "ov.ddns.trouble", "n", data.JobsTrouble) : Say(t, "ov.ddns.ok");
        var parts = new List<IComponent> { new NumberTrio(new TrioItem(new Text(StatsViewBody.Number(t, data.JobsTotal)), new Text(words))) };
        if (data.Jobs.Count > 0) parts.Add(new RowList([.. data.Jobs.Select(job => (IComponent)new ListRow(null, new AddressText(job.FullName),
            job.LastRunAt is { } at ? new Markup((ref Html w) => { w.T("ov.ddns.checked", ("ago", "")); w.Ago(at); }) : null,
            Badge.OfText(Say(t, "ddns.state." + job.State), OverviewData.InTrouble(job.State) ? BadgeKind.Danger : job.State == "ok" ? BadgeKind.Ok : BadgeKind.Neutral)))]));
        return Card("ov.ddns.title", "/domains", [.. parts]);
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

    private static string Say(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    private static string Fill(TextSet texts, string key, string name, int value) => Say(texts, key).Replace("{" + name + "}", value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
