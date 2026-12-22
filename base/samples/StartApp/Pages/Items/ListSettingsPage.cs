using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Base.Web.Settings;

namespace StartApp.Items;

/// <summary>
/// The setting of the list, the app's own area of the settings (decision 859: a wide screen opens the first area, so the app's own setting has an area of its own and stands first): one card with the person's
/// own switch "Hide what is done". Any signed-in person may change their own setting, whatever the role.
/// </summary>
[Page("/settings/list", Permissions.Session, MaxBody = 4096)]
public sealed class ListSettingsPage(ReadListSettings readList, SaveSettings save) : Page
{
    private bool _hideDone;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(readList, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _hideDone = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new SaveSettingsInput([SettingChange.Flag("items.hideDone", form.Get("hideDone") == "1")]));
        return result.Ok ? PageResult.Redirect("/settings/list", "hint.settings_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.list").Layout("narrow stack");
        page.Add(new Card(null,
            new Form("/settings/list", new FormSwitch("hideDone", "items.hide_done", Form, _hideDone, "settings.hide_done_hint")) { Id = "list-settings" }));
        // the save step is the page's action pill; its button names the form, so it works without script
        page.Add(new ActionBar(null, null, new LinkButton("/settings/list", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = "list-settings", IconName = Ic.Check }) { Pill = true, ShowOnChangeOf = "list-settings" });
    }
}
