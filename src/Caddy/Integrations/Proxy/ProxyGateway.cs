using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Base.Core;

namespace Caddy.Proxy;

/// <summary>
/// The admin API of Caddy over a unix socket (ARCHITECTURE.md, section 3), and nothing else: no Docker socket, no shell. It uses
/// <c>GET /config/</c>, <c>POST /load</c> and <c>POST /adapt</c> only. The path of the socket comes from the caller's settings, else from the setting read at the call.
/// </summary>
public sealed class ProxyGateway(IProxySettingsSource settings) : IProxyGateway
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(5), LoadTimeout = TimeSpan.FromSeconds(30);

    private static HttpClient Socket(string path) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await s.ConnectAsync(new UnixDomainSocketEndPoint(path), ct); return new NetworkStream(s, ownsSocket: true); }
            catch { s.Dispose(); throw; }
        },
        UseProxy = false,
    }) { BaseAddress = new Uri("http://localhost/"), Timeout = LoadTimeout };

    public async Task<Result<string>> ReadConfigAsync(CancellationToken ct, string? adminSocket = null)
    {
        try
        {
            using var http = Socket(adminSocket ?? (await settings.ReadAsync(ct)).AdminSocket);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(Short);
            using var res = await http.GetAsync("config/", cts.Token);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : new Error(ErrorKind.Failed, "proxy.unreachable", $"HTTP {(int)res.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new Error(ErrorKind.Failed, "proxy.unreachable", e.Message);
        }
    }

    public async Task<LoadResult> LoadAsync(string json, bool force, CancellationToken ct, string? adminSocket = null)
    {
        try
        {
            using var http = Socket(adminSocket ?? (await settings.ReadAsync(ct)).AdminSocket);
            using var req = new HttpRequestMessage(HttpMethod.Post, "load") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (force) req.Headers.CacheControl = new CacheControlHeaderValue { MustRevalidate = true };
            using var res = await http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode) return new(LoadOutcome.Loaded);
            var body = await res.Content.ReadAsStringAsync(ct);
            return new(LoadOutcome.Rejected, ErrorText(body));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(LoadOutcome.Unknown, e.Message);
        }
    }

    /// <summary>Caddy answers {"error":"..."}; the text is kept as it is (it names the module and the reason).</summary>
    private static string ErrorText(string body)
    {
        try { return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("error").GetString() ?? body; }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { return body.Length > 2000 ? body[..2000] : body; }
    }

    public async Task<Result<string>> AdaptAsync(string caddyfile, CancellationToken ct)
    {
        try
        {
            using var http = Socket((await settings.ReadAsync(ct)).AdminSocket);
            using var content = new StringContent(caddyfile, Encoding.UTF8, "text/caddyfile");
            using var res = await http.PostAsync("adapt", content, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            return res.IsSuccessStatusCode ? body : new Error(ErrorKind.Invalid, "custom.syntax", ErrorText(body));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new Error(ErrorKind.Failed, "proxy.unreachable", e.Message);
        }
    }

    public async Task<bool> CanaryAsync(ProxySettings s, CancellationToken ct)
    {
        try
        {
            var host = Hostname(s.ProbeAddress);
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Short };
            return await http.GetStringAsync($"http://{host}:{s.CanaryPort}/", ct) == "ok";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or TaskCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    public async Task<HttpProbe> ProbeAsync(ProxySettings s, string host, string path, CancellationToken ct)
    {
        var (address, port) = Split(s.ProbeAddress);
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, token) =>
            {
                var sock = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await sock.ConnectAsync(address, port, token); return new NetworkStream(sock, true); }
                catch { sock.Dispose(); throw; }
            },
            // the certificate is not judged here (it may be pending or issued by a test authority): only whether an answer comes
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        };
        using var http = new HttpClient(handler) { Timeout = Short };
        try
        {
            using var res = await http.GetAsync($"https://{host}{path}", ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            return new(true, (int)res.StatusCode, res.Headers.Location?.OriginalString, body.Length > 1000 ? body[..1000] : body);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or TaskCanceledException && !ct.IsCancellationRequested) { return new(false); }
    }

    private static string Hostname(string address) => Split(address).Host;

    private static (string Host, int Port) Split(string address)
    {
        var i = address.LastIndexOf(':');
        return i > 0 && int.TryParse(address[(i + 1)..], out var p) ? (address[..i], p) : (address, 443);
    }
}
