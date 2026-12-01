using Base.Service;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The address of the app (<c>/</c>): it leads on to the start page of the app, the overview (<see cref="BaseAppOptions.Start"/>), so the address people and scripts know still opens it.
/// </summary>
[Page("/", Permissions.Session)]
public sealed class StartPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect(CaddyHost.Options.Start);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}
