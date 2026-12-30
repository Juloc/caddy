using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Caddy.Apps;

namespace Caddy.Proxy;

/// <summary>Looks targets up the way this app sees them: on its Docker networks the resolver knows container names, service names and aliases.</summary>
public interface ITargetResolver
{
    /// <summary>The addresses behind a name (or an address written as text); empty when it cannot be resolved.</summary>
    Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct);
    /// <summary>The name of an address (Docker answers "container.network"); null when there is none.</summary>
    Task<string?> NameAsync(IPAddress address, CancellationToken ct);
    /// <summary>The addresses of this app itself, loopback left out.</summary>
    IReadOnlyList<IPAddress> Own { get; }
}

/// <summary>The real one: the resolver of this machine, two seconds per question.</summary>
public sealed class DnsTargetResolver : ITargetResolver
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public async Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct)
    {
        try { return await System.Net.Dns.GetHostAddressesAsync(host, ct).WaitAsync(Limit, ct); }
        catch (Exception e) when (e is SocketException or ArgumentException or TimeoutException) { return []; }
    }

    public async Task<string?> NameAsync(IPAddress address, CancellationToken ct)
    {
        try { var name = (await System.Net.Dns.GetHostEntryAsync(address).WaitAsync(Limit, ct)).HostName; return name == address.ToString() ? null : name; }
        catch (Exception e) when (e is SocketException or ArgumentException or TimeoutException) { return null; }
    }

    public IReadOnlyList<IPAddress> Own =>
        [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)];
}

/// <summary>
/// What the targets of one question reach, as far as it can be told: per host name the addresses and container names behind it (made by <see cref="TargetReaches"/>). Pure data. A host that is not in it could not be resolved.
/// </summary>
public sealed class TargetReach(IReadOnlyDictionary<string, IReadOnlySet<string>>? known = null)
{
    /// <summary>The key of a target that is the Docker host itself: any published container may be behind it.</summary>
    public const string DockerHost = "docker-host";
    public static readonly TargetReach Unknown = new();

    public static string Host(string host) => host.Trim().TrimStart('[').TrimEnd(']', '.').ToLowerInvariant();

    /// <summary>
    /// May the two targets lead to the same service? Never on different ports. On the same port: yes for the same name, for names that share an address or a container, for the Docker host, and whenever one of the two cannot be resolved.
    /// </summary>
    public bool MayBeSame(string hostA, int portA, string hostB, int portB)
    {
        if (portA != portB) return false;
        var (a, b) = (Host(hostA), Host(hostB));
        if (a == b) return true;
        if (known is null || !known.TryGetValue(a, out var x) || !known.TryGetValue(b, out var y)) return true;
        return x.Contains(DockerHost) || y.Contains(DockerHost) || x.Overlaps(y);
    }

    /// <summary>The same for two targets written "host:port".</summary>
    public bool MayBeSame(string a, string b)
    {
        var (x, y) = (Address.Split(a, 80), Address.Split(b, 80));
        return MayBeSame(x.Host, x.Port, y.Host, y.Port);
    }
}

/// <summary>Resolves targets when a question is asked (an ask of an app, a tool's apply, a build): the answers of now, nothing kept.</summary>
public sealed class TargetReaches(ITargetResolver resolver, GatewaySource? gateways = null)
{
    public async Task<TargetReach> ForAsync(IEnumerable<string?> hosts, CancellationToken ct)
    {
        var names = hosts.OfType<string>().Select(TargetReach.Host).Where(h => h.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return TargetReach.Unknown;
        var gateway = gateways is null ? null : await gateways.CurrentAsync(ct);
        var found = await Task.WhenAll(names.Select(async h => (Host: h, Keys: await KeysAsync(h, gateway, ct))));
        return new TargetReach(found.Where(x => x.Keys is not null).ToDictionary(x => x.Host, x => x.Keys!, StringComparer.Ordinal));
    }

    private async Task<IReadOnlySet<string>?> KeysAsync(string host, IReadOnlyList<string>? gateway, CancellationToken ct)
    {
        var addresses = await resolver.AddressesAsync(host, ct);
        if (addresses.Count == 0) return null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (host is InstallerRules.DockerHostName or "gateway.docker.internal") keys.Add(TargetReach.DockerHost);
        foreach (var address in addresses.Select(Plain))
        {
            // every way to write "the proxy itself" is one place
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) { keys.Add("loopback"); continue; }
            keys.Add(address.ToString());
            if (GatewayEntries.IsGateway(address.ToString(), gateway)) keys.Add(TargetReach.DockerHost);
            // a container has another address on every network, and an alias may be known on one of them only: its name is the same on all
            if (await resolver.NameAsync(address, ct) is { } name)
            {
                var full = TargetReach.Host(name);
                keys.Add("name:" + (full.LastIndexOf('.') is > 0 and var dot ? full[..dot] : full));
            }
        }
        return keys;
    }

    private static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : new IPAddress(a.GetAddressBytes());

    /// <summary>The names among the routes' targets that reach this app under another name than <paramref name="appUpstream"/> has (<see cref="ProxySettings.AppAliases"/>); null when there is none.</summary>
    public async Task<IReadOnlyList<string>?> AppAliasesAsync(IEnumerable<(string Host, int Port)> targets, string appUpstream, CancellationToken ct)
    {
        var app = Address.Split(appUpstream, 80);
        var names = targets.Where(t => t.Port == app.Port).Select(t => TargetReach.Host(t.Host)).Where(h => h != TargetReach.Host(app.Host)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return null;
        var own = resolver.Own.Concat(await resolver.AddressesAsync(app.Host, ct)).Select(Plain).Where(a => !IPAddress.IsLoopback(a)).ToHashSet();
        var found = new List<string>();
        foreach (var name in names)
            if ((await resolver.AddressesAsync(name, ct)).Select(Plain).Any(own.Contains)) found.Add(name);
        return found.Count == 0 ? null : found;
    }
}
