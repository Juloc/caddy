using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace Caddy.Proxy;

public sealed class SnapshotSource(ProxyStore store) : ISnapshotSource
{
    public Task<Snapshot> ReadAsync(CancellationToken ct) => store.SnapshotAsync(ct);
}

public sealed class ProxySettingsSource(SettingsStore store, NpgsqlDataSource db, Caddy.Shield.ShieldService? shield = null, DockerGateways? gateways = null, TargetReaches? reaches = null) : IProxySettingsSource
{
    private readonly GatewaySource _gateways = new(store, gateways);

    /// <summary>
    /// What the stored settings lack of what the builder reads (ARCHITECTURE.md, section 13): the owner's own addresses (the fixed list of the Protection pages with the allow-list, canonical and sorted) and the gateway addresses of this machine (found plus the owner's list).
    /// Every reader of the settings for a build or a preview takes this step, so a preview and an apply build from the same settings.
    /// </summary>
    public static ProxySettings Complete(ProxySettings settings, IEnumerable<string> fixedKeys, DockerGateways? gateways) => settings with
    {
        HomeAddresses = [.. Caddy.Protection.AddressRules.CanonicalList(fixedKeys.Concat(settings.GuardAllowlist ?? [])).Order(StringComparer.Ordinal)],
        Gateways = (gateways ?? new DockerGateways(null, null)).With(settings.Gateways),
    };

    public Task<IReadOnlyList<string>?> GatewaysAsync(CancellationToken ct) => _gateways.CurrentAsync(ct);

    public async Task<ProxySettings> WithAppAliasesAsync(ProxySettings settings, IReadOnlyList<RouteData> routes, CancellationToken ct) =>
        reaches is null ? settings : Aliased(settings, await reaches.AppAliasesAsync(routes.SelectMany(ConfigBuilder.Targets), settings.AppUpstream, ct));

    /// <summary>The settings with these names of the app added to the ones they have (stored settings keep theirs); unchanged when there is no new one.</summary>
    public static ProxySettings Aliased(ProxySettings settings, IReadOnlyList<string>? found) =>
        found is null ? settings : settings with { AppAliases = [.. found.Concat(settings.AppAliases ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] };

    public async Task<ProxySettings> ReadAsync(CancellationToken ct)
    {
        var stored = await store.GetInstanceAsync(ct);
        // the owner's own addresses (section 13): the fixed list of the Protection pages with the allow-list, canonical and sorted; part of what a revision keeps
        var fixedKeys = await db.QueryAsync("select key from fixed_addresses", r => r.GetString(0), ct);
        var settings = Complete(ProxySettingRules.Read(stored), fixedKeys, gateways);
        if (reaches is not null) settings = await WithAppAliasesAsync(settings, await db.QueryAsync(ProxyStore.WantedRoutesSql, ProxyStore.ReadRoute, ct), ct);
        // the block lists and the country rule: the choice from the settings, the ranges from what is stored now (ARCHITECTURE.md, section 12)
        return shield is null ? settings : settings with { Shield = await shield.BuildAsync(Caddy.Shield.ShieldService.ChoiceFrom(stored), ct) };
    }
}

/// <summary>One apply at a time: an in-process lock first, then a PostgreSQL advisory lock held on its own connection until the apply ends.</summary>
public sealed class PgApplyLock(NpgsqlDataSource db) : IApplyLock
{
    private const long Key = 0x43414444_59415031;   // "CADDYAP1"
    private static readonly SemaphoreSlim Local = new(1, 1);

    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct)
    {
        if (!await Local.WaitAsync(0, ct)) return null;
        NpgsqlConnection? conn = null;
        try
        {
            conn = await db.OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "select pg_try_advisory_lock($1)";
            cmd.Parameters.Add(new NpgsqlParameter { Value = Key });
            if (await cmd.ExecuteScalarAsync(ct) is true) return new Held(conn);
            await conn.DisposeAsync(); Local.Release();
            return null;
        }
        catch { if (conn is not null) await conn.DisposeAsync(); Local.Release(); throw; }
    }

    private sealed class Held(NpgsqlConnection conn) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await using var cmd = conn.CreateCommand(); cmd.CommandText = "select pg_advisory_unlock($1)"; cmd.Parameters.Add(new NpgsqlParameter { Value = Key }); await cmd.ExecuteScalarAsync(); }
            finally { await conn.DisposeAsync(); Local.Release(); }
        }
    }
}
