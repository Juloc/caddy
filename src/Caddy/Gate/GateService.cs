using System.Net;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Gate;

/// <summary>What the proxy is told for one request to a protected host.</summary>
public abstract record GateDecision
{
    /// <summary>Let it pass; <see cref="User"/> goes to the upstream as Remote-User.</summary>
    public sealed record Allow(string User) : GateDecision;
    /// <summary>No valid gate session: send the browser to sign in at the app, with a nonce that is also set as a cookie on the protected host.</summary>
    public sealed record SignIn(string Location, string Nonce) : GateDecision;
    /// <summary>Closed: the route is not (or no longer) a protected route of this host, or the app is not set up for it.</summary>
    public sealed record Closed(int Status, string Code) : GateDecision;
}

public sealed record Ticket(string Url);

/// <summary>
/// The gate (ARCHITECTURE.md, section 4): the proxy asks it before a protected route's upstream. The sign-in always happens at the app's own address;
/// the protected host only gets a one-time ticket, bound to the person, the base session, the host and a nonce cookie of that host.
/// Nothing here logs a secret, a token or a cookie.
/// </summary>
public sealed class GateService(NpgsqlDataSource db, SecretBox box, IProxySettingsSource settings, TimeProvider clock)
{
    private static readonly Guid SecretOwner = Guid.Parse("00000000-0000-7000-8000-00000000fa7e");   // binds the encrypted secret to this purpose
    private string? _secret;

    /// <summary>The gate secret: made at the first start, kept encrypted, written to a file for the proxy. Never in an answer, never in a log, never in the configuration.</summary>
    public async Task<string> SecretAsync(CancellationToken ct)
    {
        if (_secret is not null) return _secret;
        var sealedValue = await db.ScalarAsync<byte[]>("select secret_box from gate_secret where id = 1", ct);
        if (sealedValue is null)
        {
            var fresh = Ids.Token(32);
            await db.ExecAsync("insert into gate_secret (id, secret_box) values (1, $1) on conflict (id) do nothing", ct, box.Encrypt(fresh, SecretOwner));
            sealedValue = await db.ScalarAsync<byte[]>("select secret_box from gate_secret where id = 1", ct);
        }
        return _secret = box.Decrypt(sealedValue!, SecretOwner) ?? throw new InvalidOperationException("The gate secret cannot be decrypted (another key?).");
    }

    /// <summary>The check of the door /api/gate (SEC-07): only the proxy knows the secret. Compared in constant time; a missing or wrong one is a 401.</summary>
    public async ValueTask<bool> DoorAsync(HttpContext ctx) =>
        GateRules.SecretEquals(ctx.Request.Headers["X-Gate-Secret"].FirstOrDefault(), await SecretAsync(ctx.RequestAborted));

    private sealed record RouteRow(string Label, string Domain, bool Protected, bool Enabled, bool DomainEnabled, Guid? GroupId);

