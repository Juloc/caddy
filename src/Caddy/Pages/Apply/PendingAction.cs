using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// What waits for an apply, as an action of the page (the owner: "if, then it is an action, in the action pill"): a key "Review (52)" beside the page's main action, behind the "⋮" on a phone. Nothing waits, or the person may not apply: no key.
/// The pages of the routes, the domains, the certificates and the overview count it while they load.
/// </summary>
internal static class PendingAction
{
    public static async ValueTask<int> Count(PageContext c, CountPending count)
    {
        if (!c.Allows("proxy.apply")) return 0;
        var result = await c.Run(count, default(None));
        return result.Ok ? result.Value.Count : 0;
    }

    /// <summary>The key, or null when nothing waits.</summary>
    public static LinkButton? Key(int pending) =>
        pending <= 0 ? null : new LinkButton("/apply", "apply.review_n", ButtonKind.Tonal) { IconName = Ic.Send, Words = [("n", pending.ToString(System.Globalization.CultureInfo.InvariantCulture))] };

    /// <summary>The page's bar: its main action (may be null) and the key of what waits; null when it holds neither.</summary>
    public static ActionBar? Bar(IComponent? main, int pending)
    {
        var key = Key(pending);
        if (main is null && key is null) return null;
        List<IComponent> acts = [];
        if (main is not null) acts.Add(main);
        if (key is not null) acts.Add(key);
        return new ActionBar(null, null, [.. acts]);
    }
}
