using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>Today's requests by the hour as stacked areas, a layer for each of the busiest hosts and one for the rest, with a few numbers as tags.</summary>
internal sealed class RequestsChart(TodayNumbers today) : IComponent
{
    public void Write(ref Html h)
    {
        var series = today.Series.Select(static (s, i) => new ChartSeries(s.Host, i)).ToList();
        var rest = new long[24];
        for (var i = 0; i < 24; i++) rest[i] = Math.Max(0, (i < today.Hours.Count ? today.Hours[i] : 0) - today.Series.Sum(s => s.Hours[i]));
        var hasRest = rest.Any(static v => v > 0);
        if (hasRest) series.Add(ChartSeries.Keyed("ov.chart.rest", 7)     /* teal: red is for errors */);
        if (series.Count == 0) series.Add(ChartSeries.Keyed("ov.req.title", 0));

        var points = new List<ChartPoint>();
        if (today.Requests > 0)
        {
            for (var hour = 0; hour <= h.Context.Now.UtcDateTime.Hour; hour++)
            {
                var values = new double[series.Count];
                for (var i = 0; i < today.Series.Count; i++) values[i] = today.Series[i].Hours[hour];
                if (hasRest) values[^1] = rest[hour];
                points.Add(new ChartPoint(LocalHour.Of(h.Context.Now, hour, h.Context.Zone), values));
            }
        }

        var errors = RequestsCard.Pct(h.Texts, today.ErrorRate);
        var tags = new El(Tag.Div,
            Badge.Of(new Say("ov.chart.total", ("n", ChartMath.Format(today.Requests, h.Texts.Language))), BadgeKind.Info),
            Badge.Of(new Say("ov.req.errors", ("pct", errors)), today.ErrorRate >= 0.05 ? BadgeKind.Danger : BadgeKind.Ok)).Class("cluster");
        new Chart("ov-chart", series, points)
        {
            TitleKey = "ov.chart", Height = 340, Actions = tags,
            Empty = new EmptyState(Ic.Activity, "ov.req.none") { Compact = true },
        }.Write(ref h);
    }
}
