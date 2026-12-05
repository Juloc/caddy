using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New key": asks how long the old one may live on (ten more minutes so the app can switch without a gap, or none for a key that was stolen), then shows the new one once, as the answer of the post (see <see cref="AppNewPage"/>). A visit makes nothing: the question comes first.
/// </summary>
[Page("/apps/{id:guid}/key", "apps.manage", MaxBody = 4096)]
public sealed class AppKeyPage(ReadAppForm read, RotateGrantKey rotate) : Page
{
    private AppForm _form = new(null, [], false);
    private KeyRotated? _made;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AppFormQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _form = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var known = await c.Run(read, new AppFormQuery(id));
        if (!known.Ok) return PageResult.Fail(known.Error!);
        _form = known.Value;
        var result = await c.Run(rotate, new RotateIn(id, form.Get("overlap") != "no"));
        if (!result.Ok) return PageResult.Fail(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var g = _form.Grant!;
        if (_made is { } made) { page.Title("ap.key.heading").AddDialog(new AppKeyDialog(g.Label, made.Key, $"/apps/{g.Id}")); return; }
        const string id = "key-form";
        page.Title("ap.rotate.heading").AddDialog(new DialogCard("ap.rotate.heading", $"/apps/{g.Id}",
            [
                new El(Tag.Div,     // one stack: the sentences and the choice have room between them
                    new El(Tag.P, new Say("ap.rotate.for", ("name", g.Label))).Class("muted"),
                    new El(Tag.P, new T("ap.rotate.text")).Class("muted"),
                    new Form($"/apps/{g.Id}/key", new ChoiceTiles("overlap", "ap.rotate.old", Form, [new Tile("yes", "ap.rotate.overlap", "ap.rotate.overlap.line"), new Tile("no", "ap.rotate.now", "ap.rotate.now.line")], "yes")) { Id = id }).Class("stack"),
            ], [], [new LinkButton($"/apps/{g.Id}", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("ap.new_key", ButtonKind.Primary) { FormId = id, IconName = Ic.Key }], 's'));
    }
}
