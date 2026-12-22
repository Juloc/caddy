using System.Net;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// SEC-07: a door can write its refusals in the app's own shape (<c>ApiDoor.Refuse</c>): the guard's 401 and 413 and the errors of a <c>[ServiceEndpoint]</c> of the area Door (the input, a result error). The status stays the guard's; a writer that
/// fails still refuses, in the shape of the base.
/// </summary>
public class DoorRefusalTests
{
    private const string Key = "Bearer test-door-key-1";

    private static ValueTask<bool> KeyOk(HttpContext ctx) => ValueTask.FromResult(ctx.Request.Headers.Authorization == Key);

    /// <summary>The shape of a gateway's contract: <c>{"error":{"code","message"}}</c>.</summary>
    private static Task AppShape(HttpContext ctx, Error error)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { code = error.Code, message = error.Message } }));
    }

    public sealed record Say(string Text);

    [ServiceEndpoint("POST", "/api/app/say")]
    private sealed class DoorSay : Service<Say, Say>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override Error? Validate(Say input) => string.IsNullOrEmpty(input.Text) ? Error.Invalid("text.required", "The text is required.") : null;
        protected override ValueTask<Result<Say>> Run(Call<Say> c) =>
            ValueTask.FromResult<Result<Say>>(c.In.Text == "missing" ? Error.NotFound("say.missing", "Nothing to say.") : c.In);
    }

    private static async Task<StartAppKit> StartAsync(TestDb db, Func<HttpContext, Error, Task>? writer) =>
        await StartAppKit.StartAsync(db, options: o => o with
        {
            Doors = [new ApiDoor("/api/app", KeyOk, 1024) { Refuse = writer }, new ApiDoor("/api/plain", KeyOk, 1024)],
        }, configure: b =>
        {
            b.Services.AddSingleton<DoorSay>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<DoorSay>());
        }, map: app => app.MapGet("/api/plain/x", () => "plain"));

    private static HttpRequestMessage Call(string url, string? key = Key, string? json = null, HttpMethod? method = null)
    {
        var r = new HttpRequestMessage(method ?? (json is null ? HttpMethod.Get : HttpMethod.Post), url);
        if (key is not null) r.Headers.TryAddWithoutValidation("Authorization", key);
        if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return r;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    [Fact]
    public async Task A_door_with_a_writer_refuses_401_and_413_and_the_errors_of_its_services_in_the_shape_of_the_app()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, AppShape);
        var ct = TestContext.Current.CancellationToken;

        // 401 from the check: the guard's status, the app's shape
        var nobody = await kit.Client.SendAsync(Call("/api/app/say", key: "Bearer wrong", json: "{\"text\":\"hi\"}"), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.StartsWith("application/json", nobody.Content.Headers.ContentType!.ToString());
        var e401 = await Body(nobody);
        Assert.Equal("auth.none", e401.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("Not signed in.", e401.GetProperty("error").GetProperty("message").GetString());
        Assert.False(e401.TryGetProperty("message", out _));                      // not base's shape

        // 413: declared too large, and refused before the body is read
        var big = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"" + new string('a', 2000) + "\"}"), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal("too_large", (await Body(big)).GetProperty("error").GetProperty("code").GetString());

        // the errors of the service: the input's own check, an error result, and a body that is not JSON
        var invalid = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"\"}"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("text.required", (await Body(invalid)).GetProperty("error").GetProperty("code").GetString());
        var missing = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"missing\"}"), ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("say.missing", (await Body(missing)).GetProperty("error").GetProperty("code").GetString());
        var broken = await kit.Client.SendAsync(Call("/api/app/say", json: "[1,2"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Equal("invalid", (await Body(broken)).GetProperty("error").GetProperty("code").GetString());

        // a good call is untouched
        var ok = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"hi\"}"), ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("hi", (await Body(ok)).GetProperty("text").GetString());

        // a door of the same app without a writer keeps the shape of the base
        var plain = await kit.Client.SendAsync(Call("/api/plain/x", key: null), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, plain.StatusCode);
        Assert.Equal("auth.none", (await Body(plain)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_door_without_a_writer_keeps_the_shape_of_the_base_for_its_services_too()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, null);
        var ct = TestContext.Current.CancellationToken;
        var nobody = await kit.Client.SendAsync(Call("/api/app/say", key: null, json: "{\"text\":\"hi\"}"), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Equal("auth.none", (await Body(nobody)).GetProperty("error").GetString());
        var invalid = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"\"}"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var doc = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct));
        Assert.Equal("text.required", doc.RootElement.GetProperty("error").GetString());
        Assert.Equal("The text is required.", doc.RootElement.GetProperty("message").GetString());
        var big = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"" + new string('a', 2000) + "\"}"), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal("too_large", (await Body(big)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_writer_that_throws_still_refuses_in_the_shape_of_the_base_without_details_and_never_passes()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        // one writer fails at once, one fails after it wrote half a body, one fails after the status was changed
        foreach (var writer in new Func<HttpContext, Error, Task>[]
        {
            (_, _) => throw new InvalidOperationException("secret detail of the writer"),
            async (ctx, e) => { ctx.Response.ContentType = "text/plain"; await ctx.Response.WriteAsync("{\"error\":{\"co"); throw new InvalidOperationException("secret detail of the writer"); },
            async (ctx, e) => { ctx.Response.StatusCode = 200; await Task.Yield(); throw new InvalidOperationException("secret detail of the writer"); },
        })
        {
            await using var kit = await StartAsync(db, writer);
            var ct = TestContext.Current.CancellationToken;
            var nobody = await kit.Client.SendAsync(Call("/api/app/say", key: null, json: "{\"text\":\"hi\"}"), ct);
            Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
            var text = await nobody.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain("secret", text);
            Assert.Equal("auth.none", JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
            Assert.StartsWith("application/json", nobody.Content.Headers.ContentType!.ToString());
            var big = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"" + new string('a', 2000) + "\"}"), ct);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
            var invalid = await kit.Client.SendAsync(Call("/api/app/say", json: "{\"text\":\"\"}"), ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("text.required", JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetString());
            // and nothing got through: the key is still needed
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call("/api/app/say", key: "Bearer nope", json: "{\"text\":\"hi\"}"), ct)).StatusCode);
            Assert.DoesNotContain("secret", kit.Logs.All);                      // the exception's text is not even logged, only its type
        }
    }

    [Fact]
    public async Task A_writer_cannot_change_the_status_of_the_guard()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, async (ctx, e) => { ctx.Response.StatusCode = 200; await AppShape(ctx, e); });
        var r = await kit.Client.SendAsync(Call("/api/app/say", key: null, json: "{\"text\":\"hi\"}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }
}
