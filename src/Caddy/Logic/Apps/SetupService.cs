using System.Net;
using Base.Core;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.Extensions.Logging;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Apps;

/// <summary>The apply of the first setup: today's tables, on their own, the caller awaits the end (<see cref="ApplyRunner"/> is the real one).</summary>
public interface ISetupApply { Task<Result<ApplyOutcome>> ApplyForSetupAsync(); }

/// <summary>What the steps ask of the network: what a name resolves to and the address the server is seen at. Replaced in tests; the real one never throws.</summary>
public interface ISetupNetwork
{
    /// <summary>CADDY_DNS_CHECK=off: no question is asked and every name is "seen" (test mode).</summary>
    bool CheckOff { get; }
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken ct);
    Task<IPAddress?> ServerAddressAsync(bool v6, CancellationToken ct);
}

/// <summary>The real network: the system's resolver, and the two address services Caddy asks for its DDNS jobs (<see cref="IAddressFinder"/>), the answer kept for a minute so a poll every few seconds asks them once.</summary>
public sealed class SetupNetwork(IAddressFinder finder, IConfiguration configuration, TimeProvider clock) : ISetupNetwork
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);
    private readonly Dictionary<bool, (DateTimeOffset At, IPAddress? Address)> _seen = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool CheckOff => string.Equals(configuration["CADDY_DNS_CHECK"], "off", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try { return await System.Net.Dns.GetHostAddressesAsync(name, limit.Token); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return []; }
    }

    public async Task<IPAddress?> ServerAddressAsync(bool v6, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_seen.TryGetValue(v6, out var kept) && clock.GetUtcNow() - kept.At < Keep) return kept.Address;
            var dev = DevSetup.IsOn;
            var answers = await finder.FindAsync(v6, dev, ct);
            // the same rule as a DDNS job: the two services agree and it is a plausible public address
            var decision = DdnsLogic.Decide(answers.A, answers.B, v6, null, null, null, [], clock.GetUtcNow(), dev);
            var address = decision.Step == DdnsStep.Write && decision.Address is { } a && IPAddress.TryParse(a, out var ip) ? ip : null;
            _seen[v6] = (clock.GetUtcNow(), address);
            return address;
        }
        finally { _gate.Release(); }
    }
}

public sealed record SetupStep(string Name, string Dns, string Cert, string Route);
public sealed record SetupError(string Code, string Text);
public sealed record SetupStatus(string Domain, string Mode, IReadOnlyList<SetupStep> Steps, SetupError? Error);

