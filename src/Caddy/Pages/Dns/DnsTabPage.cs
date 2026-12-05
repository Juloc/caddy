using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The DNS tab of a domain. The page itself is fast and holds no call to the provider: the head and tabs of the domain, the search, the changes that wait ("2 changes waiting", each with its words, "take back" and "preview and apply") and, in its place at a fixed height, the
/// records, which are a part (DnsRecordsPart) because reading them is a login at the provider. Without script the place is a link to the part. A domain without a provider, or one that lives in the zone of another domain, says so and leads to what to do.
/// </summary>
[Page("/domains/{id:guid}/dns", "dns.read")]
public sealed class DnsTabPage(ReadDnsTab read) : Page
{
    private DnsTab _tab = null!;
    private bool _canWrite, _canEdit;
    private string _query = "", _after = "";
    private bool _refresh;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("dns.write");
        _canEdit = c.Allows("proxy.write");
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _after = c.Query("after") ?? "";
        _refresh = c.QueryFlag("refresh") == true;
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _tab = result.Value;
    }

    /// <summary>The address of the part: the same search and cursor, and "read again now" when the person asked for it.</summary>
    private string PartAddress(Guid id)
    {
        var parts = new List<string>(3);
        if (_query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_query));
        if (_after.Length > 0) parts.Add("after=" + Uri.EscapeDataString(_after));
        if (_refresh) parts.Add("refresh=1");
        return $"/domains/{id}/dns/records" + (parts.Count == 0 ? "" : "?" + string.Join('&', parts));
    }

    public override void Define(PageBody page)
    {
        var head = _tab.Head;
        var d = head.Domain;
        DomainFrame.Add(page, head, DomainFrame.Dns, _canEdit);
        if (d.DnsProviderId is null)
        {
            page.Add(new Card(null, new El(Tag.P, new T("dm.dns.none")).Class("muted"), _canEdit ? new El(Tag.Div, new LinkButton($"/domains/{d.Id}/edit", "dp.connect", ButtonKind.Tonal) { IconName = Ic.Plus }).Class("cluster") : new Text("")));
            return;
        }
        if (head.Parent is { } parent)
        {
            page.Add(new Card(null, new El(Tag.P, new T("err.dns.in_parent_zone")), new El(Tag.Div, new El(Tag.A, new Say("dp.open_parent", ("name", parent.Name))).Class("btn").Class("tonal").Set(Attr.Href, $"/domains/{parent.Id}/dns")).Class("cluster")));
            return;
        }
        var search = new Form($"/domains/{d.Id}/dns", new FormControl("q", "common.search", Form, ControlKind.Search, maxLength: 100, start: _query).LabelHidden("dn.search").Hints("off")) { Get = true, Layout = "" };
        List<IComponent> bar = [search, new LinkButton($"/domains/{d.Id}/dns/history", "dn.history", ButtonKind.Quiet) { IconName = Ic.Clock }, new LinkButton($"/domains/{d.Id}/dns?refresh=1", "dn.refresh", ButtonKind.Quiet) { IconName = Ic.Refresh }];
        if (_canWrite) page.Action(new LinkButton($"/domains/{d.Id}/dns/new", "dp.add_record", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(new El(Tag.Div, [.. bar]).Class("dns-toolbar"));
        if (_tab.Staged.Count > 0) page.Add(new StagedPanel(d.Id, d.Name, _tab.Staged, _canWrite));
        page.Add(new Deferred(PartAddress(d.Id), 400, 400) { Uses = ["p/DnsTabPage.css"] });
    }
}

/// <summary>The changes that wait: how many, each in words with "Take back", and the two buttons "Discard" and "Preview and apply" (each a post). Nothing has been sent to the provider.</summary>
internal sealed class StagedPanel(Guid domain, string domainName, IReadOnlyList<StagedItem> items, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8); h.Class("dns-pending"u8); h.Set(Attr.Role, "status");
        h.Open(Tag.H2); h.Class("ct"u8); Icon.Write(ref h, Ic.Clock); h.Text(" "); h.Plural("dp.pending", items.Count); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("dns-pending-list"u8);
        foreach (var item in items)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Span);
            var changes = DnsRules.Describe(item.Ops);
            for (var i = 0; i < changes.Count; i++) { if (i > 0) h.Text(" "); DnsText.Change(ref h, changes[i], domainName); }
            h.Close(Tag.Span);
            if (canWrite) PostButton.Write(ref h, "/domains/" + domain + "/dns/unstage", "dp.revert", ButtonKind.Quiet, Ic.X, false, ("item", item.Id.ToString()));
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (canWrite)
        {
            h.Open(Tag.Div); h.Class("cluster"u8);
            new PostButton("/domains/" + domain + "/dns/discard", "dp.discard") { Mini = false }.Write(ref h);
            new PostButton("/domains/" + domain + "/dns/review", "dp.review") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Check }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    }
}
