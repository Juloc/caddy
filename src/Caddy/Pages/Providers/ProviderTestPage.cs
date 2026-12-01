using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Test" of a provider: the question first (the test reads the records and then writes one test record and deletes it again), then the answer as a page with the two steps and how each went. 0.x changed the states in place while it ran; a page shows the
/// end, after the post (PageResult.Render). Nothing is kept: a second look at the account is the table's two states.
/// </summary>
[Page("/providers/{id:guid}/test", "dns.write", MaxBody = 4096)]
public sealed class ProviderTestPage(ReadProvider read, TestProvider test, TestProviderWrite testWrite) : Page
{
    private ProviderRow _row = null!;
    private ProviderTestResult? _readResult;
    private WriteTestResult? _writeResult;
    private Error? _writeRefused;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        _row = found.Value;
        var tested = await c.Run(test, new ById(id));
        if (!tested.Ok) return PageResult.Fail(tested.Error!);
        _readResult = tested.Value;
        // the write test needs a domain that uses the provider and a read that went well
        if (_readResult.Ok && _row.Domains.FirstOrDefault(d => d.Enabled) is { } domain)
        {
            var written = await c.Run(testWrite, new WriteTestBody(id, domain.Id, true));
            if (written.Ok) _writeResult = written.Value; else _writeRefused = written.Error;
        }
        return PageResult.Render();
    }

    private sealed class Outcome(ProviderTestResult read, WriteTestResult? write, Error? writeRefused) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("facts"u8);
            h.Open(Tag.Dt); h.T("pv.read"); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            if (read.Ok) Badge.Write(ref h, "pv.test_ok", "ok"); else Failed(ref h, read.Code ?? read.Domains.FirstOrDefault(d => !d.Ok)?.Code);
            h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("pv.write"); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            if (!read.Ok) Badge.Write(ref h, "pv.not_tried", "");
            else if (write is null && writeRefused is null) Badge.Write(ref h, "pv.no_domain", "");
            else if (writeRefused is { } refused) Failed(ref h, refused.Code);
            else if (write!.Ok) Badge.Write(ref h, "pv.test_ok", "ok");
            else
            {
                h.Open(Tag.Span); h.Class("badge"u8); h.Class("danger"u8);
                if (write.Left is { } left) h.T("provider.write.failed", "left", left); else h.T("provider.write.failed_clean");
                h.Close(Tag.Span);
            }
            h.Close(Tag.Dd);
            h.Close(Tag.Dl);
        }

        private static void Failed(ref Html h, string? code)
        {
            h.Open(Tag.Span); h.Class("badge"u8); h.Class("danger"u8);
            if (code is null || !h.TryT("err." + code)) h.T("pv.failed");
            h.Close(Tag.Span);
        }
    }

    public override void Define(PageBody page)
    {
        var p = _row.Provider;
        if (_readResult is null)
        {
            page.Title("pv.test_head").AddDialog(new Confirm("pv.test_head", "pv.test_ask", "name", p.Label, "pv.test", $"/providers/{p.Id}/test", "/providers", danger: false) { });
            return;
        }
        page.TitleOf(p.Label).Back("/providers").Layout("narrow stack");
        page.Add(new Card("pv.test_done", new Outcome(_readResult, _writeResult, _writeRefused)));
        page.Add(new El(Tag.Div, new LinkButton("/providers", "common.back", ButtonKind.Quiet) { IconName = Ic.Left }).Class("cluster"));
    }
}
