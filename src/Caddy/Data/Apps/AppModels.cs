using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Apps;

public sealed record GrantDomain(Guid Id, string Name);

/// <summary>What the owner sees of a grant: never the key or its hash, only the visible id.</summary>
public sealed record GrantView(
    Guid Id, string Name, string Label, string? UpstreamHost, int? UpstreamPort, bool UpstreamTls, string Mode, IReadOnlyList<string> Patterns, bool AnyName,
    int MaxRoutes, int NewNamesPerDay, bool Enabled, string KeyId, IReadOnlyList<GrantDomain> Domains, int RoutesUsed, DateTimeOffset? LastCallAt, DateTimeOffset CreatedAt, int Waiting = 0, int ChangesPerDay = 100, string Kind = GrantKinds.App)
{
    /// <summary>The installer (the Docker app) makes routes to any service and takes both kinds of route; it has no upstream of its own (ARCHITECTURE.md, section 13).</summary>
    public bool IsInstaller => Kind == GrantKinds.Installer;

    /// <summary>The grant of the first setup (section 16): it may call the setup door and nothing else, until it has done it.</summary>
    public bool IsSetup => Kind == GrantKinds.Setup;
}

public static class GrantKinds
{
    public const string App = "app", Installer = "installer", Setup = "setup";
}

/// <summary>A grant as the door needs it: with the hashes of the key and of the one before it.</summary>
public sealed record GrantRow(GrantView View, byte[] KeyHash, byte[]? PrevKeyHash, DateTimeOffset? PrevKeyUntil)
{
    public Guid Id => View.Id;
    public GrantRule Rule => new(View.Id, View.Enabled, View.Mode, [.. View.Domains.Select(d => d.Id)], View.Patterns, View.AnyName, View.MaxRoutes, View.NewNamesPerDay, View.Kind);
}

/// <summary>What the owner asks for when he makes or changes a grant.</summary>
public sealed record GrantInput(string Name, string Label, string? UpstreamHost, int? UpstreamPort, bool UpstreamTls, string Mode, IReadOnlyList<Guid> DomainIds, IReadOnlyList<string> Patterns, bool AnyName, int MaxRoutes, int NewNamesPerDay, int ChangesPerDay = 100, string Kind = GrantKinds.App);

/// <summary>A route an app holds: the route as the builder sees it, its host and whether the app asked to remove it.</summary>
public sealed record AppRouteRow(RouteData Route, string Host, bool RemovalAsked, DateTimeOffset UpdatedAt);

/// <summary>A host the app asked for that is not (or no longer) one of its routes, with why.</summary>
public sealed record RefusedRow(string Host, string Reason, DateTimeOffset At);

/// <summary>One call of the door as it was written down.</summary>
public sealed record AuditRow(long Id, DateTimeOffset At, string KeyId, string Address, string Call, string? Host, string Result);

/// <summary>What a presented key says about the caller: the grant, or nothing.</summary>
public sealed record AppPrincipal(GrantRow Grant, string KeyId, string Address);
