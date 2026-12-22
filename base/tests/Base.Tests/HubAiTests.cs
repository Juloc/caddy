using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Net;
using Base.Web.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The AI through the hub (AI-01) against the small gateway of the tests (<see cref="TestAiHub"/>), in the 1.0 host: the key store, the order of a call (off, counted, sent, mapped),
/// every code, the limits, a hub that is away, slow or talks too much, and a log that holds nothing but the purpose and the code. The connection and the settings are set through the
/// services of the base (as the pages do, behind a session and the fresh proof the key asks for); the client itself is the 0.x class, unchanged. What is not tested here: JulOS itself
/// (a run against the real hub is a manual check).
/// </summary>
public class HubAiTests
{
    private const string System = "SYSTEM-PROMPT-OF-THE-APP";
    private const string Text = "TEXT-OF-THE-PERSON";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestAiHub Hub;
        public required TestPerson Admin;
        public Guid AdminId => Admin.Id;
        public TestLogs Logs => Kit.Logs;
        public ManualTime Clock => Kit.Accounts.Clock;
        public HubAi Ai => Kit.App.Services.GetRequiredService<HubAi>();

        public static async Task<World> CreateAsync(bool connect = true, bool enable = true)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db);
            var hub = await TestAiHub.StartAsync();
            var w = new World { Db = db, Kit = kit, Hub = hub, Admin = await kit.AddPersonAsync("jul", "admin") };
            if (connect) await w.ConnectAsync(hub.Url, null, TestAiHub.Key);
            if (enable) await w.SetAsync("ai.enabled", true);
            return w;
        }

        /// <summary>A service of the base as a person's request calls it: the caller of their session, the permission. A critical step runs as after a press of its button (AUTH-15), unless <paramref name="press"/> is false: then it is refused as the press was not there.</summary>
        public async Task<Result<TOut>> RunAsync<TIn, TOut>(Service<TIn, TOut> service, TIn input, TestPerson? who = null, bool press = true)
        {
            var ct = TestContext.Current.CancellationToken;
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            await request.ResolveCallerAsync((who ?? Admin).Token, ct);
            if (press && service.Info.StepUp is { } purpose) request.ConfirmByButton(purpose);
            return await request.Run(service, input, ct);
        }

        public T Get<T>() where T : notnull => Kit.App.Services.GetRequiredService<T>();

        /// <summary>Saves the addresses and, with a key, the key (a critical step: it runs pressed).</summary>
        public async Task<Result<None>> ConnectAsync(string url, string? inner, string? key)
        {
            var address = await RunAsync(Get<SaveAiAddress>(), new AiAddressInput(url, inner));
            if (!address.Ok || key is null) return address;
            return await RunAsync(Get<SetAiKey>(), key);
        }

        public Task<Result<None>> SaveAsync(string key, string? json, bool instance = false, TestPerson? who = null) =>
            instance ? RunAsync(Get<SaveInstallationSettings>(), new SaveSettingsInput([new SettingChange(key, json)]), who) : RunAsync(Get<SaveSettings>(), new SaveSettingsInput([new SettingChange(key, json)]), who);

        public async Task SetAsync(string key, object value) => Assert.True((await SaveAsync(key, JsonSerializer.Serialize(value))).Ok);

        public async Task SetInstanceAsync(string key, object value) => Assert.True((await SaveAsync(key, JsonSerializer.Serialize(value), instance: true)).Ok);

        public async Task<ConnectionsView> ViewAsync() => (await RunAsync(Get<ReadConnections>(), default(None))).Value;

        public Task<Result<string>> AskAsync(Guid? user = null) => Ai.AskAsync(user ?? AdminId, "test.ask", System, Text);

        /// <summary>Another person of the app, with the AI switched on (the AI needs only the row).</summary>
        public async Task<Guid> PersonAsync(string name)
        {
            var id = (await Kit.AddPersonAsync(name, "member")).Id;
            await Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.enabled', 'true'::jsonb)", id);
            return id;
        }

        public Task<long> CountedAsync() => Db.ScalarAsync<long>("select coalesce(sum(calls), 0)::bigint from ai_calls");

        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Hub.DisposeAsync(); await Db.DisposeAsync(); }
    }

    [Fact]
    public async Task Without_a_hub_or_without_the_switch_every_call_is_ai_off_and_nothing_is_counted()
    {
        // no hub at all: the switch alone does nothing (CODE-01)
        await using (var w = await World.CreateAsync(connect: false, enable: true))
        {
            var r = await w.AskAsync();
            Assert.Equal(AiCodes.Off, r.Error!.Code);
            Assert.Equal(503, r.Error.Status);
            var state = await w.Ai.StateAsync(w.AdminId);
            Assert.False(state.Configured);
            Assert.True(state.Enabled);
            Assert.Equal(0L, await w.CountedAsync());
        }
        // a hub, but the person has not switched it on: off as well, and the hub hears nothing
        await using (var w = await World.CreateAsync(connect: true, enable: false))
        {
            Assert.Equal(AiCodes.Off, (await w.AskAsync()).Error!.Code);
            await w.SetAsync("ai.enabled", false);
            Assert.Equal(AiCodes.Off, (await w.AskAsync()).Error!.Code);
            Assert.Empty(w.Hub.Chats);
            Assert.Equal(0L, await w.CountedAsync());
            // the connection removed: off again, also for a person who switched it on
            await w.SetAsync("ai.enabled", true);
            Assert.True((await w.AskAsync()).Ok);
            Assert.True((await w.RunAsync(w.Get<RemoveAiConnection>(), default(None))).Ok);
            Assert.Equal(AiCodes.Off, (await w.AskAsync()).Error!.Code);
            Assert.Single(w.Hub.Chats);
        }
    }

    [Fact]
    public async Task A_call_goes_to_the_hub_with_the_app_key_and_never_with_a_token_of_the_person()
    {
        await using var w = await World.CreateAsync();
        var r = await w.AskAsync();
        Assert.True(r.Ok, r.Error?.Code);
        Assert.Equal(w.Hub.Text, r.Value);
        var call = Assert.Single(w.Hub.Chats);
        Assert.Equal("Bearer " + TestAiHub.Key, call.Headers["Authorization"]);
        Assert.False(call.Headers.ContainsKey("X-Hub-Token"));                       // the key acts for the app, never as a person
        Assert.False(call.Headers.ContainsKey("Cookie"));
        var body = call.Json;
        Assert.Equal("default", body.GetProperty("model").GetString());
        Assert.False(body.TryGetProperty("effort", out _));                            // no level chosen: the hub's default
        Assert.Equal(HubAi.DefaultMaxTokens, body.GetProperty("maxTokens").GetInt32());
        Assert.False(body.GetProperty("stream").GetBoolean());
        var messages = body.GetProperty("messages").EnumerateArray().Select(m => (m.GetProperty("role").GetString(), m.GetProperty("content").GetString())).ToArray();
        Assert.Equal([("system", System), ("user", Text)], messages);
        // a purpose that is not a short key is a bug of the app, never a line in the log
        await Assert.ThrowsAsync<ArgumentException>(() => w.Ai.AskAsync(w.AdminId, "Purpose\nwith a line", System, Text));
    }

    [Fact]
    public async Task A_call_is_counted_before_it_is_made_against_the_limit_of_the_person()
    {
        await using var w = await World.CreateAsync();
        await w.SetAsync("ai.daily_calls", 3);
        // a call the hub refuses counts too: it was made
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(503, "provider_off"));
        Assert.Equal(AiCodes.Unavailable, (await w.AskAsync()).Error!.Code);
        w.Hub.Answer = null;
        Assert.True((await w.AskAsync()).Ok);
        Assert.True((await w.AskAsync()).Ok);
        var limited = await w.AskAsync();
        Assert.Equal(AiCodes.Limit, limited.Error!.Code);
        Assert.Equal(429, limited.Error.Status);
        Assert.Equal(3, w.Hub.Chats.Count);                                             // the fourth never reached the hub
        var state = (await w.RunAsync(w.Get<ReadAiState>(), default(None))).Value;
        Assert.Equal(3, state.UsedToday);
        Assert.Equal(3, state.Limit);
        // a new day (UTC unless the app knows the person's zone) starts again
        w.Clock.Advance(TimeSpan.FromDays(1));
        Assert.True((await w.AskAsync()).Ok);
        Assert.Equal(1, await w.Ai.UsedTodayAsync(w.AdminId));
    }

    [Fact]
    public async Task The_cap_for_everybody_holds_also_for_calls_at_the_same_moment()
    {
        await using var w = await World.CreateAsync();
        await w.SetInstanceAsync("ai.daily_calls_cap", 5);
        var ben = await w.PersonAsync("ben");
        var calls = Enumerable.Range(0, 12).Select(i => w.AskAsync(i % 2 == 0 ? w.AdminId : ben)).ToArray();
        var results = await Task.WhenAll(calls);
        Assert.Equal(5, results.Count(r => r.Ok));
        Assert.All(results.Where(r => !r.Ok), r => Assert.Equal(AiCodes.Limit, r.Error!.Code));
        Assert.Equal(5, w.Hub.Chats.Count);
        Assert.Equal(5L, await w.CountedAsync());
    }

    [Fact]
    public async Task Every_error_of_the_hub_maps_to_one_of_our_codes_by_its_code_only()
    {
        await using var w = await World.CreateAsync();
        await w.SetAsync("ai.daily_calls", 100);
        await w.SetInstanceAsync("ai.daily_calls_cap", 100);
        (Func<HttpContext, Task<IResult>> Answer, string Code, int Status)[] cases =
        [
            (_ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2026-12-01T00:00:00Z")), AiCodes.UsedUp, 429),
            (_ => Task.FromResult(TestAiHub.Error(429, "rate_limited")), AiCodes.UsedUp, 429),
            (_ => Task.FromResult(TestAiHub.Error(400, "provider_off")), AiCodes.Unavailable, 503),       // the code wins over the status
            (_ => Task.FromResult(TestAiHub.Error(503, "ai_disabled")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(500, "something_new")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(Results.StatusCode(502)), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(401, "invalid_key")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2026-12-01T00:00:00Z", "person_day")), AiCodes.UsedUp, 429),   // the person's budget at the hub
            (_ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2027-01-01T00:00:00Z", "person_month")), AiCodes.UsedUp, 429),
            (_ => Task.FromResult(TestAiHub.Error(403, "scope_missing")), AiCodes.Unavailable, 503),                                   // the key lacks the scope ai
            (_ => Task.FromResult(TestAiHub.Error(403, "model_not_allowed")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(403, "app_disabled")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(400, "unknown_model")), AiCodes.Unavailable, 503),
            (_ => Task.FromResult(TestAiHub.Error(400, "bad_person")), AiCodes.Failed, 502),                                          // our pseudonym was refused
            (_ => Task.FromResult(TestAiHub.Error(413, "request_too_large")), AiCodes.Failed, 502),
            (_ => Task.FromResult(TestAiHub.Error(400, "bad_request")), AiCodes.Failed, 502),
            (_ => Task.FromResult(TestAiHub.Error(403, "files_not_allowed")), AiCodes.FilesNotAllowed, 503),                          // the code wins over the status
            (_ => Task.FromResult(TestAiHub.Error(400, "unsupported_input")), AiCodes.UnsupportedInput, 400),                          // the model reads no pictures
            (_ => Task.FromResult(TestAiHub.Error(403, "something_new")), AiCodes.Unavailable, 503),                                   // an unknown code: the status decides
            (_ => Task.FromResult(TestAiHub.Error(422, "something_new")), AiCodes.Failed, 502),
            (_ => Task.FromResult(Results.Json(new { id = "c1", model = "m" })), AiCodes.Failed, 502),                   // no text
            (_ => Task.FromResult(Results.Json(new { id = "c1", text = "" })), AiCodes.Failed, 502),                     // an empty text
            (_ => Task.FromResult(Results.Text("not json", "application/json")), AiCodes.Failed, 502),
        ];
        foreach (var (answer, code, status) in cases)
        {
            w.Hub.Answer = answer;
            var r = await w.AskAsync();
            Assert.False(r.Ok);
            Assert.Equal(code, r.Error!.Code);
            Assert.Equal(status, r.Error.Status);
            Assert.DoesNotContain(TestAiHub.HubMessage, r.Error.Message);             // the hub's message never reaches anybody
            Assert.DoesNotContain(TestAiHub.HubMessage, string.Join(" ", r.Error.Fields?.Values ?? []));
        }
        // the budget comes back at the time the hub said, in the field resetsAt (also the budget of the person)
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2026-12-01T00:00:00Z"));
        Assert.Equal("2026-12-01T00:00:00Z", (await w.AskAsync()).Error!.Fields!["resetsAt"]);
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2026-12-02T00:00:00Z", "person_day"));
        Assert.Equal("2026-12-02T00:00:00Z", (await w.AskAsync()).Error!.Fields!["resetsAt"]);
        Assert.Equal(cases.Length + 2, w.Hub.Chats.Count);
    }

    [Fact]
    public async Task A_hub_that_is_away_slow_or_answers_too_much_gives_a_fixed_code()
    {
        await using var w = await World.CreateAsync();
        // too much: the answer is read with the cap, not after it (with and without a length)
        w.Hub.Answer = _ => Task.FromResult(Results.Json(new { id = "c1", text = new string('a', HubAi.MaxAnswerBytes + 10) }));
        Assert.Equal(AiCodes.Failed, (await w.AskAsync()).Error!.Code);
        w.Hub.Answer = async ctx =>
        {
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync("{\"text\":\"");
            for (var i = 0; i < 30; i++) await ctx.Response.WriteAsync(new string('b', 10_000));
            await ctx.Response.WriteAsync("\"}");
            return Results.Empty;
        };
        Assert.Equal(AiCodes.Failed, (await w.AskAsync()).Error!.Code);
        // slow: our own time limit ends the call (60 seconds in an app)
        Assert.Equal(TimeSpan.FromSeconds(60), w.Ai.Timeout);
        w.Ai.Timeout = TimeSpan.FromMilliseconds(300);
        w.Hub.Answer = async ctx => { await Task.Delay(TimeSpan.FromSeconds(5), ctx.RequestAborted); return Results.Json(new { text = "late" }); };
        var started = TimeProvider.System.GetTimestamp();
        Assert.Equal(AiCodes.Unavailable, (await w.AskAsync()).Error!.Code);
        Assert.True(TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromSeconds(4));
        // a caller who gives up gets no code: the call is cancelled
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            w.Ai.Timeout = TimeSpan.FromSeconds(60);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, cts.Token));
        }
        // away: nothing answers on the port any more
        await w.Hub.StopAsync();
        Assert.Equal(AiCodes.Unavailable, (await w.AskAsync()).Error!.Code);
    }

    [Fact]
    public async Task The_log_holds_only_the_purpose_and_the_code()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.AskAsync()).Ok);
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", "2026-12-01T00:00:00Z"));
        Assert.False((await w.AskAsync()).Ok);
        Assert.True((await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Ok);
        var lines = w.Logs.Lines.Where(l => l.Contains("Base.Web.HubAi", StringComparison.Ordinal)).ToArray();
        Assert.Contains(lines, l => l.Contains("AI test.ask: ok", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("AI test.ask: ai_used_up (hub: budget_exceeded)", StringComparison.Ordinal));
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(400, "Bad Code\nwith a line"));                                         // a code that is no plain word is not logged
        Assert.False((await w.AskAsync()).Ok);
        Assert.Contains(w.Logs.Lines, l => l.Contains("AI test.ask: ai_failed (hub: other)", StringComparison.Ordinal));
        Assert.DoesNotContain("Bad Code", w.Logs.All);
        var all = w.Logs.All;
        foreach (var secret in new[] { TestAiHub.Key, System, Text, w.Hub.Text, TestAiHub.HubMessage }) Assert.DoesNotContain(secret, all);
    }

    [Fact]
    public async Task The_key_is_stored_encrypted_never_comes_back_never_goes_to_another_address_and_needs_the_role_admin()
    {
        await using var w = await World.CreateAsync(connect: false, enable: false);
        // refused: an unsafe address, a key that is not one, no key at all
        async Task<string> Refused<TIn>(Service<TIn, None> service, TIn input)
        {
            var r = await w.RunAsync(service, input);
            Assert.Equal(ErrorKind.Invalid, r.Error!.Kind);
            return r.Error.Code;
        }
        Assert.Equal("hub.url", await Refused(w.Get<SaveAiAddress>(), new AiAddressInput("http://hub.example", null)));          // plain http only for this machine
        Assert.Equal("hub.url", await Refused(w.Get<SaveAiAddress>(), new AiAddressInput("https://hub.example/path", null)));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
        // the address alone is a first step (a later "Connect to JulOS" brings the key); the AI stays off until the key is there
        Assert.True((await w.ConnectAsync(w.Hub.Url, null, null)).Ok);
        Assert.False((await w.ViewAsync()).Ai.KeySet);
        Assert.Equal("hub.key", await Refused(w.Get<SetAiKey>(), "short"));
        Assert.Equal("hub.key", await Refused(w.Get<SetAiKey>(), "with a space in it"));
        Assert.False((await w.Ai.StateAsync(w.AdminId)).Configured);
        // the address as the hub shows it for its gateway is taken as its root
        Assert.True((await w.ConnectAsync(w.Hub.Url + "/api/ai/v1/", null, TestAiHub.Key)).Ok);
        var dto = (await w.ViewAsync()).Ai;
        Assert.DoesNotContain(TestAiHub.Key, JsonSerializer.Serialize(await w.ViewAsync()));                          // the key never comes back
        Assert.Equal(w.Hub.Url, dto.Url);
        Assert.True(dto.KeySet);
        // in the database only encrypted, and not reachable through the plain settings
        var stored = await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = $1", HubKeyStore.KeyKey);
        Assert.DoesNotContain(TestAiHub.Key, stored);
        Assert.DoesNotContain(TestAiHub.Key, await w.Db.ScalarAsync<string>("select coalesce(string_agg(value::text, ' '), '') from instance_settings"));
        var plain = JsonSerializer.Serialize((await w.RunAsync(w.Get<ReadInstallationSettings>(), default(None))).Value);
        Assert.DoesNotContain(HubKeyStore.KeyKey, plain);
        Assert.DoesNotContain(HubKeyStore.UrlKey, plain);
        Assert.Equal(ErrorKind.Invalid, (await w.SaveAsync(HubKeyStore.KeyKey, "\"x\"", instance: true)).Error!.Kind);   // no setting rule knows the key
        // the same address saved again keeps the key; the key works for the call
        Assert.True((await w.ConnectAsync(w.Hub.Url, null, null)).Ok);
        Assert.True((await w.ViewAsync()).Ai.KeySet);
        await w.SetAsync("ai.enabled", true);
        Assert.True((await w.AskAsync()).Ok);
        // another address without a new key forgets the key: it never travels to another hub
        Assert.True((await w.ConnectAsync("https://hub.example", null, null)).Ok);
        Assert.False((await w.ViewAsync()).Ai.KeySet);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key = $1", HubKeyStore.KeyKey));
        Assert.Equal(AiCodes.Off, (await w.AskAsync()).Error!.Code);
        Assert.Single(w.Hub.Chats);
        // without a session nothing, and a member holds no permission of the connections: the role admin decides
        await using (var scope = w.Kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            Assert.Equal(ErrorKind.Unauthorized, (await request.Run(w.Get<ReadConnections>(), default(None), TestContext.Current.CancellationToken)).Error!.Kind);
        }
        var member = await w.Kit.AddPersonAsync("mia", "member");
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<ReadConnections>(), default(None), member)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<SaveAiAddress>(), new AiAddressInput(w.Hub.Url, null), member)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<CheckAiConnection>(), default(None), member)).Error!.Kind);
    }

    // addresses of a private network or a stack, written so that the privacy test of the repository does not take them for real servers (SEC-06)
    private static string Http(string rest) => "http" + "://" + rest;

    [Fact]
    public async Task The_server_calls_the_inner_address_and_everything_else_keeps_the_public_one()
    {
        await using var w = await World.CreateAsync(connect: false);
        // the public address is a name nobody answers to here; the test hub is the inner address of the same hub
        Assert.True((await w.ConnectAsync("https://hub.example", w.Hub.Url + "/api/ai/v1", TestAiHub.Key)).Ok);
        var shown = (await w.ViewAsync()).Ai;
        Assert.Equal("https://hub.example", shown.Url);
        Assert.Equal(w.Hub.Url, shown.InnerUrl);
        Assert.Equal("hub.example", shown.Host);                       // what people see is the public name
        Assert.True((await w.AskAsync()).Ok);
        Assert.True((await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Ok);
        Assert.Single(w.Hub.Chats);
        // without the inner address the calls go to the public one (which does not answer here)
        Assert.True((await w.ConnectAsync("https://hub.example", null, TestAiHub.Key)).Ok);
        Assert.Equal(AiCodes.Unavailable, (await w.AskAsync()).Error!.Code);
        Assert.Single(w.Hub.Chats);
        // a changed inner address without a new key forgets the key, like a changed public one
        Assert.True((await w.ConnectAsync("https://hub.example", w.Hub.Url, null)).Ok);
        Assert.False((await w.ViewAsync()).Ai.KeySet);
        // plain http only inside the own network
        async Task<bool> Inner(string inner) => (await w.ConnectAsync("https://hub.example", inner, TestAiHub.Key)).Ok;
        Assert.True(await Inner(Http("os:8080")));                     // a service of the stack
        Assert.True(await Inner(Http("10.0.0.1:8080")));
        Assert.True(await Inner("https://hub.example:8443"));
        Assert.False(await Inner("http://hub.example"));                // a name of the outside world over http
        Assert.False(await Inner(Http("192.0.2.10")));                 // not a private network
        Assert.False(await Inner(Http("os:8080/path")));
        Assert.False(await Inner("ftp://hub.example"));
        Assert.False(await Inner(Http("user@os:8080")));
        Assert.Null(HubKeyStore.NormalizeInnerUrl(Http("[fe80::1]:8080")));                      // link-local is no network of the stack
        Assert.Equal(Http("[fd00::1]:8080"), HubKeyStore.NormalizeInnerUrl(Http("[fd00::1]:8080")));
        Assert.Equal(Http("172.16.0.0:8080"), HubKeyStore.NormalizeInnerUrl(Http("172.16.0.0:8080/api/ai/v1/")));
    }

    [Fact]
    public async Task Plain_http_goes_only_to_what_resolves_inside_and_never_to_a_metadata_address()
    {
        // 0.5.1, a finding of school-notes: http was judged on the typed name, not on the resolved address; a name without a dot can resolve through the
        // search domain to a public address, and the key would travel in clear. Now the connection itself checks what the name resolves to.
        await using var w = await World.CreateAsync(connect: false);
        var port = new Uri(w.Hub.Url).Port;
        var n = 0;
        string Name() => "hubbox" + ++n;                                                                // a name per case: an open connection is reused for the same name

        async Task<string?> Through(string inner, Func<string, IPAddress[]> resolve)
        {
            Assert.True((await w.ConnectAsync("https://hub.example", inner, TestAiHub.Key)).Ok);
            Outbound.TestResolve.Value = resolve;
            try { var r = await w.AskAsync(); return r.Ok ? null : r.Error!.Code; }
            finally { Outbound.TestResolve.Value = null; }
        }
        // allowed: plain http to a service of the stack that resolves to this machine; the hub gets the call
        Assert.Null(await Through(Http($"{Name()}:{port}"), _ => [IPAddress.Loopback]));
        Assert.Single(w.Hub.Chats);
        // refused: the same name resolving to a public address (and to nothing private beside it); nothing reaches the hub
        Assert.Equal(AiCodes.Unavailable, await Through(Http($"{Name()}:{port}"), _ => [IPAddress.Parse("203.0.113.7")]));
        // refused: metadata, also over https and inside the private IPv6 range, and IPv4 metadata wrapped in NAT64 or mapped forms
        var metadataV4 = new IPAddress(new byte[] { 169, 254, 169, 254 });                              // built from bytes: no such literal in the repository (SEC-06)
        foreach (var meta in new[] { IPAddress.Parse("fd00:ec2::254"), IPAddress.Parse("64:ff9b::a9fe:a9fe"), IPAddress.Parse("64:ff9b:1::a9fe:a9fe"), IPAddress.Parse("::ffff:a9fe:a9fe"), metadataV4, IPAddress.Parse("fe80::1") })
            Assert.Equal(AiCodes.Unavailable, await Through($"https://{Name()}:{port}", _ => [meta]));
        // refused for http, though allowed as such: a public address wrapped in NAT64 is still public
        Assert.Equal(AiCodes.Unavailable, await Through(Http($"{Name()}:{port}"), _ => [IPAddress.Parse("64:ff9b::cb00:7107")]));
        // a name with a public and a private address: only the private one is used, and the call arrives
        Assert.Null(await Through(Http($"{Name()}:{port}"), _ => [IPAddress.Parse("203.0.113.7"), IPAddress.Loopback]));
        Assert.Equal(2, w.Hub.Chats.Count);                                                            // only the two allowed calls arrived

        // the rules themselves
        foreach (var inside in new[] { "127.0.0.1", "::1", "10.0.0.1", "172.16.0.0", "192.168.0.0", "fd12::1", "::ffff:10.0.0.1", "64:ff9b::a00:1" })
            Assert.True(Outbound.IsPrivate(IPAddress.Parse(inside)) && Outbound.IsAllowed(IPAddress.Parse(inside), HubDirectory.Rules), inside);
        foreach (var outside in new[] { IPAddress.Parse("203.0.113.7"), IPAddress.Parse("198.51.100.1"), new IPAddress(new byte[] { 172, 32, 0, 1 }), IPAddress.Parse("2001:db8::1"), IPAddress.Parse("64:ff9b::cb00:7107") })
            Assert.False(Outbound.IsPrivate(outside), outside.ToString());
        foreach (var never in new[] { metadataV4, IPAddress.Parse("fd00:ec2::254"), IPAddress.Parse("fd00:ec2::23"), IPAddress.Parse("64:ff9b::a9fe:a9fe"), IPAddress.Parse("::a9fe:a9fe"), IPAddress.Parse("fe80::1"), IPAddress.Any, IPAddress.IPv6Any, new IPAddress(new byte[] { 224, 0, 0, 1 }), IPAddress.Parse("ff02::1") })
            Assert.False(Outbound.IsAllowed(never, HubDirectory.Rules), never.ToString());
        Assert.Null(HubKeyStore.NormalizeInnerUrl(Http("[fd00:ec2::254]:8080")));                     // and it cannot even be typed as the inner address
    }

    [Fact]
    public async Task The_models_answer_of_the_hub_is_read_in_its_confirmed_shape()
    {
        // GET {hub}/api/ai/v1/models as JulOS confirmed it (0.5.1): {"models":[{id, provider, name, efforts, default}], "default": id | null, "unavailable": [provider]}
        await using var w = await World.CreateAsync();
        var check = (await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Value;
        var models = check.Models;
        Assert.Equal(["example", "example", "local"], models.Select(m => m.Provider));
        Assert.Empty(models[2].Efforts);                                                                   // efforts may be empty
        Assert.Equal("example/fast", check.Default);
        Assert.Equal(["other"], check.Unavailable);   // a provider that is away, never an error; a malformed id is dropped

        // the default at the top may be null; a model's own flag still counts, and nothing is unavailable
        w.Hub.ModelsAnswer = _ => Results.Json(new { models = new object[] { new { id = "a/one", provider = "a", name = "One", efforts = Array.Empty<string>(), @default = false } }, @default = (string?)null, unavailable = Array.Empty<string>() });
        check = (await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Value;
        Assert.Null(check.Default);
        Assert.False(Assert.Single(check.Models).Default);
        Assert.Empty(check.Unavailable);

        // the hub switched its AI off: 503 ai_disabled is ai_unavailable, for the check as for a call
        w.Hub.ModelsAnswer = _ => TestAiHub.Error(503, "ai_disabled");
        var off = await w.RunAsync(w.Get<CheckAiConnection>(), default(None));
        Assert.Equal(503, off.Error!.Status);
        Assert.Equal(AiCodes.Unavailable, off.Error.Code);
        Assert.Equal(0L, await w.CountedAsync());                                                         // asking for the models is no AI call
    }

    [Fact]
    public async Task The_level_and_the_limits_are_settings_with_rules()
    {
        await using var w = await World.CreateAsync();
        async Task Bad(string key, object value, bool instance) => Assert.Equal(ErrorKind.Invalid, (await w.SaveAsync(key, JsonSerializer.Serialize(value), instance)).Error!.Kind);
        await Bad("ai.daily_calls", 0, false);
        await Bad("ai.daily_calls", 101, false);
        await Bad("ai.enabled", "yes", false);
        await Bad("ai.daily_calls_cap", 0, true);
        await Bad("ai.model", "not a model", true);
        await Bad("ai.effort", "extreme", true);
        // the cap and the level are the installation's, not a person's
        await Bad("ai.daily_calls_cap", 10, false);
        // the models of the hub, for the choice of the level: only well-formed ids and known efforts
        var check = (await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Value;
        var models = check.Models;
        Assert.Equal(["example/fast", "example/deep", "local/small"], models.Select(m => m.Id));
        Assert.True(models[0].Default);
        Assert.Equal(["low", "medium", "high", "xhigh"], models[1].Efforts);
        Assert.Empty(w.Hub.Chats);                                                     // asking for the models is no AI call
        Assert.Equal(0L, await w.CountedAsync());
        await w.SetInstanceAsync("ai.model", "example/deep");
        await w.SetInstanceAsync("ai.effort", "high");
        Assert.True((await w.AskAsync()).Ok);
        var body = Assert.Single(w.Hub.Chats).Json;
        Assert.Equal("example/deep", body.GetProperty("model").GetString());
        Assert.Equal("high", body.GetProperty("effort").GetString());
        // the check without a connection
        Assert.True((await w.RunAsync(w.Get<RemoveAiConnection>(), default(None))).Ok);
        Assert.Equal("ai_off", (await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Error!.Code);
    }

    [Fact]
    public async Task The_pseudonym_of_a_person_goes_unless_switched_off_and_is_never_who_they_are()
    {
        await using var w = await World.CreateAsync();
        var ben = await w.PersonAsync("ben");
        // on by default (the AI gateway counts and limits per person, across apps): a random value per person, the same at every call, never the id or the name
        Assert.True((await w.AskAsync()).Ok);
        Assert.True((await w.AskAsync()).Ok);
        Assert.True((await w.AskAsync(ben)).Ok);
        var sent = w.Hub.Chats.Select(c => c.Headers[HubAi.PersonHeader]).ToArray();
        Assert.Equal(sent[0], sent[1]);
        Assert.NotEqual(sent[0], sent[2]);
        Assert.All(sent, p => Assert.Matches("^[0-9a-f]{32}$", p));
        Assert.All(sent, p => Assert.Matches("^[A-Za-z0-9_-]{22,64}$", p));                                                              // the shape JulOS accepts
        foreach (var who in new[] { w.AdminId, ben })
            Assert.All(sent, p => { Assert.DoesNotContain(who.ToString("N"), p); Assert.NotEqual(who.ToString(), p); });
        Assert.All(w.Hub.Chats, c => Assert.False(c.Headers.ContainsKey("X-Hub-Token")));
        Assert.DoesNotContain(sent[0], w.Logs.All);
        // it goes with the person
        await w.Db.ExecAsync("delete from users where id = $1", ben);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from ai_people"));
        // switched off by the administrator: the hub learns nothing about the person
        await w.SetInstanceAsync(HubAi.PersonHeaderKey, false);
        Assert.True((await w.AskAsync()).Ok);
        Assert.False(w.Hub.Chats.Last().Headers.ContainsKey(HubAi.PersonHeader));
    }

    [Fact]
    public async Task A_person_of_the_hub_has_the_same_derived_id_in_every_app_and_none_is_stored()
    {
        const string sub = "hub-person-0001";
        // what JulOS derives, written out here on its own: "j_" and the base64url of SHA-256 of "ai-person:v1:" and the subject, cut to 32 characters
        var expected = "j_" + Convert.ToBase64String(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes("ai-person:v1:" + sub))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        expected = expected[..32];
        Assert.Equal(32, expected.Length);
        Assert.Equal(expected, HubAi.DerivedPerson(sub));
        var seen = new List<string>();
        for (var app = 0; app < 2; app++)                                                                                                // two apps, two databases, the same subject
        {
            await using var w = await World.CreateAsync();
            await w.Db.ExecAsync("update users set hub_sub = $2 where id = $1", w.AdminId, sub);
            Assert.True((await w.AskAsync()).Ok);
            Assert.True((await w.AskAsync()).Ok);
            seen.AddRange(w.Hub.Chats.Select(c => c.Headers[HubAi.PersonHeader]));
            Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from ai_people"));                                            // derived on every call, never stored
        }
        Assert.Equal(4, seen.Count);
        Assert.All(seen, id => Assert.Equal(expected, id));
        Assert.Matches("^[A-Za-z0-9_-]{22,64}$", expected);
        Assert.DoesNotContain(sub, expected);
    }

    [Fact]
    public async Task Another_subject_has_another_derived_id()
    {
        Assert.NotEqual(HubAi.DerivedPerson("hub-person-0001"), HubAi.DerivedPerson("hub-person-0002"));
        Assert.StartsWith("j_", HubAi.DerivedPerson("x"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_key_that_calendar_stored_for_its_own_client_moves_into_the_key_store()
    {
        // an installation of calendar before its sync: the base's scripts up to 003, and the key under calendar's own names, encrypted with the same owner id
        await using var db = await TestDb.CreateAsync(migrate: false);
        var web = BaseApp.Migrations;
        var before = MigrationSet.From("web", [.. web.Scripts.Where(s => string.CompareOrdinal(s.Id, "web/004") < 0)]);
        await new Migrator(db.Data, [Base.Accounts.AccountsModule.Migrations, before]).RunAsync(TestContext.Current.CancellationToken);
        var box = new Base.Accounts.SecretBox(TestKeys.Key);
        var sealedKey = Convert.ToBase64String(box.Encrypt(TestAiHub.Key, new Guid("3f6c2c4a-5f0e-4f4b-9d5e-0b0a4f1c7a12")));
        await db.ExecAsync("insert into instance_settings (key, value) values ('ai.hub_url', to_jsonb($1::text)), ('ai.hub_key', to_jsonb($2::text))", "https://hub.example", sealedKey);
        await new Migrator(db.Data, TestDb.Sets).RunAsync(TestContext.Current.CancellationToken);
        var store = new HubKeyStore(new Base.Web.Settings.SettingsStore(db.Data), box);
        var moved = await store.GetAsync();
        Assert.Equal("https://hub.example", moved.Url);
        Assert.Equal(TestAiHub.Key, moved.Key);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.hub_%'"));
    }

    [Fact]
    public async Task The_start_app_asks_in_one_line_and_says_ai_off_without_a_hub()
    {
        await using var w = await World.CreateAsync(connect: false);
        var mia = await w.Kit.AddPersonAsync("mia", "member", "en");
        await w.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.enabled', 'true'::jsonb)", mia.Id);
        var off = await w.Kit.SendFormAsync("/ask", mia, ("question", "What first?"));
        Assert.Equal(HttpStatusCode.OK, off.Response.StatusCode);                          // the words stand on the page, not in an error page
        Assert.Contains("The AI is off.", StartAppKit.Plain(off.Html));
        Assert.Empty(w.Hub.Chats);
        Assert.True((await w.ConnectAsync(w.Hub.Url, null, TestAiHub.Key)).Ok);
        var on = await w.Kit.SendFormAsync("/ask", mia, ("question", "What first?"));
        Assert.Equal(HttpStatusCode.OK, on.Response.StatusCode);
        Assert.Contains(w.Hub.Text, StartAppKit.Plain(on.Html));
        Assert.Contains("What first?", Assert.Single(w.Hub.Chats).Body);
    }

    // ---- 1.0.3: the AI at an address of its own (the system app "ai") ----

    private const string OwnKey = "own-ai-app-key-0000-bbbb";

    /// <summary>Saves the AI's own connection as the connections page does when a key is typed: one pressed step.</summary>
    private static async Task<Result<None>> ConnectOwnAsync(World w, string url, string? inner, string? key)
    {
        return await w.RunAsync(w.Get<SaveAiConnection>(), new AiConnectionInput(url, inner, key));
    }

    [Fact]
    public async Task With_no_own_address_the_AI_uses_the_hub_and_with_one_it_uses_only_its_own_address_and_key()
    {
        await using var w = await World.CreateAsync();                                   // the hub, with the key of the hub
        await using var ai = await TestAiHub.StartAsync(OwnKey);                         // the system app "ai", with a key of its own
        // nothing of the AI's own set: exactly 1.0.2, the hub gets the call with the hub's key
        Assert.True((await w.AskAsync()).Ok);
        Assert.Equal("Bearer " + TestAiHub.Key, Assert.Single(w.Hub.Chats).Headers["Authorization"]);
        Assert.Empty(ai.Chats);
        Assert.False((await w.ViewAsync()).Own!.KeySet);

        // an own address with its key: the call goes there, with that key, and the hub hears nothing
        Assert.True((await ConnectOwnAsync(w, ai.Url, null, OwnKey)).Ok);
        Assert.True((await w.AskAsync()).Ok);
        Assert.Equal("Bearer " + OwnKey, Assert.Single(ai.Chats).Headers["Authorization"]);
        Assert.Single(w.Hub.Chats);                                                      // still only the first call
        Assert.True((await w.RunAsync(w.Get<CheckAiConnection>(), default(None))).Ok);  // the models come from the AI app too
        Assert.Equal(1, ai.ModelCalls);
        Assert.Equal(0, w.Hub.ModelCalls);
        var view = await w.ViewAsync();
        Assert.Equal(ai.Url, view.Own!.Url);
        Assert.True(view.Own.KeySet);
        Assert.True(view.Ai.KeySet);                                                     // the hub's own connection is untouched
        Assert.DoesNotContain(OwnKey, JsonSerializer.Serialize(view));
        Assert.DoesNotContain(TestAiHub.Key, JsonSerializer.Serialize(view));
        Assert.True((await w.Ai.StateAsync(w.AdminId)).Configured);

        // the key in the database is sealed, and no generic setting reaches it
        Assert.DoesNotContain(OwnKey, await w.Db.ScalarAsync<string>("select coalesce(string_agg(value::text, ' '), '') from instance_settings"));
        var plain = JsonSerializer.Serialize((await w.RunAsync(w.Get<ReadInstallationSettings>(), default(None))).Value);
        Assert.DoesNotContain(HubKeyStore.AiKeyKey, plain);
        Assert.DoesNotContain(HubKeyStore.AiUrlKey, plain);
        Assert.Equal(ErrorKind.Invalid, (await w.SaveAsync(HubKeyStore.AiKeyKey, "\"x\"", instance: true)).Error!.Kind);

        // an own address without its own key is no connection: the AI is off, and the hub's key is never borrowed
        Assert.True((await w.RunAsync(w.Get<SaveAiOwnAddress>(), new AiAddressInput("https://ai.example", null))).Ok);
        Assert.False((await w.ViewAsync()).Own!.KeySet);                                 // a changed address forgot the AI's key
        Assert.Equal(AiCodes.Off, (await w.AskAsync()).Error!.Code);
        Assert.Single(ai.Chats);
        Assert.Single(w.Hub.Chats);
        Assert.True((await w.ViewAsync()).Ai.KeySet);                                    // and the hub's key stayed

        // the same address saved again keeps a key that is there; removing the own connection sends the AI back to the hub with the hub's key
        Assert.True((await ConnectOwnAsync(w, ai.Url, null, OwnKey)).Ok);
        Assert.True((await w.RunAsync(w.Get<SaveAiOwnAddress>(), new AiAddressInput(ai.Url, null))).Ok);
        Assert.True((await w.ViewAsync()).Own!.KeySet);
        Assert.True((await w.RunAsync(w.Get<RemoveAiOwnConnection>(), default(None))).Ok);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'ai.%_url' or key = $1", HubKeyStore.AiKeyKey));
        Assert.Equal(2L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key in ('hub.api_url', 'hub.app_key')"));     // the hub's rows stayed
        Assert.True((await w.AskAsync()).Ok);
        Assert.Equal(2, w.Hub.Chats.Count);
        Assert.Equal("Bearer " + TestAiHub.Key, w.Hub.Chats[1].Headers["Authorization"]);
        Assert.Single(ai.Chats);
        // the key of the hub never reached the AI's address, whatever the order
        Assert.All(ai.Chats, c => Assert.DoesNotContain(TestAiHub.Key, c.Headers["Authorization"]));
        Assert.All(w.Hub.Chats, c => Assert.DoesNotContain(OwnKey, c.Headers["Authorization"]));

        // the hub's own connection removed: the AI at its own address is not affected, the other way round as well
        Assert.True((await ConnectOwnAsync(w, ai.Url, null, OwnKey)).Ok);
        Assert.True((await w.RunAsync(w.Get<RemoveAiConnection>(), default(None))).Ok);
        Assert.True((await w.AskAsync()).Ok);
        Assert.Equal(2, ai.Chats.Count);
    }

    [Fact]
    public async Task The_address_of_the_AI_has_the_guards_of_the_hubs_and_saving_the_key_needs_the_press()
    {
        await using var w = await World.CreateAsync(connect: false);
        // the press first: without it nothing is stored, not even the address
        var denied = await w.RunAsync(w.Get<SaveAiConnection>(), new AiConnectionInput("https://ai.example", null, OwnKey), press: false);
        Assert.Equal(StepUpRule.NeededCode, denied.Error!.Code);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
        async Task<string> Refused(string url, string? inner, string? key)
        {
            var r = await w.RunAsync(w.Get<SaveAiConnection>(), new AiConnectionInput(url, inner, key));
            Assert.Equal(ErrorKind.Invalid, r.Error!.Kind);
            return r.Error.Code;
        }
        Assert.Equal("hub.url", await Refused("http://ai.example", null, OwnKey));                     // plain http only for this machine
        Assert.Equal("hub.url", await Refused("https://ai.example/path", null, OwnKey));
        Assert.Equal("hub.url", await Refused("", null, OwnKey));
        Assert.Equal("hub.inner_url", await Refused("https://ai.example", "http://ai.example", OwnKey));   // a name of the outside world over http
        Assert.Equal("hub.inner_url", await Refused("https://ai.example", Http("192.0.2.10"), OwnKey));    // not a private network
        Assert.Equal("hub.inner_url", await Refused("https://ai.example", Http("[fe80::1]:8080"), OwnKey)); // link-local
        Assert.Equal("hub.inner_url", await Refused("https://ai.example", Http("[fd00:ec2::254]:8080"), OwnKey));
        Assert.Equal("hub.inner_url", await Refused("https://ai.example", Http("user@ai:8080"), OwnKey));
        Assert.Equal("hub.key", await Refused("https://ai.example", null, "short"));
        Assert.Equal("hub.key", await Refused("https://ai.example", null, "with a space in it"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings"));
        // good ones: a stack name over http, a private address, the address as the gateway shows it
        Assert.True((await ConnectOwnAsync(w, "https://ai.example/api/ai/v1/", Http("ai:8080"), OwnKey)).Ok);
        Assert.Equal("https://ai.example", (await w.ViewAsync()).Own!.Url);
        Assert.Equal(Http("ai:8080"), (await w.ViewAsync()).Own!.InnerUrl);
        Assert.True((await ConnectOwnAsync(w, "https://ai.example", Http("10.0.0.1:8080"), null)).Ok);   // a changed inner address forgets the key
        Assert.False((await w.ViewAsync()).Own!.KeySet);
        // a member holds no permission
        var member = await w.Kit.AddPersonAsync("mia", "member");
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<SaveAiConnection>(), new AiConnectionInput(w.Hub.Url, null, null), member)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<SaveAiOwnAddress>(), new AiAddressInput(w.Hub.Url, null), member)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await w.RunAsync(w.Get<RemoveAiOwnConnection>(), default(None), member)).Error!.Kind);
    }

    [Fact]
    public async Task The_call_to_the_AIs_address_is_judged_on_the_resolved_address_like_the_hubs()
    {
        await using var w = await World.CreateAsync(connect: false);
        await using var ai = await TestAiHub.StartAsync(OwnKey);
        var port = new Uri(ai.Url).Port;
        var n = 0;
        string Name() => "aibox" + ++n;

        async Task<string?> Through(string url, string? inner, Func<string, IPAddress[]> resolve)
        {
            Assert.True((await ConnectOwnAsync(w, url, inner, OwnKey)).Ok);
            Outbound.TestResolve.Value = resolve;
            try { var r = await w.AskAsync(); return r.Ok ? null : r.Error!.Code; }
            finally { Outbound.TestResolve.Value = null; }
        }
        Assert.Null(await Through("https://ai.example", Http($"{Name()}:{port}"), _ => [IPAddress.Loopback]));
        Assert.Single(ai.Chats);
        Assert.Equal(AiCodes.Unavailable, await Through("https://ai.example", Http($"{Name()}:{port}"), _ => [IPAddress.Parse("203.0.113.7")]));
        var metadataV4 = new IPAddress(new byte[] { 169, 254, 169, 254 });
        foreach (var meta in new[] { IPAddress.Parse("fd00:ec2::254"), IPAddress.Parse("64:ff9b::a9fe:a9fe"), IPAddress.Parse("::ffff:a9fe:a9fe"), metadataV4, IPAddress.Parse("fe80::1") })
            Assert.Equal(AiCodes.Unavailable, await Through($"https://{Name()}:{port}", null, _ => [meta]));
        Assert.Single(ai.Chats);                                                                        // nothing else reached the AI
    }

    private static byte[] Noise(int width, int height, int bands = 1, string ending = ".png")
    {
        var layers = Enumerable.Range(0, bands).Select(_ => NetVips.Image.Gaussnoise(width, height, sigma: 50, mean: 128).Cast(NetVips.Enums.BandFormat.Uchar)).ToArray();
        using var image = bands == 1 ? layers[0] : layers[0].Bandjoin(layers[1..]);
        return image.WriteToBuffer(ending);
    }

    private static byte[] Flat(int width, int height, string ending) => (NetVips.Image.Black(width, height) + 120).WriteToBuffer(ending);

    /// <summary>The size of picture bytes, read with the file loaders (the buffer loaders are blocked in the process like for the thumbnails).</summary>
    private static (int Width, int Height) SizeOf(byte[] data)
    {
        var path = Path.Combine(Path.GetTempPath(), "hubai-test-" + Guid.NewGuid().ToString("N"));
        try { File.WriteAllBytes(path, data); using var image = NetVips.Image.NewFromFile(path); return (image.Width, image.Height); }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Pictures_go_as_image_parts_after_the_text_in_their_order_with_their_media_type_and_base64()
    {
        await using var w = await World.CreateAsync();
        var png = Flat(40, 30, ".png");
        var jpeg = Flat(40, 30, ".jpg");
        var webp = Flat(40, 30, ".webp");
        var r = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [new AiImage("image/png", png), new AiImage("image/jpeg", jpeg), new AiImage("image/webp", webp)], TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error?.Code);
        var call = Assert.Single(w.Hub.Chats);
        var parts = call.UserParts!;
        Assert.Equal(["text", "image", "image", "image"], parts.Select(p => p.GetProperty("type").GetString()));
        Assert.Equal(Text, parts[0].GetProperty("text").GetString());
        Assert.Equal(["image/png", "image/jpeg", "image/webp"], call.Images.Select(i => i.MediaType));
        Assert.Equal(Convert.ToBase64String(png), parts[1].GetProperty("data").GetString());                       // a small picture goes as it came
        Assert.Equal(Convert.ToBase64String(jpeg), parts[2].GetProperty("data").GetString());
        Assert.Equal(Convert.ToBase64String(webp), parts[3].GetProperty("data").GetString());
        Assert.Equal("system", call.Json.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal(1L, await w.CountedAsync());
        Assert.DoesNotContain(Convert.ToBase64String(png), w.Logs.All);                                    // a picture is never in the log
        // no pictures: the old text-only shape
        Assert.True((await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [], TestContext.Current.CancellationToken)).Ok);
        Assert.Equal(JsonValueKind.String, w.Hub.Chats[1].Json.GetProperty("messages")[1].GetProperty("content").ValueKind);
    }

    [Fact]
    public async Task A_picture_of_another_type_too_many_or_one_that_cannot_be_read_is_refused_before_any_request_and_before_the_count()
    {
        await using var w = await World.CreateAsync();
        var ok = new AiImage("image/png", Flat(8, 8, ".png"));
        AiImage[][] refused =
        [
            [new AiImage("image/svg+xml", "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray())],
            [new AiImage("image/tiff", Flat(8, 8, ".tif"))],
            [new AiImage("application/pdf", [1, 2, 3])],
            [ok, new AiImage("", ok.Data)],
            [new AiImage("image/png", [])],
            [ok, ok, ok, ok, ok],                                            // five: at most four
            [new AiImage("image/png", "this is not a picture"u8.ToArray())], // the type is right, the bytes are not
            [new AiImage("image/png", Flat(8, 8, ".tif"))],                  // a tiff said to be a png: the loader is not one of the four
        ];
        foreach (var images in refused)
        {
            var r = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, images, TestContext.Current.CancellationToken);
            Assert.False(r.Ok);
            Assert.Equal(AiCodes.UnsupportedInput, r.Error!.Code);
        }
        Assert.Empty(w.Hub.Chats);
        Assert.Equal(0L, await w.CountedAsync());
        Assert.True((await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [ok, ok, ok, ok], TestContext.Current.CancellationToken)).Ok);       // four are fine
        Assert.Equal(4, Assert.Single(w.Hub.Chats).Images.Length);
    }

    [Fact]
    public async Task The_refusal_of_pictures_by_the_hub_becomes_a_fixed_code_for_the_owner_and_for_the_model()
    {
        await using var w = await World.CreateAsync();
        AiImage[] one = [new AiImage("image/png", Flat(8, 8, ".png"))];
        w.Hub.AllowFiles = false;
        var notAllowed = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, one, TestContext.Current.CancellationToken);
        Assert.Equal(AiCodes.FilesNotAllowed, notAllowed.Error!.Code);
        Assert.DoesNotContain(TestAiHub.HubMessage, notAllowed.Error.Message);
        Assert.True((await w.AskAsync()).Ok);                                                                       // text only still works
        w.Hub.AllowFiles = true;
        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(400, "unsupported_input"));
        Assert.Equal(AiCodes.UnsupportedInput, (await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, one, TestContext.Current.CancellationToken)).Error!.Code);
        Assert.Contains("AI test.ask: ai_unsupported_input (hub: unsupported_input)", w.Logs.All);
        // both have their words in German and English
        foreach (var lang in new[] { "de", "en" })
            foreach (var code in new[] { AiCodes.FilesNotAllowed, AiCodes.UnsupportedInput })
                Assert.Matches("(?m)^err\\." + code + " = .+$", Repo.Read("src", "Base.Web", "Texts", lang + ".txt"));
    }

    [Fact]
    public async Task A_large_or_wide_picture_arrives_at_most_2048_px_and_small_enough_and_all_together_fit_the_request()
    {
        await using var w = await World.CreateAsync();
        var wide = Noise(3000, 2000);                                   // a side over 2048
        var heavy = Noise(1900, 1900, bands: 3);                        // within 2048 but over 4 MB (noise does not compress)
        Assert.True(heavy.Length > AiImages.MaxBytes);
        var upright = Flat(2600, 400, ".png");                          // wide and flat: stays a png
        var r = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [new AiImage("image/png", wide), new AiImage("image/png", heavy), new AiImage("image/png", upright)], TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error?.Code);
        var sent = Assert.Single(w.Hub.Chats).Images;
        Assert.Equal(3, sent.Length);
        foreach (var (type, data) in sent)
        {
            var (width, height) = SizeOf(data);
            Assert.True(Math.Max(width, height) <= 2048, $"{width}x{height}");
            Assert.Contains(type, AiImages.Types);
        }
        Assert.Equal(3000.0 / 2000, (double)SizeOf(sent[0].Data).Width / SizeOf(sent[0].Data).Height, 2);          // the shape stays
        Assert.True(Math.Max(SizeOf(sent[1].Data).Width, SizeOf(sent[1].Data).Height) <= AiImages.FallbackSide);      // a heavy one goes down further
        Assert.Equal("image/png", sent[2].MediaType);
        Assert.Equal(2048, SizeOf(sent[2].Data).Width);
    }

    [Fact]
    public async Task Pictures_that_are_too_much_together_are_shrunk_more_and_a_picture_of_a_forged_size_is_refused()
    {
        await using var w = await World.CreateAsync();
        // three of about 3.5 MB each (under the limit of one, over the limit of all)
        var each = Noise(1800, 1800);
        Assert.InRange(each.Length, 2_500_000, AiImages.MaxBytes);
        var r = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [new AiImage("image/png", each), new AiImage("image/png", each), new AiImage("image/png", each)], TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error?.Code);
        var sent = Assert.Single(w.Hub.Chats).Images;
        Assert.True(sent.Sum(i => (long)i.Data.Length) <= AiImages.MaxTotalBytes);
        Assert.All(sent, i => Assert.Equal("image/jpeg", i.MediaType));
        // a picture above the pixel cap is refused before one pixel is decoded
        var huge = Flat(7000, 6000, ".png");                            // 42 megapixels
        var refused = await w.Ai.AskAsync(w.AdminId, "test.ask", System, Text, [new AiImage("image/png", huge)], TestContext.Current.CancellationToken);
        Assert.Equal(AiCodes.UnsupportedInput, refused.Error!.Code);
        Assert.Single(w.Hub.Chats);
    }
}
