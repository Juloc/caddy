using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The gateway addresses of Docker networks the app does not see (<c>proxy.gateways</c>), one to a line: a request from one of these addresses is never the home network and never exempt from the country rule. The app finds the gateways of its own networks itself and shows them on
/// the exceptions page; this list only adds. Saved through the service of the protection's settings (the rule of the setting: single addresses, at most twenty); it takes effect with the next apply.
/// </summary>
[Page("/protection/gateways", "protection.write", MaxBody = 8192)]
public sealed class ProtectionGatewaysPage(ReadGateways read, SaveProtectionSettings save) : Page
{
    private GatewayLists _data = new([], []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var lines = form.Get(ProxySettingRules.Gateways).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var change = lines.Length == 0 ? SettingChange.Reset(ProxySettingRules.Gateways) : new SettingChange(ProxySettingRules.Gateways, JsonSerializer.Serialize(lines));
        var result = await c.Run(save, new SaveSettingsInput([change]));
        return result.Ok ? PageResult.Redirect("/protection/exceptions", "pr.next_apply") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.gw.head").Back("/protection/exceptions");
        page.Layout("narrow stack");
        page.Add(new Card(null,
            new Form("/protection/gateways",
                new FormControl(ProxySettingRules.Gateways, "pr.gw.label", Form, ControlKind.Multiline, start: string.Join('\n', _data.Own)).Placeholder("pr.gw.ph").Raw(),
                new El(Tag.P, new T("pr.gw.text")).Class("pr-note"),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }, new LinkButton("/protection/exceptions", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions"))));
    }
}
