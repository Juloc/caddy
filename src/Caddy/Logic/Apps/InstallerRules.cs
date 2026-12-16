using System.Net;
using System.Text.RegularExpressions;
using Caddy.Proxy;

namespace Caddy.Apps;

/// <summary>The body of a PUT of an installer grant (ARCHITECTURE.md, section 13): where the app listens, who may reach it, and whether the gate stands in front.</summary>
public sealed record InstallerBody(string? Upstream, string? Reach, bool? Protected, bool? Adopt = null, string? SameAs = null);

/// <summary>What an installer's ask means once it passed the shape checks.</summary>
public sealed record InstallerAsk(string UpstreamHost, int UpstreamPort, bool HomeOnly, bool Protected, bool Adopt = false, string? SameAsHost = null, int SameAsPort = 0)
{
    public string Reach => HomeOnly ? InstallerRules.Home : InstallerRules.Internet;
    public string Upstream => $"{UpstreamHost}:{UpstreamPort}";
}

/// <summary>The answer to a proposal: a host, or none with the reason (a stable English code). <c>Adopt</c> is true only when the host is the plain name of a hand route that the PUT with <c>adopt: true</c> may take over.</summary>
public sealed record ProposalAnswer([property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] string? Host, string? Label, string? Domain, string? Reason, bool? Adopt = null);

/// <summary>
/// The pure rules of the installer's calls: the shape of an ask and the search for a free name (TEST-01). The rules of the name itself are <see cref="AppRules.Check"/>, the same as for a route that is made,
/// so a proposal is free at the moment it is made.
/// </summary>
public static class InstallerRules
{
    public const string Home = "home", Internet = "internet";
    public const int MaxSuffix = 9;

