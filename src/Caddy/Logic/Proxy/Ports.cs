using System.Text.Json.Serialization;
using Base.Core;

namespace Caddy.Proxy;

[JsonConverter(typeof(CamelEnumConverter<LoadOutcome>))]
public enum LoadOutcome { Loaded, Rejected, Unknown }

/// <summary>The answer of Caddy to a load. <see cref="Rejected"/>: Caddy said no (the running config stays); <see cref="Unknown"/>: no answer, so nobody knows.</summary>
public sealed record LoadResult(LoadOutcome Outcome, string? Message = null);

/// <summary>What a plain request through the proxy's HTTPS port found. <see cref="Handshake"/> false: no certificate was served yet (pending), which is not an error.</summary>
public sealed record HttpProbe(bool Handshake, int? Status = null, string? Location = null, string? Body = null);

/// <summary>
/// The one door to Caddy (principle 2). Only <see cref="ApplyEngine"/> and the status and certificate code use it; no page and no other worker.
/// The implementation talks to the admin API over a unix socket; tests use a fake that can fail at every step.
/// </summary>
public interface IProxyGateway
{
    /// <summary>What runs now, as Caddy returns it (JSON text; "null" when Caddy has no configuration).</summary>
    /// <param name="adminSocket">The socket of the settings an apply already holds; null reads the setting (one database read per call).</param>
    Task<Result<string>> ReadConfigAsync(CancellationToken ct, string? adminSocket = null);
    /// <summary>Loads a complete document. <paramref name="force"/> sets Cache-Control: must-revalidate, so an identical document is loaded again.</summary>
    Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct, string? adminSocket = null);
    /// <summary>The fixed answer of the internal canary server: is the proxy alive and answering?</summary>
    Task<bool> CanaryAsync(ProxySettings settings, CancellationToken ct);
    /// <summary>A request to the proxy's HTTPS port with this host name (SNI and Host), certificate not checked.</summary>
    Task<HttpProbe> ProbeAsync(ProxySettings settings, string host, string path, CancellationToken ct);
    /// <summary>Converts Caddyfile text (read-only; the one use in production is the check of a custom route).</summary>
    Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct);
}

/// <summary>One apply at a time, also with two app processes (a PostgreSQL advisory lock plus an in-process lock).</summary>
public interface IApplyLock
{
    /// <summary>The lock, or null when another apply holds it.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct);
}

public interface ISnapshotSource { Task<Snapshot> ReadAsync(CancellationToken ct); }
public interface IProxySettingsSource
{
    Task<ProxySettings> ReadAsync(CancellationToken ct);

    /// <summary>The gateway addresses as they are now (found plus the owner's setting): an apply built from stored settings takes these and never the ones the stored settings carry.</summary>
    async Task<IReadOnlyList<string>?> GatewaysAsync(CancellationToken ct) => (await ReadAsync(ct)).Gateways;

    /// <summary>The settings with the other names under which targets of these routes reach the app (<see cref="ProxySettings.AppAliases"/>): asked by whoever builds, for the routes it is about to build (an apply and its previews).</summary>
    Task<ProxySettings> WithAppAliasesAsync(ProxySettings settings, IReadOnlyList<RouteData> routes, CancellationToken ct) => Task.FromResult(settings);
}

/// <summary>Writes the provider secrets as files for Caddy's DNS module (it reads them at every load). Returns whether any file changed (then the load must be forced).</summary>
public interface ISecretFiles
{
    /// <param name="readOnly">Only look: when a file would be written or removed, answer <c>secrets.would_change</c> and change nothing (the apply of an app never carries the owner's unapplied credentials).</param>
    Task<Result<SecretSync>> SyncAsync(Snapshot data, ProxySettings settings, CancellationToken ct, bool readOnly = false);
}

/// <summary>
/// What a sync of the secret files did. Before a load files are only added or replaced, so the running configuration never names a file that is gone:
/// <see cref="Restore"/> puts the previous content back after a rejected or rolled-back apply, <see cref="CommitStale"/> deletes the files nobody names any more, after the seal.
/// </summary>
public sealed record SecretSync(bool Changed, Func<CancellationToken, Task> Restore, Func<CancellationToken, Task> CommitStale)
{
    public static readonly SecretSync None = new(false, _ => Task.CompletedTask, _ => Task.CompletedTask);
}

public sealed record RevisionStep(int Seq, string Name, string State, System.Text.Json.Nodes.JsonNode? Detail, DateTimeOffset At);

public sealed record Revision(
    Guid Id, DateTimeOffset CreatedAt, Guid? ActorId, string ActorName, string Reason, string Kind, Guid? RestoredFrom, string State,
    string? ErrorCode, string? ErrorDetail, string Digest, DateTimeOffset? AppliedAt, IReadOnlyList<Change>? Changes = null);

public sealed record NewRevision(Guid? ActorId, string ActorName, string Reason, string Kind, Guid? RestoredFrom, Snapshot Data, string? ConfigJson, string Digest, string State, string? ErrorCode, string? ErrorDetail, IReadOnlyList<Change>? Changes = null, ProxySettings? Settings = null);

/// <param name="Adopt">The live revision is the first read of a running proxy: what runs there is foreign, its data are not the wanted state.</param>
public sealed record LiveState(Guid? RevisionId, string? Digest, bool Adopt = false);

/// <summary>The history of applies and the one pointer to what is live.</summary>
public interface IRevisionStore
{
    Task<Revision> InsertAsync(NewRevision revision, CancellationToken ct);
    Task AddStepsAsync(Guid revisionId, IReadOnlyList<RevisionStep> steps, CancellationToken ct);
    Task SetStateAsync(Guid revisionId, string state, string? errorCode, string? errorDetail, CancellationToken ct);
    /// <summary>One transaction: the revision is applied and becomes the live one. <paramref name="read"/> is when the applied data were read (null: when the revision was recorded): who made a change noted since then stays.</summary>
    Task SealAppliedAsync(Guid revisionId, string digest, CancellationToken ct, DateTimeOffset? read = null);
    Task<LiveState> LiveAsync(CancellationToken ct);
    Task<Snapshot?> DataAsync(Guid revisionId, CancellationToken ct);
    /// <summary>The config that was sent with the revision (kept for the newest ones), or null.</summary>
    Task<string?> ConfigAsync(Guid revisionId, CancellationToken ct);
    /// <summary>The settings the revision was built with (no secrets), or null for a revision made before they were kept.</summary>
    Task<ProxySettings?> SettingsAsync(Guid revisionId, CancellationToken ct);
    /// <summary>A revision that was not finished (applying, unknown) whose digest is what runs now: the proxy is right and the record is behind.</summary>
    Task<Revision?> FindUnfinishedAsync(string digest, CancellationToken ct);
    /// <summary>The first read of a running proxy: a revision "adopt", applied, live.</summary>
    Task AdoptAsync(Snapshot data, string configJson, string digest, CancellationToken ct);
}
