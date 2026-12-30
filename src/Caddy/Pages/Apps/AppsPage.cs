using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Apps;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The apps of the family that may ask this proxy for routes of their own (milestone 7): folding cards (<see cref="RecordCard"/>) with the target and the last call under the name, the routes against the maximum and the refused calls, "New key",
/// "Edit" and the switch; open, what the app may do, its routes and its last calls. Two reads for the whole page (the grants, then the contents of all cards). Everything an app sends (names, hosts, results) is shown as text only (SEC-05).
/// </summary>
[Budget(Kb = 150)]       // twenty cards with up to five routes and four calls each
[Page("/apps", "apps.manage")]
public sealed class AppsPage(ReadAppList read, ReadAppCards cards) : Page
{
    private const string Set = "fold-apps";

    private AppList _list = new(new Page<GrantView>([], null), false);
    private AppCards _cards = new(new Dictionary<Guid, AppCard>());
    private bool[] _open = [];
    private string _here = "/apps";
    private bool _openRoutes;

    public override async ValueTask Load(PageContext c)
    {
        _here = c.Here;
        _openRoutes = c.Allows("proxy.read");
        var result = await c.Run(read, new PageIn(AppRows.PerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _open = [.. _list.Apps.Items.Select((g, i) => Folds.IsOpen(c, Set, i, g.Id))];
        if (_list.Apps.Items.Count == 0) return;
        var contents = await c.Run(cards, new AppCardsQuery(_list.Apps.Items));
        if (!contents.Ok) { c.Fail(contents.Error!); return; }
        _cards = contents.Value;
    }

    /// <summary>A port is written as it is typed, never with a thousands separator.</summary>
    private static string Port(GrantView g) => (g.UpstreamPort ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string ModeKey(GrantView g) => g.Mode switch { "protected" => "ap.mode.protected", "any" => "ap.mode.any", _ => "ap.mode.public" };

    /// <summary>What the app may do, as the open card and the head of its page: the facts of the grant.</summary>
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

    private RecordCard Card(GrantView g, bool isOpen)
    {
        var card = _cards.ByGrant.GetValueOrDefault(g.Id) ?? new AppCard([], [], 0);
        var page = "/apps/" + g.Id;
        return new RecordCard(g.Label)
        {
            Open = isOpen,
            Off = !g.Enabled,
            Data = [.. Folds.Data(g.Id, Set), .. g.Enabled ? Array.Empty<(string, string)>() : [("data-off", "1")]],
            Lead = new Avatar(g.Label),
            Sub = new Markup((ref Html h) =>
            {
                h.Use("p/Fold.js");
                if (g.IsInstaller) h.T("ap.kind.installer.short");
                else if (g.IsSetup) h.T("ap.kind.setup.short");
                else h.Text(g.UpstreamHost + ":" + Port(g));
                h.Text(" · ");
                if (g.LastCallAt is { } at) { h.T("ap.last_call"); h.Text(" "); h.Ago(at); } else h.T("ap.never_called");
                if (g.Waiting > 0) { h.Text(" · "); h.T("ap.waiting", ("n", g.Waiting)); }
            }),
            Numbers =
            [
                new CardNumber(new Markup((ref Html h) => { h.Open(Tag.Strong); h.Num(g.RoutesUsed); h.Close(Tag.Strong); h.Text(" "); h.T("ap.of", ("max", g.MaxRoutes)); }), "nav.routes"),
                new CardNumber(new Markup((ref Html h) => h.Num(card.Refused)), "ap.refused", card.Refused > 0 ? page + "?calls=all" : null),
            ],
            Keys =
            [
                new LinkButton(page + "/key", "ap.new_key", ButtonKind.Quiet) { IconName = Ic.Key, IconOnly = true },
                new LinkButton(page + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true },
                Switch(g),
            ],
            Columns =
            [
                new("ap.may", new Markup((ref Html h) => { May(ref h, g, true, false); new Muted(new Markup((ref Html w) => { w.T("ap.key_id"); w.Text(": " + g.KeyId); })).Write(ref h); })),
                new("ap.its_routes", new Markup((ref Html h) => Routes(ref h, g, card, page))),
                new("ap.last_calls", new Markup((ref Html h) => Calls(ref h, card))),
            ],
            Foot = new MoreLink(page, "ap.more"),
        };
    }

    /// <summary>The switch: a small form that posts <c>active</c> and where to come back to (switching off asks first).</summary>
    private Form Switch(GrantView g) => new($"/apps/{g.Id}/active", new HiddenField("next", _here), new Markup((ref Html h) =>
    {
        h.Open(Tag.Button); h.Class("switch"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "active"); h.Set(Attr.Value, g.Enabled ? "0" : "1");
        h.Set(Attr.Role, "switch"); h.Set(Attr.AriaChecked, g.Enabled ? "true" : "false"); h.AttrT(Attr.AriaLabel, "ap.active"); h.AttrT(Attr.Title, "ap.active");
        h.Open(Tag.Span); h.Class("sw"u8); h.Close(Tag.Span);
        h.Close(Tag.Button);
    })) { Layout = "" };

    private void Routes(ref Html h, GrantView g, AppCard card, string page)
    {
        if (card.Routes.Count == 0) { new Muted("ap.no_routes").Write(ref h); return; }
        foreach (var r in card.Routes)
        {
            new CardLine(new AddressText(r.Host),
                new Markup((ref Html w) =>
                {
                    if (r.Upstream is { } target) w.Text(target);
                    if (r.State == AppStates.Refused && r.Reason is { } why) { w.Text(" · "); AppPage.TextOr(ref w, "ap.reason." + why, why); }
                }),
                new Markup((ref Html w) =>
                {
                    if (r.State == AppStates.Active) Health.Pill(ref w, r.Target);
                    else StateTag.Write(ref w, AppPage.Tone(r.State) switch { "ok" => "ok", "danger" => "blocked", _ => "warn" }, "ap.state." + r.State, icon: r.State == AppStates.Refused ? Ic.XCircle : Ic.Clock, even: false);
                })) { Href = _openRoutes ? "/routes/" + r.RouteId.ToString("D") : null }.Write(ref h);
        }
        if (g.RoutesUsed > card.Routes.Count) new LinkButton(page, "dm.all_routes", ButtonKind.Neutral) { Mini = true, Words = [("n", g.RoutesUsed.ToString(System.Globalization.CultureInfo.InvariantCulture))] }.Write(ref h);
    }

    private static void Calls(ref Html h, AppCard card)
    {
        if (card.Calls.Count == 0) { new Muted("ap.no_calls").Write(ref h); return; }
        foreach (var a in card.Calls)
        {
            var bad = AppPage.Bad(a);
            var colon = a.Result.IndexOf(':');
            var word = colon < 0 ? a.Result : a.Result[..colon];
            new CardLine(new Markup((ref Html w) => AppPage.CallTitle(ref w, a)),
                new Markup((ref Html w) =>
                {
                    w.Ago(a.At);
                    if (colon >= 0) { var why = a.Result[(colon + 1)..]; w.Text(" · "); AppPage.TextOr(ref w, "ap.reason." + why, why); }
                }),
                new Markup((ref Html w) =>
                {
                    if (w.Texts.Has("ap.res." + word)) StateTag.Write(ref w, bad ? "blocked" : "ok", "ap.res." + word, icon: bad ? Ic.XCircle : Ic.CheckCircle, even: false);
                    else w.Text(word);
                })).Write(ref h);
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.apps").Layout("stack");
        if (_list.Apps.Items.Count > 0) page.CompactHead();
        page.Add(new ActionBar(null, null, new LinkButton("/apps/new", "ap.add", ButtonKind.Primary) { IconName = Ic.Plus }));
        if (_list.Blocked) page.Add(new Notice("warn", new T("ap.blocked")));
        for (var i = 0; i < _list.Apps.Items.Count; i++) page.Add(Card(_list.Apps.Items[i], _open[i]));
        if (_list.Apps.Items.Count == 0) page.Add(new EmptyState(Ic.Globe, "ap.empty.title", "ap.empty.text", "/apps/new", "ap.add"));
        page.Add(new Pager(_list.Apps.Next is { } next ? "/apps?after=" + next : null));
    }
}
