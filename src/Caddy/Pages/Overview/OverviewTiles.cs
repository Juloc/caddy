using System.Globalization;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>A card of the overview: the number tile of the base (icon, number, name, curve) with its tag at the right, and under it raised rows that lead on.</summary>
internal static class OverviewCard
{
    public static void Write(ref Html h, string labelKey, NumberBox box, IComponent? tag, double[]? curve, IReadOnlyList<IComponent> rows, string emptyKey) =>
        new RowWell(labelKey, rows)
        {
            Head = new El(Tag.Div,
                new El(Tag.Div, new El(Tag.Div, new NumberStrip(labelKey, box)).Class("g"), tag ?? new Piece(static (ref Html w) => { })).Class("line"),
                curve is null ? new Piece(static (ref Html w) => { }) : new Spark(curve)).Class("stack"),
            OnPhone = 2, InPairs = 3,
            Empty = new Muted(emptyKey),
        }.Write(ref h);

    /// <summary>One row, one line: an icon tile, the name (it ends in dots, the whole name is the tooltip) and the value as a tag.</summary>
    public static ListRow Row(string icon, string name, IComponent tag, string href) => new(new Lead(icon), new El(Tag.Span, new Text(name)).Set(Attr.Title, name), null, tag) { Href = href };
}

/// <summary>The card "requests today": the number, the share of errors, the curve of the hours so far and the busiest hosts.</summary>
internal sealed class RequestsCard(TodayNumbers today) : IComponent
{
    public void Write(ref Html h)
    {
        var errors = Pct(h.Texts, today.ErrorRate);
        IComponent? tag = today.Requests > 0 ? Badge.Of(new Say("ov.req.errors", ("pct", errors)), today.ErrorRate >= 0.05 ? BadgeKind.Danger : BadgeKind.Ok) : null;
        var box = new NumberBox(Ic.Activity, ChartMath.Format(today.Requests, h.Texts.Language), "ov.req.title", "/statistics")
        {
            ShowIcon = true,
        };
        var language = h.Texts.Language;
        var rows = today.Hosts.Select(host => (IComponent)OverviewCard.Row(Ic.Globe, host.Host,
            Badge.OfText(ChartMath.Format(host.Requests, language), BadgeKind.Info), "/statistics?host=" + Uri.EscapeDataString(host.Host))).ToList();
        OverviewCard.Write(ref h, "ov.req.title", box, tag, HoursSoFar(today.Hours, h.Context.Now) is { } so && so.Any(static v => v > 0) ? so : null, rows, "ov.req.none");
    }

    /// <summary>The share of errors as the number of a text ("3,5"): one decimal below ten percent, none above.</summary>
    internal static string Pct(TextSet texts, double rate)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        var value = rate * 100;
        return new string(b[..Format.Number(b, value, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]);
    }

    /// <summary>The hours of the day up to the one it is now.</summary>
    internal static double[] HoursSoFar(IReadOnlyList<long> hours, DateTimeOffset now)
    {
        var n = Math.Min(hours.Count, now.UtcDateTime.Hour + 1);
        var values = new double[n];
        for (var i = 0; i < n; i++) values[i] = hours[i];
        return values;
    }
}

/// <summary>The cards of protection, certificates and the own address.</summary>
internal sealed class DataCards(OverviewData data) : IComponent
{
    public void Write(ref Html h)
    {
        Protection(ref h);
        Certificates(ref h);
        Address(ref h);
    }

    private void Protection(ref Html h)
    {
        var turned = new double[Math.Min(data.TurnedAwayHours.Count, h.Context.Now.UtcDateTime.Hour + 1)];
        for (var i = 0; i < turned.Length; i++) turned[i] = data.TurnedAwayHours[i];
        IComponent? tag = Badge.Of(new Piece((ref Html w) => w.Plural("ov.prot.active", data.ActiveBlocks)), data.ActiveBlocks > 0 ? BadgeKind.Gone : BadgeKind.Ok);
        var box = new NumberBox(Ic.Shield, data.TurnedAway, "ov.prot.limited", "/protection")
        {
            ShowIcon = true,
        };
        var rows = data.LastBlocks.Select(static b => (IComponent)OverviewCard.Row(Ic.Shield, b.Address,
            Badge.Of(new Piece((ref Html w) => TimeLeft(ref w, b.ExpiresAt)), BadgeKind.Wait), "/protection")).ToList();
        OverviewCard.Write(ref h, "ov.prot.title", box, tag, turned.Any(static v => v > 0) ? turned : null, rows, "ov.prot.none");
    }

