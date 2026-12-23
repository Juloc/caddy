using System.Globalization;
using System.Text;

namespace Base.Ui;

/// <summary>
/// A small line of values in a cell or a card (<c>spark()</c> of 0.x), drawn as one SVG on the server: the line and the soft area under it. <see cref="Label"/> says what it shows for a screen reader
/// ("Requests of the last 24 hours: 12 to 340"); without it the spark is decoration (hidden from a screen reader). Colour: the accent, <see cref="Cat"/> (0 to 9) or <see cref="Tone"/> (<c>ok</c>,
/// <c>warn</c>, <c>danger</c>). Its form (<see cref="Form"/>, decision 953): A the line over a soft area with a raised dot on the last value, B one small column per value in a set-in groove, the last one full. <see cref="Min"/> is the bottom of the scale (default 0; null: the smallest value). Values that are not numbers are left out; one value is drawn as a flat line, none as nothing.
/// The two paths are written as text, so a spark makes one string for them (a spark is a few per page, not a row of a long list).
/// </summary>
public sealed class Spark(IReadOnlyList<double> values) : IComponent
{
    private static readonly Attr PreserveAspect = Attr.Of("preserveaspectratio");

    [ThreadStatic] private static StringBuilder? _scratch;

    public string? Label { get; init; }

    /// <summary>What it shows, as a text key; wins over <see cref="Label"/>.</summary>
    public string? LabelKey { get; init; }
    public int? Cat { get; init; }
    public string Tone { get; init; } = "";
    public double? Min { get; init; } = 0;

    /// <summary>The form (decision 953): <c>App</c> (default) reads <see cref="Look.Forms"/>.</summary>
    public PartForm Form { get; init; } = PartForm.App;

    private static readonly string[] Share = PartWords.Steps("sp-v");

    public void Write(ref Html h)
    {
        if (Tone is not ("" or "ok" or "warn" or "danger")) throw new ArgumentException("A spark has no tone '" + Tone + "' (empty, ok, warn or danger).", nameof(Tone));
        var line = Line(values, Min, out var area);
        // D6 (decision 425): no value, no empty line: the compact EmptyState instead (decision 810)
        if (line.Length == 0) { h.Open(Tag.Div); h.Class("spark-empty"u8); new EmptyState(Ic.Activity, "spark.empty") { Compact = true }.Write(ref h); h.Close(Tag.Div); return; }
        h.Use("c/Spark.css");
        if (PartForms.Of(Form, h.Forms.Spark) == PartForm.B) { WriteColumns(ref h); return; }
        h.Open(Tag.Svg); h.Class("spark"u8); if (Tone.Length > 0) h.Class(Tone); if (Cat is { } cat) h.Class(PartWords.Category(cat));
        h.Set(Attr.Viewbox, "0 0 100 32"); h.Set(PreserveAspect, "none"); h.Set(Attr.Focusable, "false");
        var named = PartWords.Has(LabelKey, Label);
        if (named) { h.Set(Attr.Role, "img"); PartWords.Attribute(ref h, Attr.AriaLabel, LabelKey, Label); } else h.Set(Attr.AriaHidden, "true");
        if (named) { h.Open(Tag.Title); PartWords.Put(ref h, LabelKey, Label); h.Close(Tag.Title); }
        h.Open(Tag.Path); h.Class("sp-area"u8); h.Set(Attr.D, area); h.Close(Tag.Path);
        h.Open(Tag.Path); h.Class("sp-line"u8); h.Set(Attr.D, line); h.Close(Tag.Path);
        // the last value: a zero-length path, so the round dot keeps its size on a stretched grid
        var dot = "M100 " + line[(line.LastIndexOf(' ') + 1)..] + "h0";
        h.Open(Tag.Path); h.Class("sp-halo"u8); h.Set(Attr.D, dot); h.Close(Tag.Path);
        h.Open(Tag.Path); h.Class("sp-dot"u8); h.Set(Attr.D, dot); h.Close(Tag.Path);
        h.Close(Tag.Svg);
    }

    /// <summary>Form B: one column per value, its height the share of the way from the bottom of the scale (a class).</summary>
    private void WriteColumns(ref Html h)
    {
        var (lo, span, count) = Range(values, Min);
        h.Open(Tag.Span); h.Class("spark"u8); h.Class("f-b"u8); if (Tone.Length > 0) h.Class(Tone); if (Cat is { } cat) h.Class(PartWords.Category(cat));
        if (count > 60) h.Class("sp-n2"u8); else if (count > 24) h.Class("sp-n1"u8);
        if (PartWords.Has(LabelKey, Label)) { h.Set(Attr.Role, "img"); PartWords.Attribute(ref h, Attr.AriaLabel, LabelKey, Label); } else h.Set(Attr.AriaHidden, "true");
        for (var i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            h.Open(Tag.I); h.Class(Share[(int)Math.Round(Math.Clamp((values[i] - lo) / span * 100, 0, 100), MidpointRounding.AwayFromZero)]); h.Close(Tag.I);
        }
        h.Close(Tag.Span);
    }

    /// <summary>The path of the line (<c>M0 30 L50 4 ...</c>) and of the area under it, on the 100 by 32 grid of the stylesheet; both empty without a value. The rules are those of 0.x.</summary>
    public static string Line(IReadOnlyList<double> values, double? min, out string area)
    {
        var sb = _scratch ??= new StringBuilder();
        sb.Clear();
        var (lo, span, count) = Range(values, min);
        if (count == 0) { area = ""; return ""; }
        var points = count == 1 ? 2 : count;
        var at = 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            Point(sb, at++, points, values[i], lo, span);
            if (count == 1) Point(sb, at++, points, values[i], lo, span);
        }
        var d = sb.ToString();
        area = d + " L100 32 L0 32 Z";
        return d;
    }

    // the bottom of the scale, the way up from it and how many numbers there are
    private static (double Lo, double Span, int Count) Range(IReadOnlyList<double> values, double? min)
    {
        var count = 0;
        double lo = double.MaxValue, hi = double.MinValue;
        for (var i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            count++;
            if (values[i] < lo) lo = values[i];
            if (values[i] > hi) hi = values[i];
        }
        if (count == 0) return (0, 1, 0);
        if (min is { } floor && floor < lo) lo = floor;
        return (lo, hi - lo == 0 ? 1 : hi - lo, count);
    }

    private static void Point(StringBuilder sb, int i, int points, double v, double lo, double span)
    {
        if (i > 0) sb.Append(' ');
        sb.Append(i == 0 ? 'M' : 'L').Append(Num(i / (double)(points - 1) * 100)).Append(' ').Append(Num(30 - (v - lo) / span * 26));
    }

    private static string Num(double v) => (Math.Round(v * 100) / 100).ToString("0.##", CultureInfo.InvariantCulture);
}
