using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Base.Tests;

/// <summary>
/// The Google door of a hub for the tests (<c>GET /api/apps/v1/google-client</c>, JulOS decision 144): Bearer app key, the answer <c>200 {clientId, clientSecret, version}</c>, <c>401</c>, <c>403</c>, <c>404 {"error":"not_set"}</c> or <c>429</c>.
/// What it answers is set per test (<see cref="Answer"/>); every call is kept, and so is every visit to <c>/elsewhere</c> (where a redirect would lead).
/// </summary>
internal sealed class TestGoogleHub : IAsyncDisposable
{
    public const string Key = "test-google-key-0000-aaaa";
    public const string ClientId = "hub-client-id.example";
    public const string ClientSecret = "HUB-CLIENT-SECRET-NOT-FOR-LOGS";

    public sealed record Call(string Method, string Authorization);

    private WebApplication? _app;
    public string Url { get; private set; } = "";
    public List<Call> Calls { get; } = [];
    public int Elsewhere { get; private set; }

    /// <summary>The answer to a call (its number from 1); null: <c>200</c> with the client and <see cref="Version"/>.</summary>
    public Func<HttpContext, int, IResult>? Answer { get; set; }
    public string Id { get; set; } = ClientId;
    public string Secret { get; set; } = ClientSecret;
    public long Version { get; set; } = 1;

    public static async Task<TestGoogleHub> StartAsync()
    {
        var hub = new TestGoogleHub();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        hub.Map(app);
        await app.StartAsync();
        hub.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        hub._app = app;
        return hub;
    }

    private void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/apps/v1/google-client", (HttpContext ctx) =>
        {
            int n;
            lock (Calls) { Calls.Add(new Call(ctx.Request.Method, ctx.Request.Headers.Authorization.ToString())); n = Calls.Count; }
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Headers.Authorization.ToString() != "Bearer " + Key) return Results.Json(new { error = "unauthorized" }, statusCode: 401);
            if (Answer is { } answer) return answer(ctx, n);
            return Results.Json(new { clientId = Id, clientSecret = Secret, version = Version });
        });
        app.MapGet("/elsewhere", () => { Elsewhere++; return Results.Json(new { clientId = "other.example", clientSecret = "elsewhere-secret", version = 9 }); });
    }

    public async Task StopAsync()
    {
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); _app = null; }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
