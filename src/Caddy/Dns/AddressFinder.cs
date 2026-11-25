using System.Net;
using System.Text;

namespace Caddy.Dns;

/// <summary>What the two services answered (null: no usable answer).</summary>
public sealed record AddressAnswers(string? A, string? B);

public interface IAddressFinder { Task<AddressAnswers> FindAsync(bool v6, bool allowPlainHttp, CancellationToken ct); }

/// <summary>
/// Asks two independent services which address the world sees (section 9). The list is a setting; https only (plain http only in the development setup), no redirects,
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
        var urls = (v6 ? s.DdnsServicesV6 : s.DdnsServicesV4) is { Count: >= 2 } own ? own : (v6 ? DefaultV6 : DefaultV4);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        var answers = await Task.WhenAll(urls.Take(2).Select(u => Ask(http, u, allowPlainHttp, Timeout, ct)));
        return new AddressAnswers(answers[0], answers[1]);
    }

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
