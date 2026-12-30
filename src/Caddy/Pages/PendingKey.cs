using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The key "Review changes (n)": in the pill of a page on a computer, and floating above the menu below 900 px (the base's FloatingKey). Only for a person who may apply, and only when something waits.</summary>
internal static class PendingKey
{
    public static async ValueTask<int> Count(PageContext c, CountPending pending) =>
        c.Allows("proxy.apply") && await c.Run(pending, default(None)) is { Ok: true } waiting ? waiting.Value.Count : 0;

    public static LinkButton Key(int n, ButtonKind kind = ButtonKind.Tonal) =>
        new("/apply", "rt.review.n", kind) { IconName = Ic.Send, Data = [("data-floats", "1")], Words = [("n", n.ToString(System.Globalization.CultureInfo.InvariantCulture))] };

    public static IComponent Floating(int n) => new FloatingKey(Key(n, ButtonKind.Primary));
}