/// <summary>
/// The first setup from JulOS (ARCHITECTURE.md, section 16): <c>POST</c> makes the provider, the domain and the routes with the stores that own them (no second copy of their logic), turns the grant into an installer and starts the ordinary apply;
/// <c>GET</c> says how far each name is. The pure rules are <see cref="SetupRules"/>.
/// </summary>
public sealed class SetupService(AppStore apps, SetupStore setups, ProxyStore proxy, AppService appService, RevisionStore revisions, IProxySettingsSource settings, ISetupApply apply, ISetupNetwork network,
    ICertificateEvents events, TimeProvider clock, ILogger<SetupService> log)
{
    /// <summary>The background wait for the apply that the last POST started (a test awaits it).</summary>
    public Task? LastRun { get; private set; }

    // ---------- POST

    public async Task<DoorResult> PostAsync(AppPrincipal who, SetupBody? body, CancellationToken ct)
    {
        var grant = await apps.FindRowAsync(who.Grant.Id, ct) ?? who.Grant;
        // who may ask: the setup grant while the instance has no domain; one that did the setup gets "done"; every other grant is not for this door
        if (grant.View.IsSetup)
        {
            if (await setups.DomainCountAsync(ct) > 0) return Refuse(409, SetupCodes.SetupDone, "setup:done");
            // a claim that never became a domain (the app stopped in the middle) is taken back: nothing was made
            if (await setups.FindAsync(grant.Id, ct) is not null) await setups.UndoAsync(grant.Id, ct);
        }
        else if (await setups.FindAsync(grant.Id, ct) is not null) return Refuse(409, SetupCodes.SetupDone, "setup:done");
        else return new(403, Error.Forbidden().ToBody(), "forbidden");

        var s = await settings.ReadAsync(ct);
        var (plan, error) = SetupRules.Check(body, s.DevSetup);
        if (error is not null) return new(400, error.ToBody(), "setup:invalid");
        // a name with the sign-in needs the address the sign-in lives at; without it the apply would be refused after everything was made
        if (plan!.Names.Any(n => n.Protected) && string.IsNullOrEmpty(s.AppUrl)) return new(400, new Error(ErrorKind.Invalid, SetupCodes.GateNotConfigured, "A name asks for the sign-in, which is not set up here.").ToBody(), "setup:invalid");

        var hosts = plan.Names.Select(n => $"{n.Label}.{plan.Domain}").ToList();
        if (!await setups.ClaimAsync(grant.Id, plan.Domain, plan.Mode, hosts, ct)) return Refuse(409, SetupCodes.SetupDone, "setup:done");

        Guid? providerId = null, domainId = null;
        try
        {
            if (plan.Provider is { } p)
            {
                var made = await proxy.CreateProviderAsync(("Setup " + plan.Domain)[..Math.Min(100, 6 + plan.Domain.Length)], p.CustomerNumber, p.Endpoint, p.ApiKey, p.ApiPassword, ct);
                if (!made.Ok) return await Undo(grant.Id, providerId, domainId, made.Error!, ct);
                providerId = made.Value.Id;
            }
            var wildcard = plan.Mode == SetupRules.Wildcard;
            var request = new DomainRequest(null, plan.Domain, wildcard ? "wildcard" : "single", true, wildcard ? "dns" : "http", wildcard ? providerId : null, true);
            var providers = providerId is { } pid && plan.Provider is { } pp ? new[] { new ProviderData(pid, pp.Kind, "", pp.CustomerNumber, pp.Endpoint, true) } : [];
            var (domain, domainError) = DomainInput.Check(Guid.Empty, request, providers);
            if (domainError is not null) return await Undo(grant.Id, providerId, domainId, domainError, ct);
            var created = await proxy.CreateDomainAsync(domain!, ct);
            if (!created.Ok) return await Undo(grant.Id, providerId, domainId, created.Error!, ct);
            domainId = created.Value.Id;
            await setups.SetDomainAsync(grant.Id, domainId.Value, ct);
            if (!await apps.BecomeInstallerAsync(grant.Id, domainId.Value, ct)) return await Undo(grant.Id, providerId, domainId, Error.Conflict(SetupCodes.Failed, "The grant is not a setup grant."), ct);

            // the routes are the grant's own (it is an installer on the domain now): the same rules, limits and audit as an installer's PUT
            var installer = who with { Grant = (await apps.FindRowAsync(grant.Id, ct))! };
            foreach (var name in plan.Names)
            {
                var host = $"{name.Label}.{plan.Domain}";
                var put = await appService.PutAskAsync(installer, host, name.Ask, ct);
                if (put.Status is not (200 or 201))
                {
                    var why = put.Body is RouteAnswer { Reason: { } r } ? r : put.Status.ToString();
                    return await Undo(grant.Id, providerId, domainId, new Error(ErrorKind.Invalid, SetupCodes.NameRefused, "A name was refused.", new Dictionary<string, string> { ["names." + name.Label] = why }), ct);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("The first setup could not be made ({Kind}); it was taken back.", e.GetType().Name);
            return await Undo(grant.Id, providerId, domainId, new Error(ErrorKind.Failed, SetupCodes.Failed, "The setup could not be made."), ct);
        }

        Start(grant.Id);
        return new(202, new { setup = "running" }, "setup:started");
    }

    private static DoorResult Refuse(int status, string code, string audit) => new(status, new Error(status == 409 ? ErrorKind.Conflict : ErrorKind.Invalid, code, "The setup is done.").ToBody(), audit);

    /// <summary>A setup that could not be made whole goes back, so JulOS can ask again with a changed body.</summary>
    private async Task<DoorResult> Undo(Guid grantId, Guid? providerId, Guid? domainId, Error error, CancellationToken ct)
    {
        await setups.UndoAsync(grantId, CancellationToken.None);
        if (domainId is { } d) await proxy.DeleteDomainAsync(d, CancellationToken.None);
        if (providerId is { } p) await proxy.DeleteProviderAsync(p, CancellationToken.None);
        var status = error.Kind switch { ErrorKind.Conflict => 409, ErrorKind.Failed => 500, _ => 400 };
        return new(status, error.ToBody(), "setup:undone");
    }

    /// <summary>The ordinary apply, on its own; the end is written down. A setup that was running when the app stopped is started again at the next start (<see cref="ResumeAsync"/>).</summary>
    private void Start(Guid grantId) => LastRun = Task.Run(async () =>
    {
        try
        {
            var result = await apply.ApplyForSetupAsync();
            if (result.Ok && result.Value.State is ApplyState.Applied or ApplyState.NoChanges) await setups.FinishAsync(grantId, "done", null, null, CancellationToken.None);
            else
            {
                var (code, text) = result.Ok ? (result.Value.ErrorCode ?? "apply.failed", result.Value.Detail) : (result.Error!.Code, result.Error.Message);
                await setups.FinishAsync(grantId, "failed", code, text, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("The apply of the first setup failed ({Kind}).", e.GetType().Name);
            await setups.FinishAsync(grantId, "failed", "apply.failed", "The apply could not be finished.", CancellationToken.None);
        }
    });

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        foreach (var running in await setups.RunningAsync(ct)) Start(running.GrantId);
    }

    // ---------- GET

    public async Task<DoorResult> GetAsync(AppPrincipal who, CancellationToken ct)
    {
        var row = await setups.FindAsync(who.Grant.Id, ct);
        if (row is null) return who.Grant.View.IsSetup ? new(404, Error.NotFound().ToBody(), "not_found") : new(403, Error.Forbidden().ToBody(), "forbidden");
        return new(200, await StatusAsync(row, ct), "ok");
    }

    public async Task<SetupStatus> StatusAsync(SetupRecord row, CancellationToken ct)
    {
        var s = await settings.ReadAsync(ct);
        var live = await revisions.LiveDataAsync(ct);
        var routes = (await apps.RoutesOfAsync(row.GrantId, ct)).ToDictionary(r => r.Host);
        var now = clock.GetUtcNow();
        var steps = await Task.WhenAll(row.Names.Select(async host =>
        {
            routes.TryGetValue(host, out var route);
            var isLive = route is not null && live?.Routes.Any(r => r.Id == route.Route.Id && r.Enabled) == true;
            var info = await apps.CertificateAsync(host, row.Domain, ct);
            var attempt = (events.Last(host) ?? events.Last("*." + row.Domain)) is { } e ? CertificateAttempt.From(e) : null;
            var cert = SetupRules.Cert(CertificateRules.State(info, host, now, s.WarnDays, s.CriticalDays), attempt, row.StartedAt);
            return new SetupStep(host, await DnsAsync(host, ct), cert, isLive ? SetupRules.RouteLive : SetupRules.RouteWaiting);
        }));
        return new SetupStatus(row.Domain, row.Mode, steps, row.State == "failed" ? new SetupError(row.ErrorCode ?? "apply.failed", row.ErrorText ?? "") : null);
    }

    private async Task<string> DnsAsync(string host, CancellationToken ct)
    {
        if (network.CheckOff) return SetupRules.DnsSeen;
        var resolved = await network.ResolveAsync(host, ct);
        if (resolved.Count == 0) return SetupRules.DnsWaiting;
        var v4 = resolved.Any(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ? await network.ServerAddressAsync(false, ct) : null;
        var v6 = resolved.Any(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) ? await network.ServerAddressAsync(true, ct) : null;
        return SetupRules.Dns(resolved, v4, v6);
    }
}

internal static class ErrorBody
{
    /// <summary>The body of a refusal of the door, in the shape of the base's errors: <c>{"error": code, "message": ..., "fields": {...}}</c>.</summary>
    public static object ToBody(this Error e) => new { error = e.Code, message = e.Message, fields = e.Fields };
}
