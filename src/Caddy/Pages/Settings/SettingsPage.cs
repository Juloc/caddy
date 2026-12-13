using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;

namespace Caddy.Pages;

/// <summary>
/// The settings of Caddy (<c>/settings</c>, the place at the foot of the menu): the base's appearance card for every signed-in person (light or dark, a colour of their own, the language: it posts to the base's own address and leads back here), the person's own account, and, for
/// those who may, the ways to the proxy's settings (<c>/settings/proxy</c>), the people, the hub, the installation and the move from the old app. Nothing is read: the page is the frame and the links, so it costs no service call (the appearance card has what it needs in the caller).
/// </summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    private Caller _caller = null!;
    private readonly List<SettingsLink> _you = [], _admin = [];

    public override ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        _you.Add(new SettingsLink("/account", "st.account", "st.account_line", Ic.User));
        // "Administration" (UI-12): the proxy's settings, the people, the connections and the installation, for those who may
        if (c.Allows(BasePermissions.Settings)) _admin.Add(new SettingsLink("/settings/proxy", "ps.title", "st.proxy_line", Ic.Sliders));
        if (c.Allows(BasePermissions.People)) _admin.Add(new SettingsLink("/people", "set.people", "set.people.line", Ic.User));
        if (c.Allows(BasePermissions.Settings))
        {
            _admin.Add(new SettingsLink("/settings/connections", "set.hub", "set.hub.line", Ic.Key));
            _admin.Add(new SettingsLink("/settings/installation", "st.installation", "st.installation_line", "database"));
        }
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("columns");
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
        page.Add(new Card("set.g.you", new SettingsLinks(_you)));
        if (_admin.Count > 0) page.Add(new Card("set.g.admin", new SettingsLinks(_admin)));
    }
}

/// <summary>A way to another settings page: where it leads, its title, its line and its icon.</summary>
internal readonly record struct SettingsLink(string Href, string TitleKey, string LineKey, string Icon);

/// <summary>A list of ways to other pages, each with its icon, its title and one line. // stopgap: belongs in base (CODE-07): the base's own settings pages have no list of links to put an app's pages beside them.</summary>
internal sealed class SettingsLinks(IReadOnlyList<SettingsLink> links) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/SettingsPage.css");
        h.Open(Tag.Ul); h.Class("st-links"u8);
        foreach (var link in links)
        {
            h.Open(Tag.Li);
            h.Open(Tag.A); h.Set(Attr.Href, link.Href);
            h.Open(Tag.Span); h.Class("st-icon"u8); Icon.Write(ref h, link.Icon); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("st-text"u8);
            h.Open(Tag.Strong); h.T(link.TitleKey); h.Close(Tag.Strong);
            h.Open(Tag.Span); h.Class("muted"u8); h.T(link.LineKey); h.Close(Tag.Span);
            h.Close(Tag.Span);
            Icon.Write(ref h, Ic.Right);
            h.Close(Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
