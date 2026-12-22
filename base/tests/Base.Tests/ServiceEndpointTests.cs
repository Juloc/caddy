using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The JSON door of a service (1.0 step 7d, design section 9 risk 8): <c>[ServiceEndpoint]</c> maps a service with the guard of a page. The skeleton's three services (read, create, purge with a step-up) are called as a phone app would call them;
/// a Door service and a System service are registered by the test.
/// </summary>
public class ServiceEndpointTests
{
    private const string Key = "test-door-key-1";

    [ServiceEndpoint("GET", "/api/feed/ping")]
    private sealed class DoorPing : Service<None, string>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>("pong");
    }

    [ServiceEndpoint("POST", "/api/feed/echo")]
    private sealed class DoorEcho : Service<Echo, Echo>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<Echo>> Run(Call<Echo> c) => ValueTask.FromResult<Result<Echo>>(c.In);
    }

    public sealed record Echo(string Text);

    private sealed class SystemJob : Service<None, None>
    {
        public override ServiceInfo Info => ServiceInfo.System(Op.Execute);
        protected override ValueTask<Result<None>> Run(Call<None> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [ServiceEndpoint("GET", "/api/system/job")]
    private sealed class MappedSystemJob : Service<None, None>
    {
        public override ServiceInfo Info => ServiceInfo.System(Op.Execute);
        protected override ValueTask<Result<None>> Run(Call<None> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    private static ApiDoor FeedDoor => new("/api/feed", ctx => ValueTask.FromResult(ctx.Request.Headers.Authorization == "Bearer " + Key), 1024);

    private static async Task<StartAppKit> StartAsync(TestDb db) =>
        await StartAppKit.StartAsync(db, options: o => o with { Doors = [FeedDoor] });

    private static HttpRequestMessage Api(HttpMethod method, string url, TestPerson? who, string origin = "http://localhost", string? xbase = "1", string? json = null)
    {
        var r = new HttpRequestMessage(method, url);
        if (who is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
        if (method != HttpMethod.Get)
        {
            if (origin.Length > 0) r.Headers.Add("Origin", origin);
            if (xbase is not null) r.Headers.Add("X-Base", xbase);
            r.Content = new StringContent(json ?? "{}", Encoding.UTF8, "application/json");
        }
        return r;
    }

    [Fact]
    public async Task A_session_reads_the_list_as_json_and_the_guard_refuses_nobody_and_no_permission()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var guest = await kit.AddPersonAsync("Test Guest", "guest");              // a role with no permission at all
        await kit.SeedItemsAsync(member.Id, 5);
        var ct = TestContext.Current.CancellationToken;

        var ok = await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=3", member), ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/json; charset=utf-8", ok.Content.Headers.ContentType!.ToString());
        Assert.Equal("no-store", ok.Headers.CacheControl!.ToString());
        Assert.Contains("nosniff", ok.Headers.GetValues("X-Content-Type-Options"));
        using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync(ct));
        Assert.Equal(3, doc.RootElement.GetArrayLength());
        Assert.Equal(JsonValueKind.String, doc.RootElement[0].GetProperty("title").ValueKind);          // camel case
        Assert.True(doc.RootElement[0].TryGetProperty("createdAt", out _));

        // nobody: 401 with the code and an English message; a session with no permission: 403; a person who is blocked from nothing sees none of it
        var nobody = await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=3", null), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        using var err = JsonDocument.Parse(await nobody.Content.ReadAsStringAsync(ct));
        Assert.Equal("auth.none", err.RootElement.GetProperty("error").GetString());
        Assert.Equal("Not signed in.", err.RootElement.GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=3", new TestPerson(Guid.NewGuid(), "no-such-session", "x")), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=3", guest), ct)).StatusCode);

        // the input is checked before the database: a limit of 0 is a 400 with the field's code, no trip for the page
        var bad = await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=0", member), ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var notNumber = await kit.Client.SendAsync(Api(HttpMethod.Get, "/api/v1/items?limit=many", member), ct);
        Assert.Equal(HttpStatusCode.BadRequest, notNumber.StatusCode);
        // the method answers only its own
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(Api(HttpMethod.Delete, "/api/v1/items", member), ct)).StatusCode);
    }

    [Fact]
    public async Task A_changing_request_needs_the_own_origin_and_the_header_and_a_body_over_the_limit_is_413()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var ct = TestContext.Current.CancellationToken;
        const string body = "{\"title\":\"Buy milk\",\"note\":\"two litres\"}";

        var created = await kit.Client.SendAsync(Api(HttpMethod.Post, "/api/v1/items", member, json: body), ct);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.True(Guid.TryParse((await created.Content.ReadAsStringAsync(ct)).Trim('"'), out _));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));

        // a foreign origin, no origin, a null origin, a missing or wrong X-Base: refused before anything is read, and nothing is written
        foreach (var refused in new[]
        {
            Api(HttpMethod.Post, "/api/v1/items", member, origin: "https://evil.example", json: body),
            Api(HttpMethod.Post, "/api/v1/items", member, origin: "", json: body),
            Api(HttpMethod.Post, "/api/v1/items", member, origin: "null", json: body),
            Api(HttpMethod.Post, "/api/v1/items", member, xbase: null, json: body),
            Api(HttpMethod.Post, "/api/v1/items", member, xbase: "0", json: body),
        })
        {
            var r = await kit.Client.SendAsync(refused, ct);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            Assert.Equal("request.refused", doc.RootElement.GetProperty("error").GetString());
        }
        var crossSite = Api(HttpMethod.Post, "/api/v1/items", member, json: body);
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(crossSite, ct)).StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));

        // a body that is not JSON, not an object of the shape, and one that is too large (64 KiB is the default, however it is sent)
        var notJson = Api(HttpMethod.Post, "/api/v1/items", member);
        notJson.Content = new StringContent("title=x", Encoding.UTF8, "application/x-www-form-urlencoded");
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(notJson, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Api(HttpMethod.Post, "/api/v1/items", member, json: "[1,2"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Api(HttpMethod.Post, "/api/v1/items", member, json: "{\"title\":\"\"}"), ct)).StatusCode);       // the service's own check: the title is required
        var big = Api(HttpMethod.Post, "/api/v1/items", member, json: "{\"title\":\"x\",\"note\":\"" + new string('a', 70_000) + "\"}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(big, ct)).StatusCode);
        // without a declared length the body is cut off while it is read
        var streamed = Api(HttpMethod.Post, "/api/v1/items", member);
        streamed.Content = new StreamedJson(70_000);
        streamed.Content.Headers.ContentType = new("application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(streamed, ct)).StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));
    }

    /// <summary>A JSON body without a length: the server learns its size only by reading.</summary>
    private sealed class StreamedJson(int note) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"title\":\"x\",\"note\":\""));
            await stream.WriteAsync(new byte[note].Select(_ => (byte)'a').ToArray());
            await stream.WriteAsync(Encoding.UTF8.GetBytes("\"}"));
        }
        protected override bool TryComputeLength(out long length) { length = -1; return false; }
        public override string ToString() => "streamed";
    }

    [Fact]
    public async Task A_critical_step_answers_403_stepup_needed_with_its_purpose_at_the_JSON_door_which_has_no_button_to_press()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        await db.ExecAsync("insert into sk_items (id, user_id, title, note, done) values (gen_random_uuid(), $1, 'done one', '', true), (gen_random_uuid(), $1, 'open one', '', false)", member.Id);
        var ct = TestContext.Current.CancellationToken;

        var needed = await kit.Client.SendAsync(Api(HttpMethod.Post, "/api/v1/items/purge", member), ct);
        Assert.Equal(HttpStatusCode.Forbidden, needed.StatusCode);
        using (var doc = JsonDocument.Parse(await needed.Content.ReadAsStringAsync(ct)))
        {
            Assert.Equal("stepup.needed", doc.RootElement.GetProperty("error").GetString());
            Assert.Equal("items.purge", doc.RootElement.GetProperty("fields").GetProperty("purpose").GetString());
        }
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));      // nothing was written

        // the JSON door has no button, so asking again changes nothing: the step is for the page's press only (AUTH-15), and nobody is asked to sign in again
        var again = await kit.Client.SendAsync(Api(HttpMethod.Post, "/api/v1/items/purge", member), ct);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.Contains("stepup.needed", await again.Content.ReadAsStringAsync(ct));
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", member.Id));
    }

    [Fact]
    public async Task A_door_service_needs_the_key_and_no_session_origin_or_header_and_keeps_the_limit_of_its_door()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Doors = [FeedDoor] }, configure: b =>
        {
            b.Services.AddSingleton<DoorPing>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<DoorPing>());
            b.Services.AddSingleton<DoorEcho>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<DoorEcho>());
        });
        var member = await kit.AddPersonAsync("Test Person", "member");
        var ct = TestContext.Current.CancellationToken;
        HttpRequestMessage Call(HttpMethod m, string url, string? key, string? json = null, TestPerson? who = null)
        {
            var r = new HttpRequestMessage(m, url);
            if (key is not null) r.Headers.Add("Authorization", "Bearer " + key);
            if (who is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
            if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return r;
        }

        // the key, and nothing else: no Origin, no X-Base, no cookie
        var pong = await kit.Client.SendAsync(Call(HttpMethod.Get, "/api/feed/ping", Key), ct);
        Assert.Equal(HttpStatusCode.OK, pong.StatusCode);
        Assert.Equal("\"pong\"", await pong.Content.ReadAsStringAsync(ct));
        var echoed = await kit.Client.SendAsync(Call(HttpMethod.Post, "/api/feed/echo", Key, "{\"text\":\"hello\"}"), ct);
        Assert.Equal(HttpStatusCode.OK, echoed.StatusCode);
        Assert.Equal("{\"text\":\"hello\"}", await echoed.Content.ReadAsStringAsync(ct));

        // no key, a wrong key, or only a session: 401 (a session opens nothing behind a door)
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(HttpMethod.Get, "/api/feed/ping", null), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(HttpMethod.Get, "/api/feed/ping", "wrong"), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(HttpMethod.Get, "/api/feed/ping", null, who: member), ct)).StatusCode);
        // the limit of the door (1024 bytes here) counts, before the body is read
        var big = await kit.Client.SendAsync(Call(HttpMethod.Post, "/api/feed/echo", Key, "{\"text\":\"" + new string('a', 2000) + "\"}"), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        // an answer that carries the headers of every answer
        Assert.Contains("nosniff", pong.Headers.GetValues("X-Content-Type-Options"));
        Assert.Equal("no-store", pong.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_declared_endpoints_are_checked_at_start_and_a_system_service_is_never_mapped()
    {
        var door = FeedDoor;
        IService[] Of(params IService[] s) => s;
        // a good declaration
        var good = ServiceEndpoints.Declared(Of(new DoorPing(), new DoorEcho()), [door]);
        Assert.Equal(["GET /api/feed/ping", "POST /api/feed/echo"], good.Select(d => d.Method + " " + d.Path).ToArray());
        Assert.All(good, d => Assert.Equal(Area.Door, d.Area));
        // a System service is only called from inside; with the attribute it stops the start, without it it is simply not on the list
        var ex = Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new MappedSystemJob()), [door]));
        Assert.Contains("System service", ex.Message);
        Assert.Empty(ServiceEndpoints.Declared(Of(new SystemJob()), [door]));
        // a Door service outside every door, and a session service inside one, are refused
        var outside = Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new DoorPing()), []));
        Assert.Contains("lies under none of the app's Doors", outside.Message);
        var inside = Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new StartApp.Items.ApiReadItems()), [new ApiDoor("/api/v1", _ => ValueTask.FromResult(true), 10)]));
        Assert.Contains("only Door services", inside.Message);
        // a raw door's path and a path twice
        Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new HealthClash()), [door]));
    }

    [ServiceEndpoint("GET", RawDoors.Health)]
    private sealed class HealthClash : Service<None, None>
    {
        public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);
        protected override ValueTask<Result<None>> Run(Call<None> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [Fact]
    public async Task A_door_and_a_system_service_have_no_permission_and_a_door_service_refuses_a_call_that_did_not_pass_its_door()
    {
        Assert.Equal(Area.Door, ServiceInfo.Door(Op.Read).Area);
        Assert.Equal(Area.System, ServiceInfo.System(Op.Write).Area);
        Assert.Throws<ArgumentException>(() => new ServiceInfo(Op.Read, "a.read", Area.Door));
        Assert.Throws<ArgumentException>(() => new ServiceInfo(Op.Read, "a.read", Area.System));
        var source = Npgsql.NpgsqlDataSource.Create("Host=192.0.2.1;Database=none;Username=none;Password=none;Timeout=1");
        var sessions = new NoSessions();
        await using var scope = new RequestScope(new Base.Data.DataSources(source, source), sessions, sessions, new Permissions(new Dictionary<string, string[]>()));
        var ct = TestContext.Current.CancellationToken;
        // called from a page's scope (no door check passed), a door service is unauthorized; after the host's check it runs without a caller
        Assert.Equal(ErrorKind.Unauthorized, (await scope.Run(new DoorPing(), default, ct)).Error!.Kind);
        scope.MarkDoorPassed();
        Assert.Equal("pong", (await scope.Run(new DoorPing(), default, ct)).Value);
        // a system service runs from inside, with no session
        Assert.True((await scope.Run(new SystemJob(), default, ct)).Ok);
    }

    private sealed class NoSessions : ICallerReader, ISessionGate
    {
        public ValueTask<CallerRead> ReadAsync(Base.Data.SqlScope sql, string sessionToken, bool renew, CancellationToken ct) => ValueTask.FromResult(new CallerRead(null, null));
        public ValueTask<bool> HoldsAsync(Base.Data.SqlTx tx, Caller caller, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask RecordPressAsync(Base.Data.SqlTx? tx, Caller caller, string? ip, CancellationToken ct) => ValueTask.CompletedTask;
    }
}
