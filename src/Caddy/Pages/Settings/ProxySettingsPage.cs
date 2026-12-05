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
/// Each card is its own form that posts to this page (<c>?g=&lt;card&gt;</c>) and saves through <c>SaveInstallationSettings</c>, whose rules decide what is stored (OPS-03): a wrong value is named at its field and nothing of that card is saved. A field left empty (or set to its default) takes
/// the setting back to its default. The card that was posted shows what was entered; the others show what is stored. The base's own pages for the installation stay where they are (<c>/settings/installation</c>, the connections, the people).
/// </summary>
[Page("/settings/proxy", BasePermissions.Settings, MaxBody = 16384)]
public sealed class ProxySettingsPage(ReadInstallationSettings read, SaveInstallationSettings save, SettingRules rules) : Page
{
    private IReadOnlyDictionary<string, string> _stored = new Dictionary<string, string>();

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _stored = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (ProxySettingGroups.Cards.FirstOrDefault(x => x.Id == c.Query("g")) is not { } card) return PageResult.Fail(Error.NotFound());
        // the card is read with the rules of the app, so every wrong field of it is named at once and nothing is saved (FORM-02); a switch or a text a form leaves out is the form's own doing: the browser always posts the whole card
        var (input, error) = SettingsGroup.Read(form, card.Fields, rules, SettingScope.Instance);
        if (error is not null) return PageResult.Again(error);
        var changes = Defaulted(input!.Changes, card.Fields).ToList();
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
        page.Title("ps.title").Sub("ps.sub").Back("/settings").Layout("columns");
        foreach (var card in ProxySettingGroups.Cards)
        {
            // each card is a form with its own id: only the card that was posted shows what was entered and its failure, the others show what is stored
            page.Add(new SettingsGroup(card.TitleKey, card.Fields, _stored, Form, "/settings/proxy?g=" + card.Id) { Id = card.Id });
        }
        page.Add(new Card("ps.g.protection", new El(Tag.P, new T("ps.protection_note")), new El(Tag.Div, new LinkButton("/protection/rules", "ps.protection_rules", ButtonKind.Neutral) { IconName = Ic.Shield }, new LinkButton("/protection/lists", "ps.protection_lists", ButtonKind.Neutral) { IconName = Ic.List }).Class("form-actions")));
    }
}