    private static readonly Regex AppId = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant);
    private static readonly Regex ServiceName = new("^[a-z0-9][a-z0-9_-]{0,62}$", RegexOptions.CultureInvariant);

    public static bool IsAppId(string? app) => app is not null && AppId.IsMatch(app);

    /// <summary>
    /// A Docker service or container name, a single label (no dot: an installer's upstream is a name on the Docker network, never a name that resolves elsewhere): no address (a name of digits only is one too, "2130706433"),
    /// not "localhost", not one of the app's own names (<paramref name="ownNames"/>: its alias and its host name), and a name the build accepts as an upstream (<see cref="ProxyValidator.IsUpstreamHost"/>:
    /// no trailing dash), so a stored row never fails a later build.
    /// </summary>
    public static bool IsServiceName(string? name, IReadOnlyCollection<string> ownNames) =>
        name is not null && ServiceName.IsMatch(name) && ProxyValidator.IsUpstreamHost(name) && !IPAddress.TryParse(name, out _) && !name.All(char.IsAsciiDigit)
        && name != "localhost" && !ownNames.Contains(name, StringComparer.Ordinal);

    /// <summary>The ask as data, or null when it is not valid: <c>upstream</c> "name:port", <c>reach</c> home or internet, <c>protected</c> optional (false) and never with the home network (the gate lives on the internet side).</summary>
    public static InstallerAsk? Parse(InstallerBody? body, IReadOnlyCollection<string> ownNames)
    {
        if (body?.Upstream is not { Length: > 0 and <= 80 } up || body.Reach is not (Home or Internet)) return null;
        var colon = up.LastIndexOf(':');
        if (colon <= 0 || colon == up.Length - 1) return null;
        var (name, port) = (up[..colon], up[(colon + 1)..]);
        if (port.Length > 5 || port[0] == '0' || !port.All(char.IsAsciiDigit) || !int.TryParse(port, out var number) || number > 65535) return null;
        if (!IsServiceName(name, ownNames)) return null;
        var prot = body.Protected ?? false;
        if (prot && body.Reach == Home) return null;
        // "same_as": the installer's statement that this address (the Docker host and a published port) reaches the same container; it must be valid like an upstream, but may be an address
        string? sameHost = null; var samePort = 0;
        if (body.SameAs is not null)
        {
            var c = body.SameAs.LastIndexOf(':');
            if (body.SameAs.Length > 80 || c < 0 || c == body.SameAs.Length - 1) return null;
            var (h, pt) = (body.SameAs[..c], body.SameAs[(c + 1)..]);
            // ":8090" (no host) is the port-only form: the Docker app knows the published port, not the machine's address (SameAsHost "" says so)
            if (pt.Length > 5 || pt[0] == '0' || !pt.All(char.IsAsciiDigit) || !int.TryParse(pt, out samePort) || samePort > 65535 || h.Length > 0 && !ProxyValidator.IsUpstreamHost(h)) return null;
            sameHost = h.ToLowerInvariant();
        }
        return new InstallerAsk(name, number, body.Reach == Home, prot, body.Adopt == true, sameHost, samePort);
    }

    /// <summary>The Docker host's gateway name: the owner's route may name it for a published port.</summary>
    public const string DockerHostName = "host.docker.internal";

    /// <summary>
    /// Does the owner's upstream host look like "this machine on the LAN" for a port-only <c>same_as</c>: an IP literal of a private range (IPv4 10/8, 172.16/12, 192.168/16; IPv6 fc00::/7) or <see cref="DockerHostName"/>. A host name, a public address and loopback never do.
    /// </summary>
    public static bool IsLanHost(string? host)
    {
        if (host is null) return false;
        if (string.Equals(host, DockerHostName, StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily switch
        {
            System.Net.Sockets.AddressFamily.InterNetwork => b[0] == 10 || b[0] == 172 && (b[1] & 0xF0) == 16 || b[0] == 192 && b[1] == 168,
            System.Net.Sockets.AddressFamily.InterNetworkV6 => (b[0] & 0xFE) == 0xFC,
            _ => false,
        };
    }

    private static readonly Regex Suffixed = new("-[2-9]$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Is this label the plain name of an app (the label the proposal offers first: the app's id), and not one of the alternatives (<c>todo-2</c> to <c>todo-9</c>)? The PUT does not carry the app's id, so this is as close as it can get:
    /// a label that is a valid app id without a <c>-2</c>..<c>-9</c> end. <c>same_as</c> counts only on such a label.
    /// </summary>
    public static bool IsPlainName(string label) => IsAppId(label) && !Suffixed.IsMatch(label);

    /// <summary>The names to try for an app: its id, then <c>-2</c> to <c>-9</c>.</summary>
    public static IEnumerable<string> Labels(string app)
    {
        yield return app;
        for (var n = 2; n <= MaxSuffix; n++) yield return $"{app}-{n}";
    }

    /// <summary>
    /// The name proposed for an app. The domain is <paramref name="preferred"/> (the setting) when the grant lists it and it is on, else the first of the grant's domains that is on, by name. A name that passes the
    /// rules of an ask is free; one that is taken or does not fit the grant's patterns is skipped, any other reason (the grant is off, the limits are used up) ends the search with that reason.
    /// With <paramref name="ask"/> (the upstream the asker names; null = today's behaviour) the plain name is preferred when it is the hand route that <see cref="AppRules.Adopt"/> would let the PUT take over: the answer says <c>adopt: true</c>.
    /// </summary>
    public static ProposalAnswer Propose(GrantRule grant, string app, string? preferred, AppWorld world, InstallerAsk? ask = null, DateTimeOffset now = default)
    {
        if (!IsAppId(app)) return new(null, null, null, AppReasons.InvalidApp);
        var usable = world.Domains.Where(d => grant.DomainIds.Contains(d.Id) && d.Enabled).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var domain = usable.FirstOrDefault(d => d.Name == preferred) ?? usable.FirstOrDefault();
        if (domain is null) return new(null, null, null, grant.Enabled ? AppReasons.NoDomain : AppReasons.GrantDisabled);
        var last = AppReasons.NameUnavailable;
        foreach (var label in Labels(app))
        {
            var host = $"{label}.{domain.Name}";
            var reason = AppRules.Check(grant, host, ask?.Protected ?? false, world, null, ask?.Upstream);   // the answer to a proposal is the answer the PUT would give
            if (reason is null) return new(host, label, domain.Name, null);
            if (reason == AppReasons.NameUnavailable && ask is not null && label == app && AppRules.Adopt(grant, host, ask, world, now).Ok) return new(host, label, domain.Name, null, true);
            if (reason is not (AppReasons.NameUnavailable or AppReasons.NameNotAllowed)) return new(null, null, null, reason);
            last = reason;
        }
        return new(null, null, null, last);
    }
}
