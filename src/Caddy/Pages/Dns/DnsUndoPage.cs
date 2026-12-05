using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Undo this change?": the question with what was changed, then (after the post) the preview of what the undo would write now, the names to confirm, and then the apply with the digest of the zone that was previewed, as for any other change. An undo works only at the provider
/// that made the change and only for what is still as it was left; the service says when there is nothing left to undo. A GET asks and never calls the provider.
/// </summary>
[Page("/domains/{id:guid}/dns/undo/{change:guid}", "dns.write", MaxBody = 8192)]
public sealed class DnsUndoPage(ReadDnsChange read, PreviewDnsUndo preview, UndoDnsChange undo) : Page
{
    private DnsChangeRow _change = null!;
    private Guid _domain;
    private DnsPreview? _preview;
    private DnsApplied? _applied;
    private Error? _error;
    private bool _changed, _ackMissing;

    public override async ValueTask Load(PageContext c)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(c.RouteGuid("change") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.DomainId != _domain) { c.Fail(Error.NotFound()); return; }
        _change = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        var changeId = c.RouteGuid("change") ?? Guid.Empty;
        var found = await c.Run(read, new ById(changeId));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        if (found.Value.DomainId != _domain) return PageResult.Fail(Error.NotFound());
        _change = found.Value;
        if (form.Get("do") != "apply") return await Preview(c, changeId);

        var names = form.GetAll("confirm");
        if (names.Count > 0 && form.Get("ack") != "1") { _ackMissing = true; return await Preview(c, changeId); }
        var sent = await c.Run(undo, new DnsOpsIn(changeId, null, form.Get("expect"), [.. names]));
        if (!sent.Ok)
        {
            if (sent.Error!.Code == "dns.changed_since_preview") { _changed = true; return await Preview(c, changeId); }
            _error = sent.Error;
            return PageResult.Render();
        }
        _applied = sent.Value;
        return PageResult.Render();
    }

    private async ValueTask<PageResult> Preview(PageContext c, Guid changeId)
    {
        var looked = await c.Run(preview, new ById(changeId));
        if (looked.Ok) _preview = looked.Value; else _error = looked.Error;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = $"/domains/{_domain}/dns/history";
        var action = $"/domains/{_domain}/dns/undo/{_change.Id}";
        if (_applied is { } applied)
        {
            page.Title("dp.result.title").AddDialog(new DialogCard("dp.result.title", DnsText.Tab(_domain), [new ResultBody(applied)], [], [new LinkButton(DnsText.Tab(_domain), "common.back", ButtonKind.Primary) { IconName = Ic.Left }], 'm'));
            return;
        }
        List<IComponent> body = [];
        if (_changed) body.Add(new Notice("warn", new T("err.dns.changed_since_preview")));
        if (_ackMissing) body.Add(new Notice("danger", new T("dn.ack.missing")));
        if (_error is { } error) body.Add(new RefusedNotice(error));
        if (_preview is { } pv)
        {
            body.Add(new Form(action, [new HiddenField("do", "apply"), new HiddenField("expect", pv.Digest), new PreviewBody(pv, _change.DomainName)]) { Id = "dialog-form", Layout = "stack" });
            page.Title("records.undo_title").AddDialog(new DialogCard("records.undo_title", back, [.. body], [],
                [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("dn.undo", ButtonKind.Primary) { FormId = "dialog-form", IconName = Ic.Refresh }]));
            return;
        }
        if (_error is not null) { page.Title("records.undo_title").AddDialog(new DialogCard("records.undo_title", back, [.. body], [], [new LinkButton(back, "common.back", ButtonKind.Primary) { IconName = Ic.Left }])); return; }
        // the question: what the change was, and a button that asks the provider what the undo would write
        body.Add(new ChangeList(_change.Changes, _change.DomainName));
        body.Add(new El(Tag.P, new T("dn.undo.ask")).Class("muted"));
        page.Title("records.undo_title").AddDialog(new DialogCard("records.undo_title", back,
            [.. body, new Form(action, new HiddenField("do", "preview")) { Id = "dialog-form", Layout = "" }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("dn.undo_look", ButtonKind.Primary) { FormId = "dialog-form", IconName = Ic.Refresh }]));
    }
}
