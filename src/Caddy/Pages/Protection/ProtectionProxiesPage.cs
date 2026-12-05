using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The front proxies the guard believes (<c>guard.trustedProxy</c>, 0.x kept it in its generic settings): the addresses or networks of the proxies in front of this one, one to a line. Only from them does the proxy take the visitor's address from <c>X-Forwarded-For</c>, so a list that is
/// too wide lets a visitor choose the address the guard sees: the rule of the setting refuses a network wider than a /8 (IPv4) or a /32 (IPv6) and more than twenty lines, and the wrong line stands at the field. Saved through the service of the protection's settings (the same rules, the same
/// permission as the rules beside it); it takes effect with the next apply, like the limiter.
/// </summary>
[Page("/protection/proxies", "protection.write", MaxBody = 8192)]
public sealed class ProtectionProxiesPage(ReadFrontProxies read, SaveProtectionSettings save) : Page
{
    private FrontProxies _data = new([]);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var lines = form.Get(ProtectionSettings.GuardTrusted).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var change = lines.Length == 0 ? SettingChange.Reset(ProtectionSettings.GuardTrusted) : new SettingChange(ProtectionSettings.GuardTrusted, JsonSerializer.Serialize(lines));
        var result = await c.Run(save, new SaveSettingsInput([change]));
        return result.Ok ? PageResult.Redirect("/protection/rules", "pr.next_apply") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.proxies.head").Back("/protection/rules");
        page.Layout("narrow stack");
        page.Add(new Card(null,
            new Form("/protection/proxies",
                new FormControl(ProtectionSettings.GuardTrusted, "pr.proxies.label", Form, ControlKind.Multiline, start: string.Join('\n', _data.Items)).Placeholder("pr.proxies.ph").Raw(),
                new El(Tag.P, new T("pr.proxies.text")).Class("pr-note"),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }, new LinkButton("/protection/rules", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions"))));
    }
}
