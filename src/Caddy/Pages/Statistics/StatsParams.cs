using System.Globalization;
using Base.Ui;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// What the address of the statistics page says: the span counted back from now (<c>span=7d</c>, the base's <c>SpanChooser</c>), the host (<c>host=app.example.com</c>) whether the owner's own requests are counted (<c>own=1</c>) and whether the blocked requests are left out (<c>hideblocked=1</c>). The whole state of the page is in its address (no state in the
/// browser), so a link, a reload and a bookmark show the same. What is not valid is the default, never an error: a period the list does not know is the first one (24 hours), a host that is not a name (or too long) is no host.
/// The defaults are left out of the addresses the page writes.
/// </summary>
public sealed record StatsParams(string Period, string? Host, bool ShowOwn, bool HideBlocked = false, string List = StatsParams.Hosts)
{
    /// <summary>The lists under the chart, one at a time (<c>list=paths</c>); the first is the default.</summary>
    public const string Hosts = "hosts", Paths = "paths", Slowest = "slowest", Clients = "clients", Refused = "refused";
    public static readonly string[] Lists = [Hosts, Paths, Slowest, Clients, Refused];

    /// <summary>The list at the right of the hosts: the chosen one, pages when none is.</summary>
    public string Side => List == Hosts ? Paths : List;

    /// <summary>The periods in the order the chips show them; the first is the default.</summary>
    public static readonly IReadOnlyList<string> Periods = StatsQuery.Periods;

    public const string DefaultPeriod = "24h";
    public const int MaxHost = 253;

    /// <summary>The period of the statistics file for the span of the address (<c>span=1y</c> is the file's <c>365d</c>); a value that is none is the default, 24 hours.</summary>
    public static StatsParams From(string? span, string? host, string? own, string? hideBlocked = null, string? list = null) =>
        new(BackSpans.Parse(span) is { } s ? PeriodOf(s) : DefaultPeriod, CleanHost(host), own == "1", hideBlocked == "1", Array.IndexOf(Lists, list) > 0 ? list! : Hosts);

    public static string PeriodOf(BackSpan span) => span switch { BackSpan.Day => "24h", BackSpan.Week => "7d", BackSpan.Month => "30d", BackSpan.Quarter => "90d", BackSpan.Year => "365d", _ => "all" };

    public static BackSpan SpanOf(string period) => period switch { "7d" => BackSpan.Week, "30d" => BackSpan.Month, "90d" => BackSpan.Quarter, "365d" => BackSpan.Year, "all" => BackSpan.All, _ => BackSpan.Day };

    /// <summary>What the chooser keeps of the address when it changes the span: the host and the choice about the owner's own requests (already encoded), or null.</summary>
    public string? Keep()
    {
        var pairs = new List<string>(2);
        if (Host is { Length: > 0 } h) pairs.Add("host=" + Uri.EscapeDataString(h));
        if (ShowOwn) pairs.Add("own=1");
        if (HideBlocked) pairs.Add("hideblocked=1");
        return pairs.Count == 0 ? null : string.Join('&', pairs);
    }

    /// <summary>A host as the statistics keep it: lower case, no spaces, at most 253 characters, letters digits dots dashes and underscores; anything else is no host.</summary>
    public static string? CleanHost(string? host)
    {
        var h = host?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(h) || h.Length > MaxHost) return null;
        foreach (var c in h) if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return null;
        return h;
    }

    /// <summary>The address of a page of this path that shows the state of this record, with the given changes; what is the default is not written.</summary>
    public string Href(string path = "/statistics", string? period = null, string? host = "\0", bool? showOwn = null, bool? hideBlocked = null, string? list = null)
    {
        var p = period ?? Period;
        var h = host == "\0" ? Host : host;
        var o = showOwn ?? ShowOwn;
        var b = hideBlocked ?? HideBlocked;
        var pairs = new List<string>(4);
        if (p != DefaultPeriod) pairs.Add(BackSpans.Param + "=" + BackSpans.Name(SpanOf(p)));
        if (h is { Length: > 0 }) pairs.Add("host=" + Uri.EscapeDataString(h));
        if (o) pairs.Add("own=1");
        if (b) pairs.Add("hideblocked=1");
        if ((list ?? List) is var l && l != Hosts) pairs.Add("list=" + l);
        return pairs.Count == 0 ? path : path + "?" + string.Join('&', pairs);
    }
}

/// <summary>
/// The change of a number against the period before it, as a number box shows it: "+12 %", "−3 points", "new" when there was nothing before, "± 0" when it did not move (less than half a percent). The rules of 0.x, as pure code: a period that has no
/// period before it (all) shows no change; two zeros are no change; for errors a rise is bad and a fall is good (<see cref="Tone"/>).
/// </summary>
public readonly record struct StatChange(string Kind, double Amount, bool Up, string Tone)
{
    public const string None = "none", New = "new", Flat = "flat", Percent = "percent", Points = "points";

    /// <summary>The change of a count or a size (a percentage of what it was).</summary>
    public static StatChange Of(double now, double? before, bool badWhenUp = false) =>
        before is null || (before == 0 && now == 0) ? Absent
        : before == 0 ? new(New, 0, true, "")
        : Classify((now - before.Value) / before.Value * 100, Percent, badWhenUp);

    /// <summary>The change of a share (the share of errors): in percentage points.</summary>
    public static StatChange OfShare(double now, double? before, bool badWhenUp = false) =>
        before is null || (before == 0 && now == 0) ? Absent : Classify((now - before.Value) * 100, Points, badWhenUp);

    public static StatChange Absent => new(None, 0, false, "");

    private static StatChange Classify(double diff, string kind, bool badWhenUp) =>
        Math.Abs(diff) < 0.5 ? new(Flat, 0, false, "") : new(kind, Math.Abs(diff), diff > 0, !badWhenUp ? "" : diff > 0 ? "bad" : "good");

    /// <summary>The digits of an amount: one decimal below ten, none from ten on (the 0.x rule).</summary>
    public static int Decimals(double amount) => amount < 10 ? 1 : 0;
}

/// <summary>The time span a period asks for, counted back from now, and how finely its chart is cut. Pure, so its edges are tested.</summary>
public static class StatsSpan
{
    /// <summary>"24h" and "7d" are cut by the hour (their chart has a point every hour), every longer span by the day.</summary>
    public static bool ByHour(string period) => period is "24h" or "7d";

    /// <summary>The number of points a chart of this period has at most: 24 and 168 hours, then one for each day of the span ("all" holds as many days as there are).</summary>
    public static int? MaxPoints(string period) => period switch { "24h" => 25, "7d" => 169, "30d" => 31, "90d" => 91, "365d" => 366, _ => null };

    /// <summary>The label of a place of the chart's axis: the time of day for the day that is shown by the hour, the date for the others.</summary>
    public static string Label(string period, DateTimeOffset at, Base.Ui.TextSet texts)
    {
        Span<char> b = stackalloc char[Base.Ui.Format.BufferSize];
        var n = period == "24h" ? Base.Ui.Format.Clock(b, at, TimeZoneInfo.Utc) : Base.Ui.Format.Date(b, at, TimeZoneInfo.Utc, texts.Format);
        return new string(b[..n]);
    }

    public static string Title(string period, DateTimeOffset at, Base.Ui.TextSet texts)
    {
        Span<char> b = stackalloc char[Base.Ui.Format.BufferSize];
        var n = ByHour(period) ? Base.Ui.Format.DateTime(b, at, TimeZoneInfo.Utc, texts.Format) : Base.Ui.Format.Date(b, at, TimeZoneInfo.Utc, texts.Format);
        return new string(b[..n]);
    }
}
