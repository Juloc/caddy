using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;

namespace Caddy.Proxy;

public sealed record ProviderTestResult(bool Ok, string? Code, string? Message);

/// <summary>"Test connection": logs in at the provider with the stored secret and logs out again. Nothing else is called, nothing is changed at the provider.</summary>
public sealed class ProviderTester(ProxyStore store)
{
    public const string DefaultEndpoint = "https://ccp.netcup.net/run/webservice/servers/endpoint.php?JSON";

    public async Task<ProviderTestResult?> TestAsync(Guid id, CancellationToken ct)
    {
        if (await store.FindProviderAsync(id, ct) is not { } provider) return null;
        if (await store.SecretAsync(id, ct) is not { } secret) return new(false, "secrets.unreadable", "The stored secret cannot be read.");
        var endpoint = provider.Endpoint.Length > 0 ? provider.Endpoint : DefaultEndpoint;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };   // an address that redirects would carry the credentials on
        try
        {
            var login = await Call(http, endpoint, "login", new JsonObject { ["customernumber"] = provider.CustomerNumber, ["apikey"] = secret.ApiKey, ["apipassword"] = secret.ApiPassword }, ct);
            if (login["status"]?.GetValue<string>() != "success")
                return new(false, "provider.login_failed", login["longmessage"]?.GetValue<string>() ?? login["shortmessage"]?.GetValue<string>());
            var session = login["responsedata"]?["apisessionid"]?.GetValue<string>();
            if (session is not null)
                await Call(http, endpoint, "logout", new JsonObject { ["customernumber"] = provider.CustomerNumber, ["apikey"] = secret.ApiKey, ["apisessionid"] = session }, ct);
            return new(true, null, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return new(false, "provider.unreachable", e.Message);
        }
    }

    private static async Task<JsonNode> Call(HttpClient http, string endpoint, string action, JsonObject param, CancellationToken ct)
    {
        var body = new JsonObject { ["action"] = action, ["param"] = param }.ToJsonString();
        using var res = await http.PostAsync(endpoint, new StringContent(body, Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) ?? throw new JsonException("Empty answer.");
    }
}
