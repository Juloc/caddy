using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>Takes one waiting change back (the button beside it on the tab). It takes no get; only this person's own change is removed.</summary>
[Page("/domains/{id:guid}/dns/unstage", "dns.write", PostOnly = true, MaxBody = 4096)]
public sealed class DnsUnstagePage(UnstageDns unstage) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (Guid.TryParse(form.Get("item") is { Length: > 0 } posted ? posted : c.Query("item"), out var item))
        {
            var result = await c.Run(unstage, new ById(item));
            if (!result.Ok) return PageResult.From(result.Error!);
        }
        return PageResult.Redirect(DnsText.Tab(c.RouteGuid("id") ?? Guid.Empty));
    }

    public override void Define(PageBody page) { }
}

/// <summary>Throws away every change of this person that waits for the domain ("Discard"). It takes no get.</summary>
[Page("/domains/{id:guid}/dns/discard", "dns.write", PostOnly = true, MaxBody = 4096)]
public sealed class DnsDiscardPage(ClearStagedDns clear) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(clear, new ById(id));
        return result.Ok ? PageResult.Redirect(DnsText.Tab(id)) : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) { }
}
