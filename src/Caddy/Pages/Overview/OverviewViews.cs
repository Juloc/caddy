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
        var s = view.Status;
        var expiring = s.Certificates.Warning + s.Certificates.Critical;
        string kind, icon;
        if (!s.Reachable || s.Banner is "failed" or "unknown") { kind = "danger"; icon = Ic.Alert; }
        else if (s.Banner == "empty") { kind = "danger"; icon = Ic.Alert; }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind || expiring > 0 || down > 0) { kind = "warn"; var plain = s.PendingChanges == 0 && !s.Drift && !s.ConfigBehind; icon = plain && expiring > 0 ? Ic.Clock : plain && down > 0 ? Ic.Alert : Ic.Refresh; }
        else if (s.LiveRevisionId is null && view.Routes == 0) { kind = "accent"; icon = "spark"; }
        else { kind = "ok"; icon = Ic.CheckCircle; }
        // the words on the left, the step at the right (a phone gives the words what is left of the row)
        var text = new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("grow"u8);
            w.Open(Tag.Strong); Title(ref w, s, expiring); w.Close(Tag.Strong);
            w.Open(Tag.Div); Sub(ref w, s, expiring); w.Close(Tag.Div);
            w.Close(Tag.Div);
            Actions(ref w, s, expiring);
        });
        new Notice(kind, new El(Tag.Div, text).Class("cluster")) { IconName = icon }.Write(ref h);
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

/// <summary>The tile "requests today": the number from memory, the share of errors, the curve of the hours so far and the three busiest hosts. One tile, one live region.</summary>
internal sealed class RequestsTile(TodayNumbers today) : IComponent
{
    public const string Region = "requests";

