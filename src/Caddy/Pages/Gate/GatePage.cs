using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Door;
using Caddy.Gate;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// Where the proxy sends a visitor of a protected host who has no gate session (<c>/gate/&lt;packed&gt;</c>, ARCHITECTURE.md section 4): the sign-in is the base's (a person without a session is led to it and back to this address), and a signed-in
/// administrator gets the one-time ticket for that host here and is led on to it (the ticket is a service, <see cref="IssueGateTicket"/>: it is made only for a protected host of this installation, with a return path that is a plain path of that host, so
/// this page can never lead anywhere else). The page needs no script: it shows the way on as a button, and a small script only follows it by itself. Whatever the address held is shown only after the service accepted it, and always encoded.
/// After a sign-out at the protected host (<c>?ask=1</c>) the page only asks and makes no ticket.
/// Never cached (every page is <c>no-store</c>); a ticket is in the page only for the person it was made for.
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the ticket is made over the stores of the gate (the sessions, the apps and the settings), one connection each.
[Budget(Trips = 12)]
[Page("/gate/{data}", Permissions.Session, MaxBody = 4096)]
public sealed class GatePage(IssueGateTicket issue) : Page
{
    private string? _go, _host, _code, _again;

    public override async ValueTask Load(PageContext c)
    {
        if (GateRules.Unpack(c.Route("data")) is not { } ask) { Refuse(c, "gate.bad_request"); return; }
        // the person signed out at that host: nothing is handed out by itself, the way on is this address without the mark, taken by hand
        if (c.Query("ask") == "1") { _again = "/gate/" + c.Route("data"); return; }
        var result = await c.Run(issue, new TicketIn(ask.Host, ask.ReturnPath, ask.Nonce));
        if (result.Ok)
        {
            // the service made the address from the checked host; the page still follows only an https address (or http for this machine)
            if (!GoOn.Allowed(result.Value.Url) || RequestChecks.IsLocalPath(result.Value.Url)) { Refuse(c, "gate.bad_request"); return; }
            _go = result.Value.Url;
            _host = GateRules.SplitAuthority(ask.Host) is { } a ? a.Host + (a.Port is { } p ? ":" + p : "") : null;
            return;
        }
        var error = result.Error!;
        if (error.Kind is ErrorKind.Forbidden or ErrorKind.Invalid) Refuse(c, error.Kind == ErrorKind.Forbidden && !error.Code.StartsWith("gate.", StringComparison.Ordinal) ? "gate.not_allowed" : error.Code, ask.Host);
        else c.Fail(error);
    }

    private void Refuse(PageContext c, string code, string? host = null)
    {
        _code = code;
        _host = host is not null && GateRules.SplitAuthority(host) is { } a ? a.Host : null;
        c.Respond(GateDeniedPage.StatusOf(code));
    }

    public override void Define(PageBody page)
    {
        if (_again is not null)
        {
            page.Door().Title("gate.signed_out").Add(new AuthCard(AppMark.Of(CaddyHost.Options), "gate.signed_out", new T("gate.ask"), null, 0, 0,
                new El(Tag.Div, new LinkButton(_again, "gate.sign_in_again", ButtonKind.Primary) { Wide = true }).Class("stack")));
            return;
        }
        if (_go is not null)
        {
            page.Door().Title("gate.signed_in").Add(new AuthCard(AppMark.Of(CaddyHost.Options), "gate.signed_in", new Say("gate.going", ("host", _host ?? "")), null, 0, 0,
                new El(Tag.Div, new LinkButton(_go, "gate.continue", ButtonKind.Primary) { Wide = true, Id = "gate-go", Words = [("host", _host ?? "")] }).Class("stack")));
            return;
        }
        GateDeniedPage.Card(page, _code ?? "gate.bad_request", _host, signedIn: true);
    }
}
