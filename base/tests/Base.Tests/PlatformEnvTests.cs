using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Base.Tests;

/// <summary>
/// What a hosting platform sets by environment variables (decision 782, CONTRACT-05): the origins that may frame the pages (<c>MAT_FRAME_ANCESTORS</c>), the copy of every hub message to the platform (<c>MATOS_NOTIFY_URL</c>, <c>MATOS_NOTIFY_TOKEN</c>) and the AI at the platform's
/// address (<c>MATAI_URL</c>, <c>MATAI_KEY</c>, <c>MATAI_MODEL</c>). Security and contract: what is allowed to frame, that a failing platform never breaks the app, that the platform's key and the hub's never swap, and that with no variable everything is as it was.
/// </summary>
public class PlatformEnvTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- a small server of the platform: it takes messages and answers chat calls, and keeps every call ----

    private sealed class Sink : IAsyncDisposable
    {
        public sealed record Call(string Path, string Authorization, string Body);

        private WebApplication _app = null!;
        public string Url { get; private set; } = "";
        public List<Call> Calls { get; } = [];
        public int Status { get; set; } = 200;
        public string Answer { get; set; } = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"AN-ANSWER-OF-THE-PLATFORM\"}}]}";

        public static async Task<Sink> StartAsync()
        {
            var sink = new Sink();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            sink._app = builder.Build();
            sink._app.MapPost("/{**path}", async (HttpContext ctx) =>
            {
                using var reader = new StreamReader(ctx.Request.Body);
                var text = await reader.ReadToEndAsync();
                lock (sink.Calls) sink.Calls.Add(new Call(ctx.Request.Path, ctx.Request.Headers.Authorization.ToString(), text));
                ctx.Response.StatusCode = sink.Status;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(sink.Status == 200 ? sink.Answer : "{\"error\":\"PLATFORM-TEXT-NEVER-SHOWN\"}");
            });
            await sink._app.StartAsync();
            sink.Url = sink._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
            return sink;
        }

        public async ValueTask DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); }
    }

    private static Action<WebApplicationBuilder> Env(params (string Name, string Value)[] values) => b => { foreach (var (name, value) in values) b.Configuration[name] = value; };

    // ---- MAT_FRAME_ANCESTORS ----

    private static readonly string[] Pages = ["/", "/sign-in", "/offline.html", "/no-such-page", "/api/health"];

    [Fact]
    public async Task Frame_ancestors_follow_MAT_FRAME_ANCESTORS_on_every_page_and_drop_what_is_no_origin()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, configure: Env((PlatformEnv.FrameAncestorsVar, "https://platform.example  https://other.example:8443\thttps://platform.example javascript:alert(1) https://*.evil.example https://a.example/path http://b.example;script-src https" + "://user@c.example * http://localhost:3000 http://127.0.0.1:8080 http://localhost.example http://127.0.0.1.example https://localhost:3000")));
        var admin = await kit.AddPersonAsync("root", "admin");
        foreach (var url in Pages)
        {
            var r = await kit.Client.SendAsync(kit.Get(url, admin.Token), Ct);
            var csp = r.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("frame-ancestors 'self' https://platform.example https://other.example:8443 http://localhost:3000 http://127.0.0.1:8080 https://localhost:3000;", csp);       // the good ones, once each, in order; the rest is gone
            Assert.DoesNotContain("evil", csp);
            Assert.DoesNotContain("javascript", csp);
            Assert.DoesNotContain("script-src https", csp);
            Assert.False(r.Headers.Contains("X-Frame-Options"), url);
        }
        // the rest of the policy is untouched
        var page = (await kit.Client.SendAsync(kit.Get("/", admin.Token), Ct)).Headers.GetValues("Content-Security-Policy").Single();
        Assert.Equal(SecurityHeaders.CspFramedBy("'self' https://platform.example https://other.example:8443 http://localhost:3000 http://127.0.0.1:8080 https://localhost:3000"), page);
    }

    [Fact]
    public async Task Pages_that_are_never_framed_stay_denied_whatever_the_platform_says_and_an_app_that_forbids_framing_stays_closed()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using (var kit = await StartAppKit.StartAsync(db, options: o => o with { Connect = new ConnectOptions { Scopes = [new("demo.read", "connect.scope.demo")] } }, configure: Env((PlatformEnv.FrameAncestorsVar, "https://platform.example"))))
        {
            var admin = await kit.AddPersonAsync("root", "admin");
            Assert.Contains("frame-ancestors 'self' https://platform.example;", (await kit.Client.SendAsync(kit.Get("/", admin.Token), Ct)).Headers.GetValues("Content-Security-Policy").Single());
            // the consent page of connect: a button that hands out a key, never in a frame (SEC-01), in the page, in the bounce and in the post
            var challenge = ConnectRules.S256(new string('v', 43));
            var url = "/connect?app=Calendar&return=" + Uri.EscapeDataString("https://cal.example/back") + "&want=demo.read&state=state-of-the-asking-app-0001&code_challenge=" + challenge + "&code_challenge_method=S256";
            var consent = await kit.Client.SendAsync(kit.Get(url, admin.Token), Ct);
            Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
            void NotFramed(HttpResponseMessage r)
            {
                var csp = r.Headers.GetValues("Content-Security-Policy").Single();
                Assert.Contains("frame-ancestors 'none'", csp);
                Assert.DoesNotContain("platform.example", csp);
                Assert.Equal("DENY", r.Headers.GetValues("X-Frame-Options").Single());
            }
            NotFramed(consent);
            var bounce = kit.Get(url);
            bounce.Headers.Add("Sec-Fetch-Site", "cross-site");
            NotFramed(await kit.Client.SendAsync(bounce, Ct));
        }
        await using var closed = await StartAppKit.StartAsync(db, options: o => o with { Embeddable = false }, configure: Env((PlatformEnv.FrameAncestorsVar, "https://platform.example")));
        var none = await closed.Client.GetAsync("/sign-in", Ct);
        Assert.Contains("frame-ancestors 'none'", none.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", none.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task Without_the_variable_nobody_frames_and_an_unusable_value_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        foreach (var given in new string?[] { null, "", "   ", "javascript:alert(1)", "https://*.example" })
        {
            await using var kit = await StartAppKit.StartAsync(db, configure: given is null ? null : Env((PlatformEnv.FrameAncestorsVar, given)));
            foreach (var url in Pages)
            {
                var r = await kit.Client.GetAsync(url, Ct);
                Assert.Equal(SecurityHeaders.Csp, r.Headers.GetValues("Content-Security-Policy").Single());
                Assert.Equal("DENY", r.Headers.GetValues("X-Frame-Options").Single());
            }
        }
    }

    [Fact]
    public void The_platform_origins_join_the_hub_and_the_widget_rule_without_a_second_self()
    {
        var ctx = new DefaultHttpContext();
        ctx.Items[SecurityHeaders.PlatformFrameKey] = "https://platform.example";
        SecurityHeaders.Apply(ctx, "https://hub.example");
        Assert.Contains("frame-ancestors 'self' https://platform.example https://hub.example;", ctx.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.False(ctx.Response.Headers.ContainsKey("X-Frame-Options"));
        var widget = new DefaultHttpContext();
        widget.Items[SecurityHeaders.PlatformFrameKey] = "https://platform.example";
        widget.Items[SecurityHeaders.WidgetPageKey] = true;
        SecurityHeaders.Apply(widget);
        Assert.Contains("frame-ancestors 'self' https://platform.example;", widget.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.DoesNotContain("'self' 'self'", widget.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.Equal("https://platform.example", SecurityHeaders.FrameOrigin("http" + "s://PLATFORM.example/"));
        Assert.Equal("http://localhost:8080", SecurityHeaders.FrameOrigin("http://localhost:8080"));               // http only for this machine
        Assert.Equal("http://127.0.0.1", SecurityHeaders.FrameOrigin("http://127.0.0.1"));
        Assert.Null(SecurityHeaders.FrameOrigin("http://b.example:8080"));
        Assert.Null(SecurityHeaders.FrameOrigin("http://localhost.example"));
        Assert.Null(SecurityHeaders.ConnectOrigin("http://localhost:8080"));                  // the connect list stays https only
    }

    // ---- MATOS_NOTIFY_URL and MATOS_NOTIFY_TOKEN ----

    private const string Token = "notify-token-0000-bbbb-test-only";

    private static PlatformNotifier NotifierOf(StartAppKit kit)
    {
        var notifier = kit.App.Services.GetServices<IHostedService>().OfType<PlatformNotifier>().Single();
        notifier.Paused = true;                          // the loop stays out of the way: a test posts by hand, at the moment it chooses
        notifier.SettleTime = TimeSpan.Zero;
        return notifier;
    }

    private static async Task QueueAsync(StartAppKit kit, HubMessage message)
    {
        await using var tx = await SqlTx.BeginAsync(kit.App.Services.GetRequiredService<DataSources>().Write, Ct);
        await kit.App.Services.GetRequiredService<HubMessages>().QueueAsync(tx, message, Ct);
        await tx.CommitAsync(Ct);
    }

    [Fact]
    public void A_message_becomes_the_body_of_the_platform_with_its_limits_a_severity_and_an_audience()
    {
        static JsonElement Body(HubMessage m) => JsonDocument.Parse(PlatformNotifier.BodyOf(m)).RootElement.Clone();
        var crash = Body(new HubMessage("event.crash", "Web is down", "Stopped at 03:12", HubAudience.OfRole("admin"), "/stacks/web", "dedupe-1"));
        Assert.Equal(["audience", "key", "link", "severity", "text", "title"], crash.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Web is down", crash.GetProperty("title").GetString());
        Assert.Equal("Stopped at 03:12", crash.GetProperty("text").GetString());
        Assert.Equal("error", crash.GetProperty("severity").GetString());
        Assert.Equal("admins", crash.GetProperty("audience").GetString());
        Assert.Equal("/stacks/web", crash.GetProperty("link").GetString());
        Assert.Equal("dedupe-1", crash.GetProperty("key").GetString());
        var person = Body(new HubMessage("job.done", "Done", "Fine", HubAudience.OfPerson("person-17")));
        Assert.Equal("success", person.GetProperty("severity").GetString());
        Assert.Equal("person", person.GetProperty("audience").GetString());
        Assert.Equal("person-17", person.GetProperty("to").GetString());
        Assert.False(person.TryGetProperty("link", out _));
        Assert.Equal("everyone", Body(new HubMessage("info.note", "N", "T", HubAudience.OfRole("member"))).GetProperty("audience").GetString());
        Assert.Equal("info", Body(new HubMessage("info.note", "N", "T", HubAudience.OfRole("member"))).GetProperty("severity").GetString());
        Assert.Equal("warning", Body(new HubMessage("quota.warn", "N", "T", HubAudience.OfRole("admin"))).GetProperty("severity").GetString());
        // the limits of the platform are wider than the hub's (200 and 2000), so nothing of a valid message is cut
        Assert.True(HubMessage.MaxTitle <= PlatformNotifier.MaxTitle && HubMessage.MaxBody <= PlatformNotifier.MaxText);
    }

    [Fact]
    public async Task Every_hub_message_is_also_posted_to_the_platform_with_the_bearer_token_and_the_outbox_stays_as_it_is()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var sink = await Sink.StartAsync();
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = true }, configure: Env((PlatformEnv.NotifyUrlVar, sink.Url + "/notify/here"), (PlatformEnv.NotifyTokenVar, Token)));
        var notifier = NotifierOf(kit);
        await notifier.PostNewAsync(Ct);                                                    // the first look only notes where the outbox ends
        await QueueAsync(kit, new HubMessage("event.crash", "Web is down", "Stopped", HubAudience.OfRole("admin"), "/stacks/web", "d-1"));
        Assert.Equal(1, await notifier.PostNewAsync(Ct));
        var call = Assert.Single(sink.Calls);
        Assert.Equal("/notify/here", call.Path);
        Assert.Equal("Bearer " + Token, call.Authorization);
        var body = JsonDocument.Parse(call.Body).RootElement;
        Assert.Equal("Web is down", body.GetProperty("title").GetString());
        Assert.Equal("admins", body.GetProperty("audience").GetString());
        Assert.Equal(0, await notifier.PostNewAsync(Ct));                                   // never twice
        Assert.Single(sink.Calls);
        // the message of the hub is untouched: still waiting for the hub (no hub is linked here)
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from hub_messages where state = 'waiting' and attempts = 0"));
        Assert.DoesNotContain(Token, kit.Logs.All);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    [InlineData(403)]
    [InlineData(302)]
    public async Task A_platform_that_refuses_or_fails_never_breaks_the_message_or_the_app_and_is_told_once(int status)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var sink = await Sink.StartAsync();
        sink.Status = status;
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = true }, configure: Env((PlatformEnv.NotifyUrlVar, sink.Url + "/n"), (PlatformEnv.NotifyTokenVar, Token)));
        var notifier = NotifierOf(kit);
        await notifier.PostNewAsync(Ct);
        await QueueAsync(kit, new HubMessage("event.crash", "T-ONE", "B-ONE", HubAudience.OfRole("admin")));
        await QueueAsync(kit, new HubMessage("event.crash", "T-TWO", "B-TWO", HubAudience.OfRole("admin")));
        Assert.Equal(0, await notifier.PostNewAsync(Ct));                                    // no exception, nothing accepted
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from hub_messages where state = 'waiting'"));       // the outbox for the hub is exactly as it was
        Assert.Equal(1, kit.Logs.Lines.Count(l => l.Contains("did not take a message", StringComparison.Ordinal)));      // told once, for two failures
        Assert.DoesNotContain("T-ONE", kit.Logs.All);
        Assert.DoesNotContain("PLATFORM-TEXT-NEVER-SHOWN", kit.Logs.All);
        Assert.DoesNotContain(Token, kit.Logs.All);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync("/api/health", Ct)).StatusCode);
        // the platform answers again: the recovery is told once and the next message goes
        sink.Status = 200;
        await QueueAsync(kit, new HubMessage("event.crash", "T-THREE", "B-THREE", HubAudience.OfRole("admin")));
        Assert.Equal(1, await notifier.PostNewAsync(Ct));
        Assert.Equal(1, kit.Logs.Lines.Count(l => l.Contains("takes messages again", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_platform_that_is_away_never_breaks_the_message_and_one_that_is_not_set_up_runs_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using (var kit = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = true }, configure: Env((PlatformEnv.NotifyUrlVar, "http://127.0.0.1:1/n"), (PlatformEnv.NotifyTokenVar, Token))))
        {
            var notifier = NotifierOf(kit);
            await notifier.PostNewAsync(Ct);
            await QueueAsync(kit, new HubMessage("event.crash", "T", "B", HubAudience.OfRole("admin")));
            Assert.Equal(0, await notifier.PostNewAsync(Ct));
            Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from hub_messages where state = 'waiting'"));
        }
        foreach (var partial in new[] { new[] { (PlatformEnv.NotifyUrlVar, "http://127.0.0.1:1/n") }, [(PlatformEnv.NotifyTokenVar, Token)], [(PlatformEnv.NotifyUrlVar, "ftp://example.com/n"), (PlatformEnv.NotifyTokenVar, Token)], [(PlatformEnv.NotifyUrlVar, "not an address"), (PlatformEnv.NotifyTokenVar, Token)] })
        {
            await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = true }, configure: Env(partial));
            Assert.Empty(kit.App.Services.GetServices<IHostedService>().OfType<PlatformNotifier>());           // with only one of the two, or a wrong address, there is no sender at all
        }
        await using var plain = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = true });
        Assert.Empty(plain.App.Services.GetServices<IHostedService>().OfType<PlatformNotifier>());
    }

    // ---- MATAI_URL, MATAI_KEY, MATAI_MODEL ----

    private const string AiKey = "ai-key-of-the-platform-0000-test", AiModel = "model-of-the-platform";

    private static Action<WebApplicationBuilder> AiEnv(Sink sink) => Env((PlatformEnv.AiUrlVar, sink.Url + "/v1"), (PlatformEnv.AiKeyVar, AiKey), (PlatformEnv.AiModelVar, AiModel));

    private static async Task<Guid> AiPersonAsync(StartAppKit kit, TestDb db)
    {
        var person = await kit.AddPersonAsync("ann", "member");
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.enabled', 'true'::jsonb)", person.Id);
        return person.Id;
    }

    [Fact]
    public async Task The_platform_ai_answers_through_chat_completions_with_its_key_and_model_and_counts_like_any_call()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var sink = await Sink.StartAsync();
        await using var kit = await StartAppKit.StartAsync(db, configure: AiEnv(sink));
        var person = await AiPersonAsync(kit, db);
        var ai = kit.App.Services.GetRequiredService<HubAi>();
        var answer = await ai.AskAsync(person, "test.ask", "THE-SYSTEM-PROMPT", "THE-TEXT");
        Assert.True(answer.Ok);
        Assert.Equal("AN-ANSWER-OF-THE-PLATFORM", answer.Value);
        var call = Assert.Single(sink.Calls);
        Assert.Equal("/v1/chat/completions", call.Path);
        Assert.Equal("Bearer " + AiKey, call.Authorization);
        var body = JsonDocument.Parse(call.Body).RootElement;
        Assert.Equal(AiModel, body.GetProperty("model").GetString());
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(["system", "user"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("THE-TEXT", messages[1].GetProperty("content").GetString());
        Assert.False(body.GetProperty("stream").GetBoolean());
        Assert.Equal(1, await db.ScalarAsync<int>("select calls from ai_calls where user_id = $1", person));       // counted
        Assert.DoesNotContain(AiKey, kit.Logs.All);
        Assert.DoesNotContain("THE-TEXT", kit.Logs.All);
        Assert.DoesNotContain("AN-ANSWER-OF-THE-PLATFORM", kit.Logs.All);
        // the cards know it is there; the models are the one the platform named
        Assert.True((await ai.StateAsync(person, Ct)).Configured);
        var models = await ai.ModelsAsync(Ct);
        Assert.Equal([AiModel], models.Value.Models.Select(m => m.Id));
        Assert.Single(sink.Calls);                                                              // asking for the models made no call
    }

    [Theory]
    [InlineData(429, AiCodes.UsedUp)]
    [InlineData(500, AiCodes.Unavailable)]
    [InlineData(401, AiCodes.Unavailable)]
    [InlineData(400, AiCodes.Failed)]
    public async Task A_refusal_of_the_platform_ai_becomes_one_of_the_fixed_codes_and_its_text_is_never_shown(int status, string code)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var sink = await Sink.StartAsync();
        sink.Status = status;
        await using var kit = await StartAppKit.StartAsync(db, configure: AiEnv(sink));
        var person = await AiPersonAsync(kit, db);
        var answer = await kit.App.Services.GetRequiredService<HubAi>().AskAsync(person, "test.ask", "", "x");
        Assert.False(answer.Ok);
        Assert.Equal(code, answer.Error!.Code);
        Assert.DoesNotContain("PLATFORM-TEXT-NEVER-SHOWN", answer.Error.Message);
        Assert.DoesNotContain("PLATFORM-TEXT-NEVER-SHOWN", kit.Logs.All);
        sink.Status = 200;
        sink.Answer = "{\"choices\":[]}";
        Assert.Equal(AiCodes.Failed, (await kit.App.Services.GetRequiredService<HubAi>().AskAsync(person, "test.ask", "", "x")).Error!.Code);
    }

    [Fact]
    public async Task A_linked_hub_ai_wins_and_the_two_keys_never_cross_and_a_partial_or_missing_setting_leaves_the_ai_hidden()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var sink = await Sink.StartAsync();
        await using (var kit = await StartAppKit.StartAsync(db, configure: AiEnv(sink)))
        {
            var keys = kit.App.Services.GetRequiredService<HubKeyStore>();
            var platform = await keys.GetAiAsync(Ct);
            Assert.True(platform.Complete && platform.Platform);
            Assert.Equal(AiModel, platform.Model);
            // a hub is linked: its AI is used and the platform's key and address are not in it
            await keys.SaveAsync("https://hub.example", null, "the-key-of-the-hub", Ct);
            var hub = await keys.GetAiAsync(Ct);
            Assert.False(hub.Platform);
            Assert.Equal("https://hub.example", hub.Url);
            Assert.Equal("the-key-of-the-hub", hub.Key);
            Assert.DoesNotContain(sink.Url, hub.Url);
            // an AI of its own wins as well
            await keys.SaveAiAsync("https://own-ai.example", null, "the-key-of-the-own-ai", Ct);
            var own = await keys.GetAiAsync(Ct);
            Assert.False(own.Platform);
            Assert.True(own.Own);
            Assert.Equal("the-key-of-the-own-ai", own.Key);
        }
        foreach (var partial in new[] { new[] { (PlatformEnv.AiUrlVar, sink.Url + "/v1") }, [(PlatformEnv.AiUrlVar, sink.Url + "/v1"), (PlatformEnv.AiKeyVar, AiKey)], [(PlatformEnv.AiKeyVar, AiKey), (PlatformEnv.AiModelVar, AiModel)], [(PlatformEnv.AiUrlVar, "javascript:x"), (PlatformEnv.AiKeyVar, AiKey), (PlatformEnv.AiModelVar, AiModel)] })
        {
            await using var fresh = await TestDb.CreateAsync(migrate: false);
            await using var kit = await StartAppKit.StartAsync(fresh, configure: Env(partial));
            var person = await AiPersonAsync(kit, fresh);
            Assert.False((await kit.App.Services.GetRequiredService<HubKeyStore>().GetAiAsync(Ct)).Complete);
            Assert.False((await kit.App.Services.GetRequiredService<HubAi>().StateAsync(person, Ct)).Configured);
            Assert.Equal(AiCodes.Off, (await kit.App.Services.GetRequiredService<HubAi>().AskAsync(person, "test.ask", "", "x")).Error!.Code);
        }
        Assert.Empty(sink.Calls);
    }

    // ---- with no variable at all ----

    [Fact]
    public async Task Without_any_variable_the_answers_are_as_they_were()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var env = kit.App.Services.GetRequiredService<PlatformEnv>();
        Assert.False(env.HasApiKey || env.NotifyOn || env.AiOn);
        Assert.Empty(env.FrameAncestors);
        Assert.Empty(env.Problems);
        Assert.Empty(kit.App.Services.GetServices<IHostedService>().OfType<PlatformNotifier>());
        var admin = await kit.AddPersonAsync("root", "admin");
        Assert.Equal(SecurityHeaders.Csp, (await kit.Client.SendAsync(kit.Get("/", admin.Token), Ct)).Headers.GetValues("Content-Security-Policy").Single());
        var keys = kit.App.Services.GetRequiredService<HubKeyStore>();
        Assert.False((await keys.GetAiAsync(Ct)).Complete);                                    // the AI stays hidden
        var about = await kit.Client.GetAsync("/api/about", Ct);
        Assert.Equal("public, max-age=300", about.Headers.CacheControl!.ToString());
        Assert.Equal(["accentHue", "base", "connect", "contract", "description", "embed", "icon", "id", "name", "roles", "start", "version"], JsonDocument.Parse(await about.Content.ReadAsStringAsync(Ct)).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var url in new[] { "/api/state", "/api/connections" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.GetAsync(url, Ct)).StatusCode);
    }
}
