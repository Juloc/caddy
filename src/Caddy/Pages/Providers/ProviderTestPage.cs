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
            new Facts(
                ("pv.read", new Markup((ref Html w) => { if (read.Ok) Badge.Write(ref w, "pv.test_ok", "ok"); else Failed(ref w, read.Code ?? read.Domains.FirstOrDefault(d => !d.Ok)?.Code); })),
                ("pv.write", new Markup((ref Html w) =>
                {
                    if (!read.Ok) Badge.Write(ref w, "pv.not_tried", "");
                    else if (write is null && writeRefused is null) Badge.Write(ref w, "pv.no_domain", "");
                    else if (writeRefused is { } refused) Failed(ref w, refused.Code);
                    else if (write!.Ok) Badge.Write(ref w, "pv.test_ok", "ok");
                    else Badge.OfText(write.Left is { } left ? Text(ref w, "provider.write.failed", ("left", left)) : Text(ref w, "provider.write.failed_clean"), BadgeKind.Danger).Write(ref w);
                }))).Write(ref h);
        }

        private static string Text(ref Html h, string key, params (string Name, string Value)[] values)
        {
            var text = System.Text.Encoding.UTF8.GetString(h.Texts.Get(key));
            foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
            return text;
        }

        private static void Failed(ref Html h, string? code) =>
            Badge.Write(ref h, code is not null && h.Texts.Has("err." + code) ? "err." + code : "pv.failed", "danger");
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
        page.Add(new LinkButton("/providers", "common.back", ButtonKind.Quiet) { IconName = Ic.Left });
    }
}
