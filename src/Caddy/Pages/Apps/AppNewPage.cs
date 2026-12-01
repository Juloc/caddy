using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Connect app" as a dialog page (DIALOG-01). A wrong input shows the form again with every wrong field named (FORM-02). The answer to a good one is the page that shows the app's key once (the key is never stored, only its hash): it is the answer of the post itself, not a
/// redirect, so it is in no address, no history and no later request; a reload asks the question again.
/// </summary>
[Page("/apps/new", "apps.manage", MaxBody = 8192)]
public sealed class AppNewPage(ReadAppForm read, CreateGrant create) : Page
{
    private AppForm _form = new(null, [], false);
    private GrantMade? _made;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AppFormQuery(null));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _form = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(create, AppFormView.Request(form, null, true));
        if (!result.Ok) return AppFormView.Refusal(result.Error!);   // the form is shown again: its page is loaded again, with the domains to choose from
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_made is { } made) { page.Title("ap.key.heading").AddDialog(new AppKeyDialog(made.Grant.Label, made.Key, "/apps")); return; }
        page.Title("ap.new").AddDialog(AppFormView.Dialog("ap.new", "/apps/new", "/apps", Form, null, _form.Domains, _form.MoreDomains, null));
    }
}
