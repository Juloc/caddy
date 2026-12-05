using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Preview and apply": the way from the changes that wait to the provider, in two posts and a page of the result. The first post reads the live zone (one login at the provider) and shows what would be sent, the warnings and the names to confirm; the second sends exactly
/// that, with the digest of the zone that was previewed. If the zone changed in between the provider is not written to and the preview is made again for the person to look at (the safety of 0.x stays). Whatever the provider answered, the changes that waited are done with:
/// they are cleared, and the history holds what was sent. A GET leads back to the tab: nothing is previewed without a post.
/// </summary>
[Page("/domains/{id:guid}/dns/review", "dns.write", MaxBody = 8192)]
public sealed class DnsReviewPage(ReadDnsStaged staged, PreviewDnsChange preview, ApplyDnsChange apply, ClearStagedDns clear) : Page
{
    private Guid _domain;
    private string _name = "";
    private DnsPreview? _preview;
    private DnsApplied? _applied;
    private Error? _error;
    private bool _changed, _ackMissing;

    public override ValueTask Load(PageContext c)
    {
        c.Redirect(DnsText.Tab(c.RouteGuid("id") ?? Guid.Empty));
        return ValueTask.CompletedTask;
    }

    private async ValueTask<PageResult> Preview(PageContext c, IReadOnlyList<RecordOp> ops)
    {
        var looked = await c.Run(preview, new DnsOpsIn(_domain, [.. ops], null, null));
        if (looked.Ok) _preview = looked.Value; else _error = looked.Error;
        return PageResult.Render();
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        var waiting = await c.Run(staged, new ById(_domain));
        if (!waiting.Ok) return PageResult.Fail(waiting.Error!);
        _name = waiting.Value.DomainName;
        var ops = waiting.Value.Items.SelectMany(i => i.Ops).ToList();
        if (ops.Count == 0) return PageResult.Redirect(DnsText.Tab(_domain));
        if (form.Get("do") != "apply") return await Preview(c, ops);

        var names = form.GetAll("confirm");
        if (names.Count > 0 && form.Get("ack") != "1") { _ackMissing = true; return await Preview(c, ops); }
        var sent = await c.Run(apply, new DnsOpsIn(_domain, [.. ops], form.Get("expect"), [.. names]));
        if (!sent.Ok)
        {
            if (sent.Error!.Code == "dns.changed_since_preview") _changed = true;
            else { _error = sent.Error; return PageResult.Render(); }
            return await Preview(c, ops);
        }
        _applied = sent.Value;
        await c.Run(clear, new ById(_domain));                        // sent, whatever came of it: the history holds it, the list does not
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = DnsText.Tab(_domain);
        var title = "dp.review_title";
        if (_applied is { } applied)
        {
            page.Title("dp.result.title").AddDialog(new DialogCard("dp.result.title", back, [new ResultBody(applied)], [],
                [new LinkButton(back, "common.back", ButtonKind.Primary) { IconName = Ic.Left }, new LinkButton($"/domains/{_domain}/dns/history", "dn.history", ButtonKind.Quiet) { IconName = Ic.Clock }]));
            return;
        }
        List<IComponent> body = [];
        if (_changed) body.Add(new Notice("warn", new T("err.dns.changed_since_preview")));
        if (_ackMissing) body.Add(new Notice("danger", new T("dn.ack.missing")));
        if (_error is { } error) body.Add(new RefusedNotice(error));
        if (_preview is { } pv)
        {
            body.Add(new Form($"/domains/{_domain}/dns/review", [new HiddenField("do", "apply"), new HiddenField("expect", pv.Digest), new PreviewBody(pv, _name)]) { Id = "dialog-form", Layout = "stack" });
            page.Title(title).AddDialog(new DialogCard(title, back, [.. body], [],
                [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("dn.write", ButtonKind.Primary) { FormId = "dialog-form", IconName = Ic.Check }], 'l'));
            return;
        }
        page.Title(title).AddDialog(new DialogCard(title, back, [.. body], [], [new LinkButton(back, "common.back", ButtonKind.Primary) { IconName = Ic.Left }], 'l'));
    }
}