    public void Write(ref Html h)
    {
        if (today.Requests == 0 && today.Hosts.Count == 0)
        {
            // without data the tile is one line: its title and the sentence that says so
            new Card(null, Tiles.Head(Ic.Activity, "ov.req.title", "/statistics"), new Muted("ov.req.none")).Write(ref h);
            return;
        }
        var number = new Piece((ref Html w) => w.Number((int)Math.Min(today.Requests, int.MaxValue)));
        var label = new Piece((ref Html w) => { if (today.Requests > 0) w.T("ov.req.errors", "pct", Pct(w.Texts, today.ErrorRate)); else w.T("ov.req.none"); });
        var parts = new List<IComponent> { Tiles.Head(Ic.Activity, "ov.req.title", "/statistics"), new NumberTrio(new TrioItem(number, label)) };
        // no chart without data (UI-29): the sentence under the number says it
        var so = HoursSoFar(today.Hours, h.Context.Now);
        if (so.Any(static v => v > 0)) parts.Add(new Spark(so) { Min = 0 });
        if (today.Hosts.Count > 0)
            parts.Add(new RowList([.. today.Hosts.Select(static host => (IComponent)new Base.Ui.ListRow(null, new MonoText(host.Host), null, new Piece((ref Html w) => w.Number((int)Math.Min(host.Requests, int.MaxValue)))))]));
        new Card(null, [.. parts]).Write(ref h);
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

/// <summary>The head of a tile, for all four: its icon and title, and the one link to the page it stands for.</summary>
internal static class Tiles
{
    public static IComponent Head(string icon, string titleKey, string href) =>
        new El(Tag.Div,
            new El(Tag.Div, new Icon(icon), new BlockTitle(new T(titleKey))).Class("line"),
            new LinkButton(href, titleKey, ButtonKind.Quiet) { IconName = Ic.Right, IconOnly = true }).Class("line").Class("between");
}

/// <summary>The three tiles that come from PostgreSQL: protection, certificates and DDNS. One live region (<c>tiles</c>); the grid of the page lays them out beside the tile of the requests.</summary>
internal sealed class DataTiles(OverviewData data) : IComponent
{
    public const string Region = "tiles";

    public void Write(ref Html h)
    {
        Protection(ref h);
        Certificates(ref h);
        Ddns(ref h);
    }

    private void Protection(ref Html h)
    {
        var number = new Piece((ref Html w) => w.Number(data.TurnedAway));
        var label = new Piece((ref Html w) => { w.T("ov.prot.limited"); w.Text(" · "); w.Plural("ov.prot.active", data.ActiveBlocks); });
        var parts = new List<IComponent> { Tiles.Head(Ic.Shield, "ov.prot.title", "/protection"), new NumberTrio(new TrioItem(number, label)) };
        var turned = HoursSoFar(data.TurnedAwayHours, h.Context.Now);
        if (turned.Any(static v => v > 0)) parts.Add(new Spark(turned) { Min = 0, Tone = "danger" });     // no chart without data (UI-29)
        if (data.LastBlocks.Count == 0) parts.Add(new Muted("ov.prot.none"));
        else parts.Add(new RowList([.. data.LastBlocks.Select(static b => (IComponent)new Base.Ui.ListRow(null, new MonoText(b.Address),
            new Piece((ref Html w) => ProtectionWords.Why(ref w, b.Source, b.Rule, b.RuleNumbers ?? [], b.Reason)),
            new Piece((ref Html w) => TimeLeft(ref w, b.ExpiresAt))))]));
        new Card(null, [.. parts]).Write(ref h);
    }

    private static double[] HoursSoFar(IReadOnlyList<int> hours, DateTimeOffset now)
    {
        var n = Math.Min(hours.Count, now.UtcDateTime.Hour + 1);
        var values = new double[n];
        for (var i = 0; i < n; i++) values[i] = hours[i];
        return values;
    }

    /// <summary>"23 min left": the time until the end of a block in the smallest unit that says it ("no end" for a block for ever).</summary>
    private static void TimeLeft(ref Html h, DateTimeOffset until)
    {
        if (until.Year >= 9999) { h.T("pr.no_end"); return; }
        var minutes = (int)Math.Max(0, Math.Round((until - h.Context.Now).TotalMinutes));
        new LateText(null, Fill(h.Texts, "ov.left", "v", Duration(h.Texts, minutes))).Write(ref h);
    }

    /// <summary>The text of a key with one value put in (the words of a tag, which takes a ready text).</summary>
    private static string Fill(TextSet texts, string key, string name, string value) =>
        System.Text.Encoding.UTF8.GetString(texts.Get(key)).Replace("{" + name + "}", value, StringComparison.Ordinal);

    private static string Duration(TextSet texts, int minutes)
    {
        var (key, n) = minutes < 60 ? ("dur.min", minutes) : minutes < 1440 ? ("dur.hour", (int)Math.Round(minutes / 60.0)) : ("dur.day", (int)Math.Round(minutes / 1440.0));
        return System.Text.Encoding.UTF8.GetString(texts.Get(key)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private void Certificates(ref Html h)
    {
        var total = data.CertsDelivered + data.CertsMissing;
        var soon = data.CertsExpiring > 0;
        var number = new Piece((ref Html w) => w.Number(data.CertsDelivered));
        var label = new Piece((ref Html w) =>
        {
            if (total == 0) w.T("ov.cert.none");
            else if (soon) w.T("ov.cert.expiring", ("n", data.CertsExpiring));
            else if (data.CertsMissing > 0) w.T("ov.cert.missing", ("n", data.CertsMissing));
            else w.T("ov.cert.all_valid");
        });
        var parts = new List<IComponent> { Tiles.Head(Ic.Lock, "ov.cert.title", "/domains"), new NumberTrio(new TrioItem(number, label)) };
        if (data.CertsNext.Count == 0) parts.Add(new Muted(total > 0 ? "ov.cert.waiting" : "ov.cert.none"));
        else parts.Add(new RowList([.. data.CertsNext.Select(static c => (IComponent)new Base.Ui.ListRow(null, new MonoText(c.Subject), null,
            new Piece((ref Html w) =>
            {
                // a certificate that runs out is a tag in the warm tone, one that has run out in the red one: the words say it, the colour only helps
                var warn = c.State is CertificateRules.Warning or CertificateRules.Critical;
                if (c.State == CertificateRules.Expired) Badge.Danger("ov.cert.expired").Write(ref w);
                else if (c.NotAfter is { } until)
                {
                    var words = Fill(w.Texts, "ov.cert.until", "date", DateText(w.Texts, until));
                    if (warn) Badge.OfText(words, BadgeKind.Gone).Write(ref w); else w.Text(words);
                }
            })))]));
        new Card(null, [.. parts]).Write(ref h);
    }

    private static string DateText(TextSet texts, DateTimeOffset at)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Date(b, at, TimeZoneInfo.Utc, texts.Format)]);
    }

    private void Ddns(ref Html h)
    {
        var trouble = data.JobsTrouble > 0;
        var number = new Piece((ref Html w) =>
        {
            var key = data.Jobs.Count == 0 ? "ov.ddns.none" : "ddns.state." + data.Jobs[0].State;
            if (trouble) new LateText(key).Write(ref w); else w.T(key);
        });
        var label = new Piece((ref Html w) =>
        {
            if (data.Jobs.Count == 0) w.T("ov.ddns.setup");
            else { w.Text(data.Jobs[0].FullName); if (data.Jobs[0].LastValue is { Length: > 0 } v) { w.Text(" · "); w.Text(v); } }
        });
        var parts = new List<IComponent> { Tiles.Head(Ic.Refresh, "ov.ddns.title", "/domains"), new NumberTrio(new TrioItem(number, label)) };
        // the headline above is the state and the first job; the rest is behind the tile's own link, with the number of jobs
        if (data.Jobs.Count == 0 || data.JobsTotal > 1)
            parts.Add(new Muted(new Piece((ref Html w) => { if (data.Jobs.Count > 0) w.Plural("dp.jobs", data.JobsTotal); else w.T("ov.ddns.setup"); })));
        new Card(null, [.. parts]).Write(ref h);
    }
}
