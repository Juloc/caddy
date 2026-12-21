using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Apps;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The apps of the family that may ask this proxy for routes of their own (milestone 7): a table whose rows fold open to what the app may do (its domains, names, access, limits and target), the routes it holds against its maximum with how many wait for an apply,
/// the last time it called, "New key" and "Edit" per row and the switch that turns an app off. ONE service call (the grants, their domains and the count of what waits come in one trip). The row detail is in the page (no script, PAGE-01); the routes of an
/// app and its last calls are the page of the app (<c>/apps/{id}</c>). Everything an app sends (names, hosts, results) is shown as text only (SEC-05).
/// </summary>
[Page("/apps", "apps.manage")]
public sealed class AppsPage(ReadAppList read) : Page
{
    private AppList _list = new(new Page<GrantView>([], null), false);
    private string _here = "/apps";

    private static readonly Column<GrantView>[] Columns =
    [
        new("ap.col.app", static (ref Html h, GrantView g) => App(ref h, g)) { Link = static (ref Html h, GrantView g) => h.SetUrl(Attr.Href, "/apps/", g.Id) },
        new("ap.col.rules", static (ref Html h, GrantView g) => Rules(ref h, g)) { From = ColumnFrom.L, PhoneHide = true },
        new("ap.col.routes", static (ref Html h, GrantView g) => Use(ref h, g)) { From = ColumnFrom.Always, OwnLine = true },
        new("ap.col.last", static (ref Html h, GrantView g) => Last(ref h, g)) { OwnLine = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _here = c.Here;
        var result = await c.Run(read, new PageIn(AppRows.PerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    private static void App(ref Html h, GrantView g)
    {
        h.Open(Tag.Span); h.Class("line"u8);
        new Avatar(g.Label).Write(ref h);
        h.Open(Tag.Span); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.Strong); h.Text(g.Label); h.Close(Tag.Strong);
        new Muted(new Markup((ref Html w) =>
        {
            w.Text(g.Name); w.Text(" · ");
            if (g.IsInstaller) w.T("ap.kind.installer.short");
            else if (g.IsSetup) w.T("ap.kind.setup.short");
            else { w.T("ap.target"); w.Text(" "); w.Text(g.UpstreamHost!); w.Text(":"); w.Text(Port(g)); }
        })).Write(ref h);
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    /// <summary>A port is written as it is typed, never with a thousands separator.</summary>
    private static string Port(GrantView g) => (g.UpstreamPort ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Initial(string label) => label.Length == 0 ? "?" : char.ToUpperInvariant(label[0]).ToString();

    internal static void Rules(ref Html h, GrantView g)
    {
        h.Open(Tag.Span); h.Class("cluster"u8);
        foreach (var d in g.Domains) Pill(ref h, d.Name);
        if (g.AnyName) Badge.Write(ref h, "ap.any_name", ""); else if (g.Patterns.Count > 0) Pill(ref h, string.Join(", ", g.Patterns));
        Badge.Write(ref h, ModeKey(g), "");
        h.Close(Tag.Span);
    }

    private static string ModeKey(GrantView g) => g.Mode switch { "protected" => "ap.mode.protected", "any" => "ap.mode.any", _ => "ap.mode.public" };

    private static void Pill(ref Html h, string text) => Badge.OfText(text).Write(ref h);

    private static void Use(ref Html h, GrantView g)
    {
        h.Open(Tag.Span); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.Span);
        h.Open(Tag.Strong); h.Num(g.RoutesUsed); h.Close(Tag.Strong);
        h.Text(" "); h.T("ap.of", ("max", g.MaxRoutes));
        if (g.Waiting > 0) { h.Text(" · "); h.T("ap.waiting", ("n", g.Waiting)); }
        h.Close(Tag.Span);
        new Meter(g.RoutesUsed, Math.Max(1, g.MaxRoutes)) { Bare = true, LabelKey = "ap.col.routes", Tone = g.RoutesUsed >= g.MaxRoutes ? "warn" : "" }.Write(ref h);
        h.Close(Tag.Span);
    }

    private static void Last(ref Html h, GrantView g)
    {
        if (g.LastCallAt is { } at) h.Ago(at);
        else new Muted("ap.never").Write(ref h);
    }

    /// <summary>What the app may do, as the fold of its row and the head of its page: the facts of the grant.</summary>
    internal static void May(ref Html h, GrantView g, bool basics = true, bool technical = true, (int NewNames, int Changes)? today = null)
    {
        var facts = new List<(string, IComponent)>();
        void Fact(string labelKey, Cell<GrantView> value) => facts.Add((labelKey, new Markup((ref Html w) => value(ref w, g))));
        if (basics) Fact("ap.domains", static (ref Html w, GrantView x) => { if (x.Domains.Count == 0) w.T("ap.no_domains"); for (var i = 0; i < x.Domains.Count; i++) { if (i > 0) w.Text(", "); w.Text(x.Domains[i].Name); } });
        if (basics) Fact("ap.names", static (ref Html w, GrantView x) => { if (x.AnyName) w.T("ap.names.any"); else if (x.Patterns.Count > 0) w.Text(string.Join(", ", x.Patterns)); else w.T("ap.no_domains"); });
        if (basics) Fact("ap.mode", static (ref Html w, GrantView x) => w.T(ModeKey(x)));
        // the page of one app says each limit with its use today; the list's fold has no counts and keeps the one line
        if (basics && today is { } use)
        {
            Fact("ap.use.routes", static (ref Html w, GrantView x) => w.T("ap.use.of", ("n", x.RoutesUsed), ("max", x.MaxRoutes)));
            Fact("ap.use.new", (ref Html w, GrantView x) => w.T("ap.use.of", ("n", use.NewNames), ("max", x.NewNamesPerDay)));
            Fact("ap.use.changes", (ref Html w, GrantView x) => w.T("ap.use.of", ("n", use.Changes), ("max", x.ChangesPerDay)));
        }
        else if (basics) Fact("ap.limits", static (ref Html w, GrantView x) => w.T("ap.limits_line", ("max", x.MaxRoutes), ("new", x.NewNamesPerDay), ("changes", x.ChangesPerDay)));
        if (technical) Fact("ap.kind", static (ref Html w, GrantView x) => w.T(x.IsInstaller ? "ap.kind.installer" : x.IsSetup ? "ap.kind.setup" : "ap.kind.app"));
        if (technical && !g.IsInstaller && !g.IsSetup) Fact("ap.target_full", static (ref Html w, GrantView x) => { w.Open(Tag.Code); w.Text(x.UpstreamHost!); w.Text(":"); w.Text(Port(x)); w.Close(Tag.Code); if (x.UpstreamTls) { w.Text(" · "); w.T("rt.tls"); } });
        if (technical) Fact("ap.key_id", static (ref Html w, GrantView x) => { w.Open(Tag.Code); w.Text(x.KeyId); w.Close(Tag.Code); });
        new Facts([.. facts]).Write(ref h);
    }

    private static void Detail(ref Html h, GrantView g)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        May(ref h, g);
        new LinkButton("/apps/" + g.Id, "ap.more", ButtonKind.Neutral) { Mini = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.apps").HeadInBarOnly();
        page.Add(new ActionBar(null, null, new LinkButton("/apps/new", "ap.add", ButtonKind.Primary) { IconName = Ic.Plus }));
        if (_list.Blocked) page.Add(new Notice("warn", new T("ap.blocked")));
        page.Add(new Table<GrantView>(_list.Apps.Items, Columns, "ap.empty.title")
        {
            LabelKey = "nav.apps",
            Explorer = true,     // the table of the routes: its own panel with room at the edges (the owner: "viel zu nah am Rand")
            Key = "apps",
            Detail = static (ref Html h, GrantView g) => Detail(ref h, g),
            Empty = new EmptyState(Ic.Globe, "ap.empty.title", "ap.empty.text", "/apps/new", "ap.add"),
            Off = static g => !g.Enabled,
            Active = new TableActive<GrantView>("ap.active", static g => g.Enabled, static g => g.Id, "/apps/", "/active", _here),
            Actions = static (ref Html h, GrantView g) =>
            {
                RowAction.Link(ref h, "/apps/", g.Id, "/key", "ap.new_key", Ic.Key);
                RowAction.Link(ref h, "/apps/", g.Id, "/edit", "common.edit", Ic.Edit);
            },
        });
        page.Add(new Pager(_list.Apps.Next is { } next ? "/apps?after=" + next : null));
    }
}
