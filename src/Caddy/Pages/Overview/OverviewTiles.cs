using System.Globalization;
using System.Text;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>A card of the overview: the number tile of the base (icon, number, name, curve) with its tag at the right, and under it raised rows that lead on.</summary>
internal static class OverviewCard
{
    public static void Write(ref Html h, string labelKey, NumberBox box, IComponent? tag, HourCurve? curve, IReadOnlyList<IComponent> rows, string emptyKey) =>
        new RowWell(labelKey, rows)
        {
            Head = new El(Tag.Div,
                new El(Tag.Div, new El(Tag.Div, new NumberStrip(labelKey, box)).Class("grow"), tag ?? new Piece(static (ref Html w) => { })).Class("line"),
                curve ?? (IComponent)new Piece(static (ref Html w) => { })).Class("stack"),
            OnPhone = 2, InPairs = 3,
            Empty = new Muted(emptyKey),
        }.Write(ref h);

    /// <summary>One row, one line: an icon tile, the name (it ends in dots, the whole name is the tooltip) and the value as a tag.</summary>
    public static ListRow Row(string icon, string name, IComponent tag, string href) => Row(new Lead(icon), name, tag, href);

    public static ListRow Row(IComponent lead, string name, IComponent tag, string href) => new(lead, new El(Tag.Span, new Text(name)).Set(Attr.Title, name), null, tag) { Href = href };
}

/// <summary>
/// The curve of a card: the hours of the day (UTC) up to the one it is now. The hours stand under the line in the person's time zone, and a mouse, a finger or the arrow keys say the hour and its number (<paramref name="wordKey"/>: "156 requests").
/// </summary>
internal sealed class HourCurve(IReadOnlyList<double> hours, string wordKey) : IComponent
{
    /// <summary>The curve of these hours, or null while there is nothing to draw.</summary>
    public static HourCurve? Of(IEnumerable<long> hours, DateTimeOffset now, string wordKey)
    {
        var values = hours.Take(now.UtcDateTime.Hour + 1).Select(static v => (double)v).ToList();
        return values.Any(static v => v > 0) ? new(values, wordKey) : null;
    }

    public void Write(ref Html h) => new Spark(hours) { Moments = Moments(h.Texts, h.Context.Zone, h.Context.Now) }.Write(ref h);

    internal IReadOnlyList<SparkMoment> Moments(TextSet texts, TimeZoneInfo zone, DateTimeOffset now)
    {
        var moments = new List<SparkMoment>(hours.Count);
        for (var i = 0; i < hours.Count; i++)
        {
            string from = LocalHour.Of(now, i, zone), to = LocalHour.Of(now, i + 1, zone);
            var value = Encoding.UTF8.GetString(texts.GetPlural(wordKey, (int)hours[i])).Replace("{n}", ChartMath.Format(hours[i], texts.Language), StringComparison.Ordinal);
            moments.Add(new(from, value, Encoding.UTF8.GetString(texts.Get("ov.hour.span")).Replace("{from}", from, StringComparison.Ordinal).Replace("{to}", to, StringComparison.Ordinal)));
        }
        return moments;
    }
}

/// <summary>An hour of the UTC day as the person's clock shows it: the numbers of the day are counted in UTC.</summary>
internal static class LocalHour
{
    public static string Of(DateTimeOffset now, int hour, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now.UtcDateTime.Date.AddHours(hour), DateTimeKind.Utc), zone).ToString("HH:mm", CultureInfo.InvariantCulture);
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
        OverviewCard.Write(ref h, "ov.req.title", box, tag, HourCurve.Of(today.Hours, h.Context.Now, "ov.hour.requests"), rows, "ov.req.none");
    }

    /// <summary>The share of errors as the number of a text ("3,5"): one decimal below ten percent, none above.</summary>
    internal static string Pct(TextSet texts, double rate)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        var value = rate * 100;
        return new string(b[..Format.Number(b, value, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]);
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
        IComponent? tag = Badge.Of(new Piece((ref Html w) => w.Plural("ov.prot.active", data.ActiveBlocks)), BadgeKind.Info);
        var box = new NumberBox(Ic.Shield, ChartMath.Format(data.TurnedAway, h.Texts.Language), "ov.prot.limited", "/protection")
        {
            ShowIcon = true,
        };
        var rows = data.LastBlocks.Select(static b => (IComponent)OverviewCard.Row(new FlagLead(b.Country, Ic.Shield), b.Address,
            Badge.Of(new Piece((ref Html w) => TimeLeft(ref w, b.ExpiresAt)), BadgeKind.Wait), "/protection")).ToList();
        OverviewCard.Write(ref h, "ov.prot.title", box, tag, HourCurve.Of(data.TurnedAwayHours.Select(static n => (long)n), h.Context.Now, "ov.hour.refused"), rows, "ov.prot.none");
    }

    /// <summary>"23 min left": the time until the end of a block in the smallest unit that says it ("no end" for a block for ever).</summary>
    private static void TimeLeft(ref Html h, DateTimeOffset until)
    {
        if (until.Year >= 9999) { h.T("pr.no_end"); return; }
        var minutes = (int)Math.Max(0, Math.Round((until - h.Context.Now).TotalMinutes));
        if (minutes >= 1440) { h.Plural("ov.days_left", (int)Math.Round(minutes / 1440.0)); return; }
        var (key, n) = minutes < 60 ? ("dur.min", minutes) : ("dur.hour", (int)Math.Round(minutes / 60.0));
        h.T("ov.left", ("v", Encoding.UTF8.GetString(h.Texts.Get(key)).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
    }

    private void Certificates(ref Html h)
    {
        IComponent? tag = data.CertsExpired > 0 ? Badge.Of(new Say("ov.cert.expired_count", ("n", data.CertsExpired.ToString(CultureInfo.InvariantCulture))), BadgeKind.Danger)
                : data.CertsExpiring > 0 ? Badge.Of(new Piece((ref Html w) => w.Plural("ov.cert.expiring", data.CertsExpiring)), BadgeKind.Gone)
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
        IComponent? tag = first is null ? null : trouble > 0 ? Badge.Of(new Piece((ref Html w) => w.Plural("ov.addr.trouble", trouble)), BadgeKind.Danger) : Badge.Ok("ddns.state.ok");
        var box = new NumberBox(Ic.Globe, value, "ov.ddns.title", "/domains")
        {
            ShowIcon = true,
        };
        var rows = data.Jobs.Take(ReadOverview.RowsShown).Select(static j => (IComponent)OverviewCard.Row(Ic.Refresh, j.FullName,
            OverviewData.InTrouble(j.State) ? Badge.Danger("ov.addr.bad") : Badge.Of(new T("ddns.state." + j.State), BadgeKind.Ok), "/domains/" + j.DomainId.ToString("D") + "/ddns")).ToList();
        OverviewCard.Write(ref h, "ov.ddns.title", box, tag, null, rows, "ov.ddns.setup");
    }
}
