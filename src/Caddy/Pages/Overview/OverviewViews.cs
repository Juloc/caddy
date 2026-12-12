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
        h.Use("p/OverviewPage.css");
        var s = view.Status;
        var expiring = s.Certificates.Warning + s.Certificates.Critical;
        string kind, icon;
        h.Open(Tag.Section); h.Class("ov-head"u8);
        if (!s.Reachable || s.Banner is "failed" or "unknown") { kind = "fault"; icon = Ic.Alert; }
        else if (s.Banner == "empty") { kind = "fault"; icon = Ic.Alert; }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind || expiring > 0 || down > 0) { kind = "wait"; var plain = s.PendingChanges == 0 && !s.Drift && !s.ConfigBehind; icon = plain && expiring > 0 ? Ic.Clock : plain && down > 0 ? Ic.Alert : Ic.Refresh; }
        else if (s.LiveRevisionId is null && view.Routes == 0) { kind = "new"; icon = "spark"; }
        else { kind = "ok"; icon = Ic.CheckCircle; }
        h.Class(kind); h.Set(Attr.AriaLive, "polite");
        h.Open(Tag.Span); h.Class("ov-head-mark"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("ov-head-text"u8);
        h.Open(Tag.Strong); Title(ref h, s, expiring); h.Close(Tag.Strong);
        h.Open(Tag.Span); Sub(ref h, s, expiring); h.Close(Tag.Span);
        h.Close(Tag.Div);
        Actions(ref h, s, expiring);
        h.Close(Tag.Section);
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
        h.Open(Tag.Div); h.Class("ov-head-actions"u8);
        if (fault)
        {
            new PostButton("/overview/recheck", "ov.recheck") { Kind = ButtonKind.Tonal, Mini = false }.Write(ref h);
            if (s.LiveRevisionId is { } live && canApply) { h.Open(Tag.A); h.Class("btn"u8); h.Class("dgo"u8); h.SetUrl(Attr.Href, "/apply/back/", live); h.T("ov.rollback"); h.Close(Tag.A); }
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
        h.Use("p/OverviewPage.css");
        OverviewTile.Begin(ref h, "req", "/statistics", "ov.req.title", "activity");
        h.Open(Tag.Div); h.Class("ov-figure"u8);
        h.Open(Tag.Div); h.Class("ov-figure-text"u8);
        h.Open(Tag.Strong); h.Class("ov-n"u8); h.Number((int)Math.Min(today.Requests, int.MaxValue)); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("ov-sub"u8);
        if (today.Requests > 0) h.T("ov.req.errors", "pct", Pct(h.Texts, today.ErrorRate)); else h.T("ov.req.none");
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        // no chart without data (UI-29): the sentence under the number says it
        var so = HoursSoFar(today.Hours, h.Context.Now);
        if (so.Any(static v => v > 0)) new Spark(so) { Min = 0 }.Write(ref h);
        h.Close(Tag.Div);
        OverviewTile.EndTop(ref h);
        h.Open(Tag.Ul); h.Class("ov-list"u8);
        if (today.Hosts.Count == 0) OverviewTile.Empty(ref h, "ov.req.no_hosts");
        foreach (var host in today.Hosts)
        {
            h.Open(Tag.Li); h.Class("ov-row"u8);
            h.Open(Tag.Span); h.Class("ov-row-main"u8); h.Class("mono"u8); h.Text(host.Host); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-end"u8); h.Number((int)Math.Min(host.Requests, int.MaxValue)); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        OverviewTile.End(ref h);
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

/// <summary>The three tiles that come from PostgreSQL: protection, certificates and DDNS. One live region (<c>tiles</c>); the grid of the page lays them out beside the tile of the requests.</summary>
internal sealed class DataTiles(OverviewData data) : IComponent
{
    public const string Region = "tiles";

    public void Write(ref Html h)
    {
        h.Use("p/OverviewPage.css");
        Protection(ref h);
        Certificates(ref h);
        Ddns(ref h);
    }

    private void Protection(ref Html h)
    {
        OverviewTile.Begin(ref h, "prot", "/protection", "ov.prot.title", Ic.Shield);
        h.Open(Tag.Div); h.Class("ov-figure"u8);
        h.Open(Tag.Div); h.Class("ov-figure-text"u8);
        h.Open(Tag.Strong); h.Class("ov-n"u8); h.Number(data.TurnedAway); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("ov-sub"u8); h.T("ov.prot.limited"); h.Text(" · "); h.Plural("ov.prot.active", data.ActiveBlocks); h.Close(Tag.Span);
        h.Close(Tag.Div);
        var turned = HoursSoFar(data.TurnedAwayHours, h.Context.Now);
        if (turned.Any(static v => v > 0)) new Spark(turned) { Min = 0, Tone = "danger" }.Write(ref h);     // no chart without data (UI-29)
        h.Close(Tag.Div);
        OverviewTile.EndTop(ref h);
        h.Open(Tag.Ul); h.Class("ov-list"u8);
        if (data.LastBlocks.Count == 0) OverviewTile.Empty(ref h, "ov.prot.none");
        foreach (var b in data.LastBlocks)
        {
            h.Open(Tag.Li); h.Class("ov-row"u8); h.Class("turned"u8);
            h.Open(Tag.Span); h.Class("ov-row-main"u8);
            h.Open(Tag.Span); h.Class("mono"u8); h.Text(b.Address); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-sub"u8); ProtectionWords.Why(ref h, b.Source, b.Rule, b.RuleNumbers ?? [], b.Reason); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-end"u8); h.Class("left"u8); TimeLeft(ref h, b.ExpiresAt); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        OverviewTile.End(ref h, link: false);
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
        h.T("ov.left", "v", Duration(h.Texts, minutes));
    }

    private static string Duration(TextSet texts, int minutes)
    {
        var (key, n) = minutes < 60 ? ("dur.min", minutes) : minutes < 1440 ? ("dur.hour", (int)Math.Round(minutes / 60.0)) : ("dur.day", (int)Math.Round(minutes / 1440.0));
        return System.Text.Encoding.UTF8.GetString(texts.Get(key)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private void Certificates(ref Html h)
    {
        var soon = data.CertsExpiring > 0;
        OverviewTile.Begin(ref h, "cert" + (soon ? " warn" : ""), "/domains", "ov.cert.title", Ic.Lock);
        h.Open(Tag.Div); h.Class("ov-figure"u8);
        h.Open(Tag.Div); h.Class("ov-figure-text"u8);
        h.Open(Tag.Strong); h.Class("ov-n"u8); h.Number(data.CertsDelivered); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("ov-sub"u8);
        var total = data.CertsDelivered + data.CertsMissing;
        if (total == 0) h.T("ov.cert.none");
        else if (soon) h.T("ov.cert.expiring", ("n", data.CertsExpiring));
        else if (data.CertsMissing > 0) h.T("ov.cert.missing", ("n", data.CertsMissing));
        else h.T("ov.cert.all_valid");
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        OverviewTile.EndTop(ref h);
        h.Open(Tag.Ul); h.Class("ov-list"u8);
        if (data.CertsNext.Count == 0) OverviewTile.Empty(ref h, total > 0 ? "ov.cert.waiting" : "ov.cert.none");
        foreach (var c in data.CertsNext)
        {
            var warn = c.State is CertificateRules.Warning or CertificateRules.Critical or CertificateRules.Expired;
            h.Open(Tag.Li); h.Class("ov-row"u8); if (warn) h.Class("warn"u8);
            h.Open(Tag.Span); h.Class("ov-row-main"u8); h.Class("mono"u8); h.Text(c.Subject); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-end"u8);
            if (c.State == CertificateRules.Expired) h.T("ov.cert.expired");
            else if (c.NotAfter is { } until) h.T("ov.cert.until", "date", DateText(h.Texts, until));
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        OverviewTile.End(ref h);
    }

    private static string DateText(TextSet texts, DateTimeOffset at)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Date(b, at, TimeZoneInfo.Utc, texts.Format)]);
    }

    private void Ddns(ref Html h)
    {
        var bad = data.JobsTrouble > 0;
        OverviewTile.Begin(ref h, "ddns" + (bad ? " bad" : ""), "/domains", "ov.ddns.title", Ic.Refresh);
        h.Open(Tag.Div); h.Class("ov-figure"u8);
        h.Open(Tag.Div); h.Class("ov-figure-text"u8);
        h.Open(Tag.Strong); h.Class("ov-state"u8);
        if (data.Jobs.Count == 0) h.T("ov.ddns.none"); else h.T("ddns.state." + data.Jobs[0].State);
        h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("ov-sub"u8);
        if (data.Jobs.Count == 0) h.T("ov.ddns.setup");
        else { h.Text(data.Jobs[0].FullName); if (data.Jobs[0].LastValue is { Length: > 0 } v) { h.Text(" · "); h.Text(v); } }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        OverviewTile.EndTop(ref h);
        h.Open(Tag.Ul); h.Class("ov-list"u8);
        if (data.Jobs.Count == 0) OverviewTile.Empty(ref h, "ov.ddns.none");
        foreach (var j in data.Jobs)
        {
            var trouble = OverviewData.InTrouble(j.State);
            h.Open(Tag.Li); h.Class("ov-row"u8); if (trouble) h.Class("bad"u8);
            h.Open(Tag.Span); h.Class("ov-row-main"u8);
            h.Open(Tag.Span); h.Class("mono"u8); h.Text(j.FullName); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-sub"u8);
            if (j.LastRunAt is { } at) { h.T("ov.ddns.checked", "ago", ""); h.Ago(at); } else h.T("ddns.not_run");
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ov-row-end"u8); h.Text(j.LastValue is { Length: > 0 } last ? last : "–"); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        OverviewTile.End(ref h);
    }
}

/// <summary>The markup of a tile of the overview: the card, its top of one fixed height (so the lists start on one line in all four), and its list.</summary>
internal static class OverviewTile
{
    public static void Begin(ref Html h, string classes, string href, string titleKey, string icon, bool link = true)
    {
        h.Open(link ? Tag.A : Tag.Section); h.Class("panel"u8); h.Class("ov-tile"u8);
        foreach (var c in classes.Split(' ')) h.Class(c);
        if (link) h.Set(Attr.Href, href);
        h.Open(Tag.Div); h.Class("ov-top"u8);
        h.Open(Tag.Div); h.Class("ov-title"u8);
        h.Open(Tag.Span); h.Class("ov-title-icon"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.Span); h.T(titleKey); h.Close(Tag.Span);
        if (link) Icon.Write(ref h, Ic.Right);
        h.Close(Tag.Div);
    }

    public static void EndTop(ref Html h) => h.Close(Tag.Div);

    public static void End(ref Html h, bool link = true) => h.Close(link ? Tag.A : Tag.Section);

    public static void Empty(ref Html h, string key) { h.Open(Tag.Li); h.Class("ov-empty"u8); h.T(key); h.Close(Tag.Li); }
}