    /// <summary>"23 min left": the time until the end of a block in the smallest unit that says it ("no end" for a block for ever).</summary>
    private static void TimeLeft(ref Html h, DateTimeOffset until)
    {
        if (until.Year >= 9999) { h.T("pr.no_end"); return; }
        var minutes = (int)Math.Max(0, Math.Round((until - h.Context.Now).TotalMinutes));
        if (minutes >= 1440) { h.Plural("ov.days_left", (int)Math.Round(minutes / 1440.0)); return; }
        var (key, n) = minutes < 60 ? ("dur.min", minutes) : ("dur.hour", (int)Math.Round(minutes / 60.0));
        h.T("ov.left", ("v", System.Text.Encoding.UTF8.GetString(h.Texts.Get(key)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
    }

    private void Certificates(ref Html h)
    {
        IComponent? tag = data.CertsExpiring > 0 ? Badge.Of(new Piece((ref Html w) => w.Plural("ov.cert.expiring", data.CertsExpiring)), BadgeKind.Gone)
                : data.CertsMissing > 0 ? Badge.Of(new Say("ov.cert.missing", ("n", data.CertsMissing.ToString(CultureInfo.InvariantCulture))), BadgeKind.Wait)
                : data.CertsDelivered > 0 ? Badge.Ok("ov.cert.all_valid") : null;
        var box = new NumberBox(Ic.Lock, data.CertsDelivered, "ov.cert.title", "/certificates")
        {
            ShowIcon = true,
        };
        var rows = data.CertsNext.Select(static c => (IComponent)OverviewCard.Row(Ic.Lock, c.Subject,
            new Piece((ref Html w) =>
            {
                if (c.State == CertificateRules.Expired || c.NotAfter is not { } until) { Badge.Danger("ov.cert.expired").Write(ref w); return; }
                Span<char> buffer = stackalloc char[Format.BufferSize];
                var date = new string(buffer[..Format.Axis(buffer, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(until, w.Context.Zone).DateTime), w.Texts.Format)]);
                var kind = c.State is CertificateRules.Warning or CertificateRules.Critical ? BadgeKind.Gone : BadgeKind.Ok;
                Badge.Of(new Say("ov.cert.until", ("date", date)), kind).Write(ref w);
            }), "/certificates")).ToList();
        OverviewCard.Write(ref h, "ov.cert.title", box, tag, null, rows, data.CertsDelivered + data.CertsMissing > 0 ? "ov.cert.waiting" : "ov.cert.none");
    }

    private void Address(ref Html h)
    {
        var first = data.Jobs.Count > 0 ? data.Jobs[0] : null;
        var value = data.Jobs.FirstOrDefault(static j => j.LastValue is { Length: > 0 and <= 15 })?.LastValue ?? "–";
        var trouble = data.Jobs.Count(static j => OverviewData.InTrouble(j.State));
        IComponent? tag = first is null ? null : trouble > 0 ? Badge.Of(new Piece((ref Html w) => w.Plural("ov.addr.trouble", trouble)), BadgeKind.Gone) : Badge.Ok("ddns.state.ok");
        var box = new NumberBox(Ic.Globe, value, "ov.ddns.title", "/domains")
        {
            ShowIcon = true,
        };
        var rows = data.Jobs.Take(ReadOverview.RowsShown).Select(static j => (IComponent)OverviewCard.Row(Ic.Refresh, j.FullName,
            OverviewData.InTrouble(j.State) ? Badge.Of(new T("ov.addr.bad"), BadgeKind.Gone) : Badge.Of(new T("ddns.state." + j.State), BadgeKind.Ok), "/domains/" + j.DomainId.ToString("D") + "/ddns")).ToList();
        OverviewCard.Write(ref h, "ov.ddns.title", box, tag, null, rows, "ov.ddns.setup");
    }
}
