using System.Net;
using System.Text;

namespace Caddy.Dns;

/// <summary>What the two services answered (null: no usable answer).</summary>
public sealed record AddressAnswers(string? A, string? B, string? Problem = null);

public interface IAddressFinder { Task<AddressAnswers> FindAsync(bool v6, bool allowPlainHttp, CancellationToken ct); }

/// <summary>
/// Asks independent services (up to four listed) which address the world sees (section 9). The list is a setting; https only (plain http only in the development setup), no redirects,
/// a 5 s timeout, the answer limited to 64 bytes and read only as an IP address. A service that fails gives no answer, never an exception.
/// </summary>
public sealed class AddressFinder(Caddy.Proxy.IProxySettingsSource settings) : IAddressFinder
{
    /// <summary>One limit around a whole question: connecting, the headers and the body. A service that sends its headers and then waits ends here, not at the shutdown.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    public static readonly string[] DefaultV4 = ["https://api.ipify.org", "https://ipv4.icanhazip.com"], DefaultV6 = ["https://api64.ipify.org", "https://ipv6.icanhazip.com"];

    public async Task<AddressAnswers> FindAsync(bool v6, bool allowPlainHttp, CancellationToken ct)
    {
        var s = await settings.ReadAsync(ct);
        var own = v6 ? s.DdnsServicesV6 : s.DdnsServicesV4;
        string[] urls;
        if (own is null || own.Count == 0) urls = v6 ? DefaultV6 : DefaultV4;
        else
        {
            // a list of one entry (or of two names of one host) is a mistake, not a reason to fall back to the defaults: two independent services must agree
            urls = [.. own.DistinctBy(HostOf, StringComparer.OrdinalIgnoreCase).Take(4)];
            if (urls.Length < 2) return new AddressAnswers(null, null, "ddns.services_invalid");
        }
        using var http = Outbound.Client(allowPlainHttp, Timeout + TimeSpan.FromSeconds(1), 1024);
        var answers = await Task.WhenAll(urls.Select(u => Ask(http, u, allowPlainHttp, Timeout, ct)));
        var got = answers.Where(a => a is not null).Take(2).ToArray();   // every listed service is asked; the first two that answer are the two that must agree
        return new AddressAnswers(got.ElementAtOrDefault(0), got.ElementAtOrDefault(1));
    }

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    private static async Task<string?> Ask(HttpClient http, string url, bool allowPlainHttp, TimeSpan timeout, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(timeout);
        var ct = limit.Token;
        if (!(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || allowPlainHttp && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return null;
        try
        {
            using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!res.IsSuccessStatusCode) return null;
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[65]; var read = 0; int n;
            while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0) read += n;
            if (read > 64) return null;                                                      // longer than any address: not an address service answer
            var text = Encoding.ASCII.GetString(buffer, 0, read).Trim();
            return IPAddress.TryParse(text, out _) ? text : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return null; }
    }
}
