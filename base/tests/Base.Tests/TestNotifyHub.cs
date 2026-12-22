using System.Text.Json;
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
/// The message door of a hub for the tests (<c>POST /api/apps/notify</c>), shaped as JulOS built it (docs/SCOPE-HUB.md part d): Bearer app key, a body of kind/title/body/href/audience/dedupe, the answer
/// <c>{ results: [{ person, delivered }], dropped? }</c> or <c>{ error: { code, message } }</c>. What it answers can be set per test; every call is kept, and so is every visit to <c>/elsewhere</c> (where a redirect
/// would lead: a client that follows it shows up there).
/// </summary>
internal sealed class TestNotifyHub : IAsyncDisposable
{
    public const string Key = "test-notify-key-0000-aaaa";
    /// <summary>What the hub writes into its error messages: it must never reach a log or a page.</summary>
    public const string HubMessage = "HUB-MESSAGE-NOT-FOR-PEOPLE";

    public sealed record Call(Dictionary<string, string> Headers, string Body, string Method)
    {
        public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();
    }

    private WebApplication? _app;
    public string Url { get; private set; } = "";
    public List<Call> Calls { get; } = [];

    /// <summary>The calls of <c>POST /api/apps/errors</c> (decision 784), kept apart from the messages.</summary>
    public List<Call> ErrorCalls { get; } = [];

    /// <summary>The answer to a call of the error door (its number from 1); null: 200 with <c>{ "taken": n }</c>.</summary>
    public Func<HttpContext, int, Task<IResult>>? ErrorAnswer { get; set; }
    public int Elsewhere { get; private set; }

    /// <summary>The answer to a call (its number from 1); null: the normal one, every person delivered by the hub.</summary>
    public Func<HttpContext, int, Task<IResult>>? Answer { get; set; }

    public static async Task<TestNotifyHub> StartAsync()
    {
        var hub = new TestNotifyHub();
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

    public static IResult Error(int status, string code) => Results.Json(new { error = new { code, message = HubMessage } }, statusCode: status);

    private void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/apps/notify", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync();
            int n;
            lock (Calls) { Calls.Add(new Call(ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body, ctx.Request.Method)); n = Calls.Count; }
            if (ctx.Request.Headers.Authorization.ToString() != "Bearer " + Key) return Error(401, "invalid_key");
            if (Answer is { } answer) return await answer(ctx, n);
            var audience = JsonDocument.Parse(body).RootElement.GetProperty("audience");
            var person = audience.TryGetProperty("person", out var p) ? p.GetString()! : "role-member-1";
            return Results.Json(new { results = new[] { new { person, delivered = "hub" } } });
        });
        app.MapPost("/api/apps/errors", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync();
            int n;
            lock (ErrorCalls) { ErrorCalls.Add(new Call(ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body, ctx.Request.Method)); n = ErrorCalls.Count; }
            if (ctx.Request.Headers.Authorization.ToString() != "Bearer " + Key) return Error(401, "invalid_key");
            if (ErrorAnswer is { } answer) return await answer(ctx, n);
            return Results.Json(new { taken = JsonDocument.Parse(body).RootElement.GetProperty("reports").GetArrayLength() });
        });
        app.MapGet("/elsewhere", () => { Elsewhere++; return Results.Json(new { results = Array.Empty<object>() }); });
        app.MapPost("/elsewhere", () => { Elsewhere++; return Results.Json(new { results = Array.Empty<object>() }); });
    }

    /// <summary>The hub goes away (the port stays closed).</summary>
    public async Task StopAsync()
    {
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); _app = null; }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
