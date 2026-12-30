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
    /// <summary>No valid gate session: send the browser to sign in at the app, with a nonce that is also set as a cookie on the protected host (<see cref="SignIn.Minted"/>: only when the browser had none; a second tab keeps the first one's nonce).</summary>
    public sealed record SignIn(string Location, string Nonce, bool Minted) : GateDecision;
    /// <summary>Closed: the route is not (or no longer) a protected route of this host, or the app is not set up for it.</summary>
    public sealed record Closed(int Status, string Code) : GateDecision;
}

public sealed record Ticket(string Url);

/// <summary>
/// The gate (ARCHITECTURE.md, section 4): the proxy asks it before a protected route's upstream. The sign-in always happens at the app's own address;
/// the protected host only gets a one-time ticket, bound to the person, the base session, the host and a nonce cookie of that host.
/// Nothing here logs a secret, a token or a cookie.
/// </summary>
public sealed class GateService(NpgsqlDataSource db, SecretBox box, IProxySettingsSource settings, TimeProvider clock, RevisionStore revisions)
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

    // The gate decides from what the proxy runs (the live revision, and the one being applied: its verify asks the gate before it is sealed), never from the draft:
    // an edit in the tables closes or opens nothing before an apply. Cached per pair of revision ids; two small queries per request.
    // One immutable record in one volatile field: a reader sees a whole entry or the one before, never a mix of two (a tuple of several words is not written atomically).
    private sealed record RouteCache(Guid? Live, Guid? Applying, IReadOnlyDictionary<Guid, RouteRow> Routes);
    private volatile RouteCache? _cache;

    private async Task<IReadOnlyDictionary<Guid, RouteRow>> LiveRoutesAsync(CancellationToken ct)
    {
        var live = await revisions.LiveAsync(ct);
        var applying = await revisions.ApplyingIdAsync(ct);
        var liveId = live.Adopt ? null : live.RevisionId;
        if (_cache is { } c && c.Live == liveId && c.Applying == applying) return c.Routes;
        var routes = new Dictionary<Guid, RouteRow>();
        foreach (var id in new[] { liveId, applying })
        {
            if (id is not { } rid || await revisions.DataAsync(rid, ct) is not { } data) continue;
            var domains = data.Domains.ToDictionary(d => d.Id);
            foreach (var r in data.Routes.Where(r => domains.ContainsKey(r.DomainId)))
                routes[r.Id] = new RouteRow(r.Label, domains[r.DomainId].Name, r.Protected, r.Enabled, domains[r.DomainId].Enabled, r.AccessGroupId);
        }
        _cache = new RouteCache(liveId, applying, routes);
        return routes;
    }

    private async Task<RouteRow?> FindRouteAsync(Guid id, CancellationToken ct) => (await LiveRoutesAsync(ct)).GetValueOrDefault(id);

    // ---------- failed hand-offs, per address (in memory: a restart forgets them; it keeps a stranger from guessing, it is not a lock)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Window, int Count)> _failures = new();
    public const int FailuresPerMinute = 20;

    /// <summary>True while the address has not failed too often this minute. Only failures count, so a person who passes is never held up by their own successes.</summary>
    public bool HandoffAllowed(string client, out int retryAfter)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds(); var window = now / 60;
        retryAfter = (int)((window + 1) * 60 - now);
        return !_failures.TryGetValue(client, out var f) || f.Window != window || f.Count < FailuresPerMinute;
    }

    public void RecordFailure(string client)
    {
        var window = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        if (_failures.Count > 5000) foreach (var (k, v) in _failures) if (v.Window < window) _failures.TryRemove(k, out _);
        _failures.AddOrUpdate(client, (window, 1), (_, old) => old.Window == window ? (window, old.Count + 1) : (window, 1));
    }

    private static string RoutePattern(RouteRow r) => r.Label.Length == 0 ? r.Domain : r.Label + "." + r.Domain;

    /// <summary>
    /// The whole check, for one request: a valid gate session of this host (not expired, the base session alive, the person an active administrator)
    /// lets it pass when the request comes from the host's own pages (<see cref="GateRules.FromOwnPages"/>); no session sends the browser to sign in; anything that does not fit is closed.
    /// </summary>
    public async Task<GateDecision> CheckAsync(string? routeId, string? hostport, string? uri, string? sessionCookie, CancellationToken ct, string? nonceCookie = null, RequestSource source = default)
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
                  and u.state = 'active' and u.hub_ended_at is null and 'admin' = any(u.roles)
                """, ct, hash, authority.Host, clock.GetUtcNow());
            if (user is not null)
            {
                if (!GateRules.FromOwnPages(source, authority.Host, authority.Port)) return new GateDecision.Closed(403, "gate.other_site");
                await db.ExecAsync("update gate_sessions set last_seen_at = $2 where token_hash = $1 and last_seen_at < $2 - interval '1 minute'", ct, hash, clock.GetUtcNow());
                return new GateDecision.Allow(user);
            }
        }
        // a browser that already holds a well-formed nonce keeps it (a second check, a second tab, must not break a sign-in in progress); it runs out by its MaxAge
        var minted = !GateRules.IsNonce(nonceCookie);
        var nonce = minted ? Ids.Token(32) : nonceCookie!;
        // the host the server checked, kept for the sign-in card's line (the address is never the source of what the card says)
        GateVisits.Remember(nonce, authority.Host + (authority.Port is { } port ? ":" + port : ""));
        // the page of the app reads this from the address; one path segment, so the app's router needs no query
        var location = $"{s.AppUrl}/gate/{GateRules.Pack(hostport!.Trim(), GateRules.SafeReturn(uri), nonce)}";
        return new GateDecision.SignIn(location, nonce, minted);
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
        var patterns = (await LiveRoutesAsync(ct)).Values.Where(r => r.Protected && r.Enabled && r.DomainEnabled).Select(RoutePattern).ToList();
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
                and u.state = 'active' and u.hub_ended_at is null and 'admin' = any(u.roles))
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
