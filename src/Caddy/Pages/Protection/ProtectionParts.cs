using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>A form of the protection pages as a dialog written as a page (DIALOG-01): "Cancel" and "Save" in its foot, never a Save alone in the page head. <c>after</c> stands in the body under the form.</summary>
internal static class ProtectionDialog
{
    public static DialogCard Of(string titleKey, string back, string formId, Form form, params IComponent[] after) =>
        new(titleKey, back, [form, .. after], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = formId, IconName = Ic.Check }]);
}

/// <summary>
/// The chart of the head: the requests the proxy refused, per hour of today or per day of the span, one layer for each rule: over the rate limit, blocked (the guard's block), block lists and countries. It counts many events, so it is not the page's own request: it arrives after the page in a box of a fixed height (SHELL-02) and has its own
/// budget. The span is in the address (<c>p</c>), like the page's.
/// </summary>
[Part("/protection/chart", "protection.read")]
public sealed class ProtectionChartPart(ReadProtectionChart read) : Part
{
    private ChartData _data = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new PeriodIn(c.Query(BackSpans.Param)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override string TitleKey => "pr.chart";

    public override IComponent Define()
    {
        var today = _data.Span == "today";
        var points = new ChartPoint[_data.Blocked.Length];
        for (var i = 0; i < points.Length; i++)
        {
            if (today)
            {
                // the tip of an hour says its span in the reader's language (TitleKey of base 1.0.1: "00–01 Uhr" / "00–01 h")
                var from = i.ToString("00", CultureInfo.InvariantCulture);
                points[i] = new ChartPoint(from, [_data.Limited[i], _data.Blocked[i], _data.Lists[i], _data.Countries[i]])
                {
                    TitleKey = "pr.hour_span",
                    TitleValues = [("from", from), ("to", ((i + 1) % 24).ToString("00", CultureInfo.InvariantCulture))],
                };
            }
            else
            {
                var day = _data.First.AddDays(i);
                points[i] = new ChartPoint(day.Day.ToString(CultureInfo.InvariantCulture) + "." + day.Month.ToString(CultureInfo.InvariantCulture) + ".", [_data.Limited[i], _data.Blocked[i], _data.Lists[i], _data.Countries[i]], day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }
        return new Chart("pr-refused", [ChartSeries.Keyed("pr.legend.rate", tone: "warn"), ChartSeries.Keyed("pr.legend.blocked", tone: "danger"), ChartSeries.Keyed("pr.legend.lists", tone: "neutral"), ChartSeries.Keyed("pr.legend.countries", 4)], points) { TitleKey = today ? "pr.chart" : "pr.chart.days", Height = 150 };
    }
}

/// <summary>Whether the configuration that runs in the proxy has the guard at all: if an old apply or a hand edit removed it, no block holds and no limit counts, and the page says so. It asks the proxy, so it is a part.</summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the proxy gateway reads the running configuration with the settings that build it, and the settings read the owner's own addresses (the home network, ARCHITECTURE 13) in one more statement.
[Budget(Trips = 8)]
[Part("/protection/guard", "protection.read")]
public sealed class GuardStatePart(ReadGuardState read) : Part
{
    private GuardState _state = new(null);
    private bool _fileError;

    public override async ValueTask Load(PageContext c)
    {
        _fileError = c.Query("file") == "1";       // the page's own word that the list of blocks could not be written: it stands in this bar, so the page has one bar and not two
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _state = result.Value;
    }

    public override IComponent Define() => new Line(_state.Live, _fileError);

    private sealed class Line(bool? live, bool fileError) : IComponent
    {
        public void Write(ref Html h)
        {
            var words = new Markup((ref Html w) => { w.T(live == false ? "prot.no_guard" : live == true ? "pr.guard_on" : "pr.guard_unknown"); if (fileError) { w.Text(" "); w.T("prot.file_error"); } });
            var bad = live == false || fileError;
            if (!bad && live == true) new QuietLine(Ic.CheckCircle, words).Write(ref h);
            else (bad ? Notice.Danger(words) : Notice.Info(words)).Write(ref h);
        }
    }
}
