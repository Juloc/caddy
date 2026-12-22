using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Base.Web.Settings;

namespace StartApp.Items;

/// <summary>
/// The settings of the start app: the list of areas (a phone; a wide screen goes to the first area) and nothing else (decision 859). The person's own switch for the AI is a tab of the area AI (<see cref="AiCard"/> at <c>/settings/ai</c>).
/// The account, the devices, the people and the installation are pages of the base. Any signed-in person may change their own settings, whatever the role.
/// </summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
