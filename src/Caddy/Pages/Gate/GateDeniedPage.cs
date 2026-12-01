using Base.Web.Door;
using Base.Service;
using Base.Ui;
using Caddy.Gate;

namespace Caddy.Pages;

/// <summary>
/// What a visitor sees when the proxy sends them away from a protected host (<c>/gate-denied/&lt;code&gt;</c>, the address the gate's hand-off redirects to): the ticket ran out or was not made for this browser, the account may not open the page, too many tries. A public
/// page, since the visitor may have no session at all. The code in the address chooses one of a fixed set of texts; anything else gets the general one and the address is never written into the page, so it can be read by nobody as anything but a choice.
/// It leads nowhere but to the app's own start. Never cached (every page is <c>no-store</c>), works without script.
/// </summary>
[Page("/gate-denied/{code}", PageAttribute.Public, MaxBody = 4096)]
public sealed class GateDeniedPage : Page
{
    private string _code = "";
    private bool _signedIn;

    /// <summary>The codes of the hand-off and of the ticket that have a text of their own (the keys <c>gate.denied.&lt;code&gt;</c>).</summary>
    private static readonly string[] Known = ["gate.not_allowed", "gate.host_unknown", "gate.ticket_invalid", "gate.ticket_foreign", "gate.bad_request", "gate.too_many"];

    internal static int StatusOf(string code) => code switch { "gate.too_many" => 429, "gate.bad_request" => 400, _ => 403 };

    public override ValueTask Load(PageContext c)
    {
        _code = Known.Contains(c.Route("code")) ? c.Route("code")! : "";
        _signedIn = c.Caller is not null;
        c.Respond(StatusOf(_code));
        return ValueTask.CompletedTask;
    }

    /// <summary>The card of a refusal: a ticket that ran out is a quiet "link expired" (open the page again), anything else is a refusal with the way to another account (for a person who is signed in) and the way home.</summary>
    internal static void Card(PageBody page, string code, string? host, bool signedIn)
    {
        var expired = code is "gate.ticket_invalid" or "gate.ticket_foreign";
        var known = Known.Contains(code);
        IComponent line = code == "gate.not_allowed" && host is not null ? new Say("gate.denied.host", ("host", host)) : new T(known ? "gate.denied." + code : "gate.denied.default");
        // every refusal has the heading that fits it; "Sign out" is only for the one where another account is the way on
        var titleKey = known && code != "gate.not_allowed" ? "gate.title." + code : expired ? "gate.expired_title" : code == "gate.not_allowed" ? "gate.denied_title" : "gate.title.default";
        var other = signedIn && code == "gate.not_allowed";
        List<IComponent> actions = [];
        if (other) actions.Add(new SignOutButton());
        actions.Add(new LinkButton("/", "gate.to_app", other ? ButtonKind.Quiet : ButtonKind.Primary) { Wide = true });
        page.Door().Title(titleKey).Add(new AuthCard(AppMark.Of(CaddyHost.Options), titleKey, line, null, 0, 0, new El(Tag.Div, [.. actions]).Class("auth-form")));
    }

    public override void Define(PageBody page) => Card(page, _code, null, _signedIn);
}
