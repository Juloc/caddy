using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;

namespace Caddy.Pages;

/// <summary>
/// The proxy's own settings: Caddy's settings of the installation in cards that go together (certificates, the sign-in address, the connection to the proxy, DDNS, custom routes, the statistics, the names apps may not take). The protection's own settings (the limiter, the four rules, the block lists, the countries) are on the Protection pages, one place for each setting; a card here leads to them.
/// One form holds every card, in one column, and its one save is the button at the end of the page; it posts to this page and saves through <c>SaveInstallationSettings</c>, whose rules decide what is stored (OPS-03): a wrong value is named at its field and nothing is saved. A field left empty (or set to its default) takes
/// the setting back to its default. What was posted shows what was entered. The base's own pages for the installation stay where they are (<c>/settings/installation</c>, the connections, the people).
/// </summary>
[Page("/settings/proxy", BasePermissions.Settings, MaxBody = 16384)]
public sealed class ProxySettingsPage(ReadInstallationSettings read, SaveInstallationSettings save, SettingRules rules, Caddy.Services.ReadAddressDomains readDomains) : Page
{
    private IReadOnlyDictionary<string, string> _stored = new Dictionary<string, string>();
    private IReadOnlyList<string> _domains = [];

    private string? StoredDomain => _stored.TryGetValue(Caddy.Apps.AppStore.ProposalDomainKey, out var json) ? JsonSerializer.Deserialize<string>(json) : null;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _stored = result.Value;
        var domains = await c.Run(readDomains, default);
        if (domains.Ok) _domains = domains.Value;
    }

    /// <summary>
    /// The page's one form posts here with no <c>g</c>: every card is read with the rules of the app, so every wrong field of the whole page is named at once and nothing is saved (FORM-02); a switch or a text the form leaves out is the form's own doing: the browser always posts the
    /// whole form. <c>?g=&lt;card&gt;</c> still saves one card alone (the same rules), for a script or a client that posts one group.
    /// </summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var group = c.Query("g");
        var cards = group is null ? ProxySettingGroups.Cards : [.. ProxySettingGroups.Cards.Where(x => x.Id == group)];
        if (cards.Count == 0) return PageResult.Fail(Error.NotFound());
        var domains = await c.Run(readDomains, default);
        if (!domains.Ok) return PageResult.Fail(domains.Error!);
        _domains = domains.Value;
        // the choice is one of the domains that are on (or none): a name typed by hand is refused at its field
        var fields = cards.SelectMany(card => ProxySettingGroups.WithDomains(card, _domains, null).Fields).ToList();
        var (input, error) = SettingsGroup.Read(form, fields, rules, SettingScope.Instance);
        if (error is not null) return PageResult.Again(error);
        var changes = Defaulted(input!.Changes, fields).ToList();
        var result = await c.Run(save, new SaveSettingsInput(changes));
        return result.Ok ? PageResult.Redirect("/settings/proxy", "settings.saved") : PageResult.Again(result.Error!);
    }

    /// <summary>A setting that is set to what its default is takes the setting back (as 0.x did): the default of the code then stays the default, and a stored value does not pin it.</summary>
    internal static IEnumerable<SettingChange> Defaulted(IReadOnlyList<SettingChange> changes, IReadOnlyList<SettingField> fields)
    {
        var byKey = fields.ToDictionary(f => f.Key);
        foreach (var change in changes)
        {
            var f = byKey[change.Key];
            var same = change.Json is not null && f.Kind switch
            {
                SettingKind.Switch => change.Json == f.Default,
                SettingKind.Number => change.Json == f.Default,
                SettingKind.Choice => change.Json == JsonSerializer.Serialize(f.Default),
                _ => false,
            };
            yield return same ? SettingChange.Reset(change.Key) : change;
        }
    }

    public override void Define(PageBody page)
    {
        // one column of about 720 px (UI-27): the groups are cards under each other, in ONE form, and the one save is the button at the end of the page (UI-25, UI-26)
        page.Title("ps.title").Sub("ps.sub").Back("/settings").Layout("narrow stack");
        page.Add(new SettingsForm([.. ProxySettingGroups.Cards.Select(card => ProxySettingGroups.WithDomains(card, _domains, StoredDomain).ToSection())], _stored, Form, "/settings/proxy"));
        page.Add(new Card("ps.g.protection", new El(Tag.Div, new El(Tag.P, new T("ps.protection_note")), new El(Tag.Div, new LinkButton("/protection/rules", "ps.protection_rules", ButtonKind.Neutral) { IconName = Ic.Shield }, new LinkButton("/protection/lists", "ps.protection_lists", ButtonKind.Neutral) { IconName = Ic.List }).Class("form-actions")).Class("stack")));
        // a row of its own at the end of the page, not a bar floating over the fields (user test U11: at 375 the bar covered a heading and a label)
        page.Add(new El(Tag.Div, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = SettingsForm.DefaultId }).Class("form-actions"));
    }
}
