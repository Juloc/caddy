using Base.Core;
using Base.Service;
using Caddy.Gate;

namespace Caddy.Services;

// The gate's one service: the ticket the gate page asks for (the pages /gate/<packed> and /gate-denied/<code>, Pages/Gate/). The doors the proxy calls (/api/gate/*) stay raw endpoints under their own ApiDoor (SEC-07).

/// <summary>The signed-in administrator asks for a ticket for a protected host: it is bound to the session and, by its nonce, to this browser. Execute: the gate service owns its statements and reads what the proxy runs (a cache over the live revision).</summary>
[NoTool("never a tool: it hands out a sign-in ticket for the gate (the owner's rule of 2026-12-22)")]
public sealed class IssueGateTicket(GateService gate) : Service<TicketIn, Ticket>
{
    public override ServiceInfo Info => new(Op.Execute, "proxy.read", Area.Admin);
    protected override async ValueTask<Result<Ticket>> Run(Call<TicketIn> c) => await gate.IssueTicketAsync(c.UserId, c.Caller.SessionId, c.In.Host, c.In.Return, c.In.Nonce, c.Ct);
}
