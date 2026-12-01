using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The DDNS jobs of a domain: the name each keeps, its type, the address it set last, its state (and why it is not fine) and when it ran. A job is paused and resumed by a small form in its row, edited and deleted on pages of their own. A domain without a provider has no
/// jobs and says so. One service call.
/// </summary>
[Page("/domains/{id:guid}/ddns", "dns.read")]
public sealed class DomainDdnsPage(ReadDomainDdns read) : Page
{
    private DomainDdns _data = null!;
    private bool _canWrite, _canEdit;
    private string _here = "";

    private static readonly Column<DdnsJob>[] Columns =
    [
        new("dn.name", static (ref Html h, DdnsJob j) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(j.FullName); h.Close(Tag.Span); }) { Link = static (ref Html h, DdnsJob j) => h.SetUrl(Attr.Href, "/ddns/", j.Id) },
        new("dn.col.type", static (ref Html h, DdnsJob j) => h.Text(j.RecordType)) { From = ColumnFrom.M },
        new("dp.col.address", static (ref Html h, DdnsJob j) => { h.Open(Tag.Span); h.Class("mono"u8); if (j.LastValue is { } v) h.Text(v); else h.T("ddns.no_value"); h.Close(Tag.Span); }),
        new("dp.col.state", static (ref Html h, DdnsJob j) => State(ref h, j)) { OwnLine = true },
        new("dp.col.checked", static (ref Html h, DdnsJob j) => Ran(ref h, j)) { From = ColumnFrom.L, OwnLine = true },
    ];

    internal static void State(ref Html h, DdnsJob j)
    {
        h.Open(Tag.Span); h.Class("dp-state"u8);
        var kind = !j.Enabled ? "" : j.State switch { "ok" => "ok", "new" => "", "uncertain" or "error" => "warn", _ => "danger" };
        h.Open(Tag.Span); h.Class("badge"u8); if (kind.Length > 0) h.Class(kind);
        if (!j.Enabled) h.T("dd.paused"); else h.T("ddns.state." + j.State);
        h.Close(Tag.Span);
        if (j.Enabled && Detail(ref h, j)) { }
        h.Close(Tag.Span);
    }

    /// <summary>Why a job is not fine, in words: its state detail is a code and a value ("ddns.found 192.0.2.7").</summary>
    internal static bool Detail(ref Html h, DdnsJob j)
    {
        if (j.StateDetail is not { Length: > 0 } detail || j.State == "ok") return false;
        var space = detail.IndexOf(' ');
        var code = space < 0 ? detail : detail[..space];
        var key = "ddns.detail." + code;
        if (!h.Texts.Has(key)) return false;
        h.Open(Tag.Span); h.Class("muted"u8); h.T(key, "value", space < 0 ? "" : detail[(space + 1)..]); h.Close(Tag.Span);
        return true;
    }

    private static void Ran(ref Html h, DdnsJob j)
    {
        h.Open(Tag.Span); h.Class("muted"u8);
        if (j.LastRunAt is { } at) { h.T("ddns.ran_prefix"); h.Text(" "); h.Ago(at); h.Text(" · "); h.T("dp.every", "n", Math.Max(1, j.IntervalSeconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        else h.T("ddns.not_run");
        h.Close(Tag.Span);
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("dns.write");
        _canEdit = c.Allows("proxy.write");
        _here = c.Here;
        var result = await c.Run(read, new DomainPageIn(c.RouteGuid("id") ?? Guid.Empty, null, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override void Define(PageBody page)
    {
        var d = _data.Head.Domain;
        DomainFrame.Add(page, _data.Head, DomainFrame.Ddns, _canEdit);
        if (d.DnsProviderId is null)
        {
            page.Add(new Card(null, new El(Tag.P, new T("dm.ddns.no_provider")).Class("muted")));
            return;
        }
        if (_canWrite && d.Enabled && _data.Jobs.Items.Count > 0) page.Action(new LinkButton($"/domains/{d.Id}/ddns/new", "ddns.new", ButtonKind.Primary) { IconName = Ic.Plus });
        var here = _here;
        page.Add(new Table<DdnsJob>(_data.Jobs.Items, Columns, "dp.ddns.empty.title")
        {
            LabelKey = "dm.part.ddns",
            Off = static j => !j.Enabled,
            Empty = new EmptyState(Ic.Refresh, "dp.ddns.empty.title", "ddns.hint", _canWrite && d.Enabled ? $"/domains/{d.Id}/ddns/new" : null, "ddns.new"),
            Actions = _canWrite ? (ref Html h, DdnsJob j) =>
            {
                RowAction.Post(ref h, "/ddns/", j.Id, "/enabled", j.Enabled ? "dd.pause" : "dd.resume", j.Enabled ? "pause" : "play", RowKind.Quiet, "enabled", j.Enabled ? "0" : "1", here);
                RowAction.Link(ref h, "/ddns/", j.Id, "", "rt.edit", Ic.Edit);
                RowAction.Link(ref h, "/ddns/", j.Id, "/delete", "common.delete", Ic.Trash, RowKind.Danger);
            } : null,
        });
        page.Add(new Pager(_data.Jobs.Next is { } next ? $"/domains/{d.Id}/ddns?after={next}" : null));
    }
}