    private Task<RouteRow?> FindRouteAsync(Guid id, CancellationToken ct) =>
        db.FirstAsync("select r.label, d.name, r.protected, r.enabled, d.enabled, r.access_group_id from routes r join domains d on d.id = r.domain_id where r.id = $1",
            r => new RouteRow(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4), r.IsDBNull(5) ? null : r.GetGuid(5)), ct, id);

    private static string RoutePattern(RouteRow r) => r.Label.Length == 0 ? r.Domain : r.Label + "." + r.Domain;

    /// <summary>
    /// The whole check, for one request: a valid gate session of this host (not expired, the base session alive, the person an active administrator)
    /// lets it pass; no session sends the browser to sign in; anything that does not fit is closed.
    /// </summary>
    public async Task<GateDecision> CheckAsync(string? routeId, string? hostport, string? uri, string? sessionCookie, CancellationToken ct)
    {
        if (!Ids.TryParse(routeId, out var rid) || GateRules.SplitAuthority(hostport) is not { } authority) return new GateDecision.Closed(400, "gate.bad_request");
        var s = await settings.ReadAsync(ct);
        if (string.IsNullOrEmpty(s.AppUrl)) return new GateDecision.Closed(503, "gate.not_configured");
        if (await FindRouteAsync(rid, ct) is not { Protected: true, Enabled: true, DomainEnabled: true } route || !GateRules.HostMatches(RoutePattern(route), authority.Host)
            || !GateRules.PortAllowed(authority.Port, s.PublicPort)) return new GateDecision.Closed(403, "gate.not_protected");

        if (!string.IsNullOrEmpty(sessionCookie) && sessionCookie.Length <= 200)
        {
            var hash = GateRules.Hash(sessionCookie);
            var user = await db.ScalarAsync<string>(
                """
                select u.name from gate_sessions g
                join sessions s on s.id = g.base_session_id
                join users u on u.id = g.user_id
                where g.token_hash = $1 and g.host = $2 and g.expires_at > $3
                  and s.created_at > now() - interval '180 days' and s.last_seen > now() - interval '30 days'
                  and u.state = 'active' and 'admin' = any(u.roles)
                """, ct, hash, authority.Host, clock.GetUtcNow());
            if (user is not null)
            {
                await db.ExecAsync("update gate_sessions set last_seen_at = $2 where token_hash = $1 and last_seen_at < $2 - interval '1 minute'", ct, hash, clock.GetUtcNow());
                return new GateDecision.Allow(user);
            }
        }
        var nonce = Ids.Token(32);
        // the page of the app reads this from the address; one path segment, so the app's router needs no query
        var location = $"{s.AppUrl}/#/gate/{GateRules.Pack(hostport!.Trim(), GateRules.SafeReturn(uri), nonce)}";
        return new GateDecision.SignIn(location, nonce);
    }

    /// <summary>
    /// At the app's address, for a signed-in administrator: a one-time ticket for a protected host. The host must be a protected host of this installation
    /// (otherwise this would be an open redirect with a ticket on it).
    /// </summary>
    public async Task<Result<Ticket>> IssueTicketAsync(Guid userId, Guid baseSessionId, string? hostport, string? returnPath, string? nonce, CancellationToken ct)
    {
        if (GateRules.SplitAuthority(hostport) is not { } authority || string.IsNullOrEmpty(nonce) || nonce.Length is < 20 or > 100) return Error.Invalid("gate.bad_request", "The request is not valid.");
        var s = await settings.ReadAsync(ct);
        if (!GateRules.PortAllowed(authority.Port, s.PublicPort)) return Error.Forbidden("gate.host_unknown", "This host is not protected here.");
        var patterns = await db.QueryAsync("select r.label, d.name from routes r join domains d on d.id = r.domain_id where r.protected and r.enabled and d.enabled",
            r => RoutePattern(new RouteRow(r.GetString(0), r.GetString(1), true, true, true, null)), ct);
        if (!patterns.Any(p => GateRules.HostMatches(p, authority.Host))) return Error.Forbidden("gate.host_unknown", "This host is not protected here.");

        var token = Ids.Token(32);
        var ret = GateRules.SafeReturn(returnPath);
        await db.ExecAsync("delete from gate_handoffs where expires_at < $1 - interval '1 hour'", ct, clock.GetUtcNow());
        await db.ExecAsync("insert into gate_handoffs (token_hash, user_id, base_session_id, host, return_path, nonce_hash, expires_at) values ($1, $2, $3, $4, $5, $6, $7)",
            ct, GateRules.Hash(token), userId, baseSessionId, authority.Host, ret, GateRules.Hash(nonce), clock.GetUtcNow().Add(GateRules.HandoffLifetime));
        return new Ticket($"https://{hostport!.Trim().ToLowerInvariant()}/__gate/accept?t={Uri.EscapeDataString(token)}&return={Uri.EscapeDataString(ret)}");
    }

    private sealed record HandoffRow(Guid UserId, Guid Session, string Host, string Return, byte[] Nonce);

    public sealed record Accepted(string SessionToken, string ReturnPath);

    /// <summary>
    /// On the protected host: the ticket is spent (once, within 60 seconds), and must belong to this host, to the nonce cookie this browser holds, to a live base
    /// session and to an active administrator. Then a gate session is made; its cookie is returned.
    /// </summary>
    public async Task<Result<Accepted>> AcceptAsync(string? ticket, string? hostport, string? nonceCookie, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 100 || string.IsNullOrEmpty(nonceCookie) || nonceCookie.Length > 100 || GateRules.SplitAuthority(hostport) is not { } authority)
            return Error.Invalid("gate.ticket_invalid", "The ticket is not valid.");
        // spent first, in one statement: a second try with the same ticket finds nothing, whatever else is wrong
        var row = await db.FirstAsync(
            "update gate_handoffs set used_at = now() where token_hash = $1 and used_at is null and expires_at > $2 returning user_id, base_session_id, host, return_path, nonce_hash",
            r => new HandoffRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetFieldValue<byte[]>(4)), ct, GateRules.Hash(ticket), clock.GetUtcNow());
        if (row is null) return Error.Invalid("gate.ticket_invalid", "The ticket is not valid.");
        if (row.Host != authority.Host) return Error.Invalid("gate.ticket_invalid", "The ticket is not valid.");
        if (!CryptographicOperations.FixedTimeEquals(row.Nonce, GateRules.Hash(nonceCookie))) return Error.Invalid("gate.ticket_foreign", "The ticket was not made for this browser.");
        var alive = await db.ScalarAsync<bool>(
            """
            select exists (select 1 from sessions s join users u on u.id = s.user_id
              where s.id = $1 and s.user_id = $2 and s.created_at > now() - interval '180 days' and s.last_seen > now() - interval '30 days'
                and u.state = 'active' and 'admin' = any(u.roles))
            """, ct, row.Session, row.UserId);
        if (!alive) return Error.Forbidden("gate.not_allowed", "Not allowed.");

        var token = Ids.Token(32);
        await db.ExecAsync("insert into gate_sessions (token_hash, user_id, base_session_id, host, expires_at) values ($1, $2, $3, $4, $5)",
            ct, GateRules.Hash(token), row.UserId, row.Session, row.Host, clock.GetUtcNow().Add(GateRules.SessionLifetime));
        await db.ExecAsync("delete from gate_sessions where expires_at < $1", ct, clock.GetUtcNow());
        return new Accepted(token, GateRules.SafeReturn(row.Return));
    }

    /// <summary>Ends the one gate session of this browser (the cookie says which).</summary>
    public async Task EndAsync(string? sessionCookie, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(sessionCookie) && sessionCookie.Length <= 200) await db.ExecAsync("delete from gate_sessions where token_hash = $1", ct, GateRules.Hash(sessionCookie));
    }
}
