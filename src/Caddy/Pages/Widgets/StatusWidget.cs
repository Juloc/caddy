using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The widget "Proxy status" (SHELL-04), a part at <c>/widgets/status</c> that the desk frames at the tile's size. 1x1: the number of targets that do not answer, or the calm "all answer". 2x1: that, a meter of the targets that answer and one line
/// about the certificates (the one that runs out first, with its days). 2x2: that and a dense list of the hosts that do not answer and the certificates that run out, as many as fit (no scroll). Host names only, never an address. Kit parts and classes only, no colour value.
/// </summary>
[Part(Address, "proxy.read")]
public sealed class StatusWidget(ReadStatusWidget read) : Widget
{
    public const string Address = "/widgets/status";

    /// <summary>How many rows the large tile shows (the list is dense; the tile has a fixed height and no scroll).</summary>
    public const int Rows = 4;

    private StatusWidgetData _data = new(0, [], []);

    protected override async ValueTask LoadData(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _data = r.Value;
    }

    protected override IComponent Content(string size) => new Tile(_data, size);

    private sealed class Tile(StatusWidgetData data, string size) : IComponent
    {
        public void Write(ref Html h)
        {
            Big(ref h);
            if (size == WidgetSize.Small) return;
            if (size == WidgetSize.Wide) { Meter(ref h); Certs(ref h); return; }
            List(ref h);
        }

        private void Big(ref Html h)
        {
            h.Open(Tag.Div); h.Class("d-big"u8);
            h.Open(Tag.B); h.Text(data.Targets == 0 ? "–" : data.Down.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.B);
            h.Open(Tag.Span);
            if (data.Targets == 0) h.T("widget.no_targets");
            else if (data.Down.Count == 0) h.T("widget.all_answer");
            else h.Plural("widget.down", data.Down.Count);
            h.Close(Tag.Span);
            h.Close(Tag.Div);
        }

        private void Meter(ref Html h)
        {
            if (data.Targets == 0) return;
            var up = data.Targets - data.Down.Count;
            new Meter(up, data.Targets) { TextKey = "widget.answer_of", Tone = data.Down.Count > 0 ? "danger" : "ok" }.Write(ref h);
        }

        /// <summary>The line about the certificates: the one that runs out first with its days (the list is ordered by the end), and how many more; or "Certificates are fine".</summary>
        private void Certs(ref Html h)
        {
            var certs = data.Certs;
            new Muted(new Markup((ref Html w) =>
            {
                if (certs.Count == 0) w.T("widget.certs_ok");
                else
                {
                    var first = certs[0];
                    w.Open(Tag.B); w.Text(first.Subject); w.Close(Tag.B);
                    w.Text(" · ");
                    if (first.Expired) w.T("cert.state.expired"); else w.Plural("cert.days_left", first.DaysLeft);
                    if (certs.Count > 1) { w.Text(" · "); w.Plural("widget.more", certs.Count - 1); }
                }
            })).Write(ref h);
        }

        private void List(ref Html h)
        {
            var rows = new List<IComponent>();
            foreach (var host in data.Down) rows.Add(new Base.Ui.ListRow(new Lead(Ic.Alert, "d"), new Text(host), null, new T("widget.row_down")) { Danger = true });
            foreach (var c in data.Certs) rows.Add(new Base.Ui.ListRow(new Lead(Ic.Lock, null), new Text(c.Subject), null, c.Expired ? new T("cert.state.expired") : new Count("cert.days_left", c.DaysLeft)));
            if (rows.Count == 0) { Certs(ref h); return; }
            new RowList(rows.Take(Rows)) { Variant = ListVariant.Dense }.Write(ref h);
            if (rows.Count > Rows) { var more = rows.Count - Rows; new Muted(new Markup((ref Html w) => w.Plural("widget.more", more))).Write(ref h); }
        }
    }

    /// <summary>A plural text by key (<c>.one</c>, <c>.other</c>) with its number.</summary>
    private sealed class Count(string key, int n) : IComponent
    {
        public void Write(ref Html h) => h.Plural(key, n);
    }
}
