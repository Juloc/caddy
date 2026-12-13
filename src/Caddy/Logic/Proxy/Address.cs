namespace Caddy.Proxy;

/// <summary>"host:port" taken apart, the one way the proxy code does it (probe address, upstreams).</summary>
public static class Address
{
    /// <summary>The part before the last colon is the host, the number after it the port; with no valid port the whole text is the host and <paramref name="defaultPort"/> the port.</summary>
    public static (string Host, int Port) Split(string address, int defaultPort)
    {
        var i = address.LastIndexOf(':');
        return i > 0 && int.TryParse(address[(i + 1)..], out var p) ? (address[..i], p) : (address, defaultPort);
    }
}
