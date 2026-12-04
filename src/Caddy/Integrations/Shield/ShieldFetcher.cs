using System.Net;
using Caddy.Dns;

namespace Caddy.Shield;

/// <summary>
/// The one way the lists and the country data are fetched (ARCHITECTURE.md, section 12), with the outbound rules of the app: only through <see cref="Outbound.Handler"/>
/// (no system proxy, no private or loopback target), https only, no redirect except to the same host over https (at most two), a time limit and a size limit counted while the
/// answer is read. Every failure is a code (<c>fetch_failed</c>, <c>too_large</c>, <c>redirect_refused</c>, <c>not_found</c>), never an exception for the caller.
/// With the development setup and a fixture folder (<c>CADDY_SHIELD_FIXTURES</c>) it reads files from that folder instead and never opens a connection.
/// </summary>
public sealed class ShieldFetcher
{
    public const string FixtureVariable = "CADDY_SHIELD_FIXTURES";
    private readonly bool _development; private readonly string? _fixtures; private readonly Func<HttpMessageHandler>? _handler;

    /// <summary>The setup of this process: the fixture folder only counts while the development setup is on (the environment of the host, never a stored setting).</summary>
    public ShieldFetcher() : this(DevSetup.IsOn, DevSetup.IsOn ? Environment.GetEnvironmentVariable(FixtureVariable) : null) { }

    /// <param name="handler">tests: a handler that answers without a network</param>
    public ShieldFetcher(bool development, string? fixtures, Func<HttpMessageHandler>? handler = null) { _development = development; _fixtures = string.IsNullOrWhiteSpace(fixtures) ? null : fixtures; _handler = handler; }

    public bool UsesFixtures => _fixtures is not null;

    /// <summary>Copies the answer to <paramref name="dest"/>. Null on success, else the error code. At most <paramref name="max"/> bytes.</summary>
    public async Task<string?> DownloadAsync(string url, Stream dest, long max, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        try
        {
            if (_fixtures is not null) return await FromFixtureAsync(url, dest, max, cts.Token);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return "fetch_failed";
            using var http = new HttpClient(_handler?.Invoke() ?? Outbound.Handler(_development), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            for (var hop = 0; hop < 3; hop++)
            {
                using var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop == 2 || res.Headers.Location is not { } to) return "redirect_refused";
                    var next = to.IsAbsoluteUri ? to : new Uri(uri, to);
                    if (next.Scheme != Uri.UriSchemeHttps || !string.Equals(next.Host, uri.Host, StringComparison.OrdinalIgnoreCase)) return "redirect_refused";   // another host is never followed
                    uri = next; continue;
                }
                if (res.StatusCode == HttpStatusCode.NotFound) return "not_found";
                if (!res.IsSuccessStatusCode) return "fetch_failed";
                if (res.Content.Headers.ContentLength is { } len && len > max) return "too_large";
                await using var body = await res.Content.ReadAsStreamAsync(cts.Token);
                return await CopyLimitedAsync(body, dest, max, cts.Token);
            }
            return "redirect_refused";
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or UriFormatException) { return "fetch_failed"; }
    }

    private async Task<string?> FromFixtureAsync(string url, Stream dest, long max, CancellationToken ct)
    {
        var name = Path.GetFileName(new Uri(url).AbsolutePath);
        // the monthly file of the real address has a month in its name; the fixture has not
        if (name.StartsWith("dbip-country-lite-", StringComparison.Ordinal) && name.EndsWith(".csv.gz", StringComparison.Ordinal)) name = "dbip-country-lite.csv.gz";
        if (name.Length == 0 || name != Path.GetFileName(name)) return "fetch_failed";
        var path = Path.Combine(_fixtures!, name);
        if (!File.Exists(path)) return "not_found";
        await using var f = File.OpenRead(path);
        return await CopyLimitedAsync(f, dest, max, ct);
    }

    /// <summary>Reads at most <paramref name="max"/> bytes; one more byte is "too_large", so a long answer stops being read at once.</summary>
    internal static async Task<string?> CopyLimitedAsync(Stream from, Stream to, long max, CancellationToken ct)
    {
        var buffer = new byte[81920]; long total = 0;
        while (true)
        {
            var n = await from.ReadAsync(buffer, ct);
            if (n == 0) return null;
            total += n;
            if (total > max) return "too_large";
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }
}
