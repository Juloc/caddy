using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Web;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The two doors of the connect of an outside account (decision 367) against a real PostgreSQL and the start app: not there without a provider; the connect needs the own origin, the session, the form's token and the provider's permission and goes to the
/// provider's host only; the state is stored as a hash and the Lax cookie must equal it at the callback; the flow is spent on the first look; the way back is a local path with a fixed word.
/// </summary>
public class OutsideDoorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal const string FlowCookie = "startapp_oflow_google";

    internal static Task<OutsideIdentity?> Who(OutsideAccountRequest r, CancellationToken ct) => Task.FromResult<OutsideIdentity?>(new("label"));

    internal static OutsideProvider Provider(string permission = "session") => OutsideProviders.Google(["https://scope.example/a"], "/settings/google", Who, permission);

    internal sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestPerson Anna, Ben;

        public static async Task<World> CreateAsync(bool provider = true, string permission = "session", bool client = true)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => provider ? o with { Outside = new OutsideOptions([Provider(permission)]) } : o);
            var w = new World { Db = db, Kit = kit, Anna = await kit.AddPersonAsync("anna", "admin"), Ben = await kit.AddPersonAsync("ben", "viewer") };
            if (client) await w.Store.SetClientAsync("google", "client-id.example", "client-secret-value", Ct);
            return w;
        }

        public OutsideStore Store => Kit.App.Services.GetRequiredService<OutsideStore>();

        public Task<long> Count(string sql, params object?[] args) => Db.ScalarAsync<long>(sql, args);

        /// <summary>The form of a page, as the browser sends it.</summary>
        public async Task<HttpResponseMessage> PostConnectAsync(TestPerson? who, string? formToken, string origin = "default") =>
            await Kit.Client.SendAsync(Kit.Post("/outside/google/connect", who, formToken, [], origin == "none" ? null : origin), Ct);

        public static Uri GoneOn(HttpResponseMessage r, string html)
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var m = Regex.Match(html, "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");
            Assert.True(m.Success, "the answer does not move on: " + html);
            return new Uri(new Uri("http://localhost"), WebUtility.HtmlDecode(m.Groups[1].Value));
        }

        /// <summary>The whole way to the provider: the connect, and what the provider would send back (the state, a code) with the cookie of this browser.</summary>
        public async Task<(string State, string Cookie, Uri Auth)> BeginAsync(TestPerson who)
        {
            var res = await PostConnectAsync(who, who.FormToken);
            var auth = GoneOn(res, await res.Content.ReadAsStringAsync(Ct));
            var state = System.Web.HttpUtility.ParseQueryString(auth.Query)["state"]!;
            Assert.Equal(state, StartAppKit.SetCookie(res, FlowCookie).Value);
            return (state, state, auth);
        }

        public async Task<(HttpResponseMessage Response, string Html)> CallbackAsync(string query, string? cookie)
        {
            var res = await Kit.Client.SendAsync(Kit.Get("/outside/google/callback?" + query, null, null, cookie is null ? null : FlowCookie + "=" + cookie), Ct);
            return (res, await res.Content.ReadAsStringAsync(Ct));
        }

        public ValueTask DisposeAsync() { var k = Kit.DisposeAsync(); return new ValueTask(Task.WhenAll(k.AsTask(), Db.DisposeAsync().AsTask())); }
    }

    [Fact]
    public async Task Without_a_provider_neither_door_is_there_and_with_one_they_are_exactly_the_list_of_raw_doors()
    {
        await using (var off = await World.CreateAsync(provider: false, client: false))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await off.PostConnectAsync(off.Anna, off.Anna.FormToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.CallbackAsync("state=x&code=y", null)).Response.StatusCode);
            Assert.DoesNotContain(off.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e => e.RoutePattern.RawText!.StartsWith("/outside", StringComparison.Ordinal));
        }
        await using var on = await World.CreateAsync();
        var mapped = on.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/outside", StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => m + " " + e.RoutePattern.RawText)).Order().ToArray();
        Assert.Equal(RawDoors.Outside.Select(d => d.Method + " " + d.Path).Order().ToArray(), mapped);
        // an unknown provider is a 404 at both doors, and the guard does not read a session for it
        Assert.Equal(HttpStatusCode.NotFound, (await on.Kit.Client.SendAsync(on.Kit.Post("/outside/other/connect", on.Anna, on.Anna.FormToken, []), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await on.Kit.Client.GetAsync("/outside/other/callback?state=x", Ct)).StatusCode);
    }

    [Fact]
    public async Task Connect_needs_the_own_origin_a_session_the_forms_token_and_the_providers_permission()
    {
        await using var w = await World.CreateAsync(permission: "items.write");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna, w.Anna.FormToken, origin: "none")).StatusCode);                  // no Origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna, w.Anna.FormToken, origin: "https://evil.example")).StatusCode);   // another origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna, null)).StatusCode);                                               // no token
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna, "not-the-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostConnectAsync(null, w.Anna.FormToken)).StatusCode);                                  // no session
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Ben, w.Ben.FormToken)).StatusCode);                                     // a viewer lacks the permission
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
        Assert.Equal(HttpStatusCode.OK, (await w.PostConnectAsync(w.Anna, w.Anna.FormToken)).StatusCode);
        Assert.Equal(1, await w.Count("select count(*) from outside_flows"));
    }

    [Fact]
    public async Task Connect_goes_to_the_providers_host_with_PKCE_S256_and_a_state_kept_only_as_a_hash_under_a_Lax_cookie()
    {
        await using var w = await World.CreateAsync();
        var res = await w.PostConnectAsync(w.Anna, w.Anna.FormToken);
        var auth = World.GoneOn(res, await res.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("https", "accounts.google.com", "/o/oauth2/v2/auth"), (auth.Scheme, auth.Host, auth.AbsolutePath));
        var q = System.Web.HttpUtility.ParseQueryString(auth.Query);
        Assert.Equal("code", q["response_type"]);
        Assert.Equal("client-id.example", q["client_id"]);
        Assert.Equal("https://scope.example/a", q["scope"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("http://localhost/outside/google/callback", q["redirect_uri"]);
        Assert.Equal(("offline", "consent select_account"), (q["access_type"], q["prompt"]));
        Assert.DoesNotContain("client-secret-value", auth.Query);                              // the secret never goes through the browser
        var state = q["state"]!;
        Assert.True(state.Length >= 40);
        var (cookie, header) = StartAppKit.SetCookie(res, FlowCookie);
        Assert.Equal(state, cookie);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await w.Count("select count(*) from outside_flows where state_hash = $1", OutsideRules.StateHash(state)));
        Assert.Equal(0, await w.Count("select count(*) from outside_flows where state_hash = $1", state));      // never the state itself
        // the challenge is the S256 of a verifier that is stored only sealed: the challenge is not in the row
        Assert.DoesNotContain(q["code_challenge"]!, await w.Db.ScalarAsync<string>("select verifier_sealed from outside_flows"));
        Assert.Equal(OutsideRules.SessionHash(await SessionIdAsync(w, w.Anna)), await w.Db.ScalarAsync<string>("select session_hash from outside_flows"));
    }

    private static async Task<Guid> SessionIdAsync(World w, TestPerson who) => await w.Db.ScalarAsync<Guid>("select id from sessions where user_id = $1", who.Id);

    [Fact]
    public async Task Without_a_stored_client_the_connect_lands_in_the_app_with_a_fixed_word_and_starts_no_flow()
    {
        await using var w = await World.CreateAsync(client: false);
        var res = await w.PostConnectAsync(w.Anna, w.Anna.FormToken);
        Assert.Equal("/settings/google?outside=google&result=noclient", World.GoneOn(res, await res.Content.ReadAsStringAsync(Ct)).PathAndQuery);
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
        Assert.Null(StartAppKit.SetCookie(res, FlowCookie).Value);
    }

    [Fact]
    public async Task A_callback_from_another_browser_spends_the_flow_keeps_no_code_and_cannot_be_replayed()
    {
        await using var w = await World.CreateAsync();
        var (state, cookie, _) = await w.BeginAsync(w.Anna);
        // no cookie, a wrong cookie: the browser that returns is not the one that began
        var (res, html) = await w.CallbackAsync($"code=the-code&state={Uri.EscapeDataString(state)}", null);
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));                          // spent at the first look
        // the right cookie afterwards finds nothing
        (res, html) = await w.CallbackAsync($"code=the-code&state={Uri.EscapeDataString(state)}", cookie);
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
        // a wrong cookie value
        var (state2, _, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code=the-code&state={Uri.EscapeDataString(state2)}", "another-value-than-the-state-0123456789");
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
    }

    [Fact]
    public async Task The_right_browser_stores_the_code_sealed_a_replay_spends_the_flow_and_the_cookie_is_deleted()
    {
        await using var w = await World.CreateAsync();
        var (state, cookie, _) = await w.BeginAsync(w.Anna);
        var (res, html) = await w.CallbackAsync($"code=the-code-0001&state={Uri.EscapeDataString(state)}", cookie);
        Assert.Equal("/settings/google?outside=google&result=ready", World.GoneOn(res, html).PathAndQuery);
        Assert.Equal(1, await w.Count("select count(*) from outside_flows where code_sealed is not null"));
        Assert.DoesNotContain("the-code-0001", await w.Db.ScalarAsync<string>("select code_sealed from outside_flows"));
        Assert.Equal("", StartAppKit.SetCookie(res, FlowCookie).Value);                                // deleted: an empty value
        // the same callback again (a replay, a prefetch) does not change the code and spends the flow
        (res, html) = await w.CallbackAsync($"code=the-code-0002&state={Uri.EscapeDataString(state)}", cookie);
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
    }

    [Fact]
    public async Task A_refusal_at_the_provider_or_a_missing_code_or_a_bad_state_spends_the_flow_and_says_only_a_fixed_word()
    {
        await using var w = await World.CreateAsync();
        var (state, cookie, _) = await w.BeginAsync(w.Anna);
        var (res, html) = await w.CallbackAsync($"error=access_denied&error_description=Anna%20said%20no&state={Uri.EscapeDataString(state)}", cookie);
        var landing = World.GoneOn(res, html);
        Assert.Equal("/settings/google?outside=google&result=denied", landing.PathAndQuery);              // not a word of the provider's
        Assert.DoesNotContain("Anna", html);
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
        var (state2, cookie2, _) = await w.BeginAsync(w.Anna);
        (res, html) = await w.CallbackAsync($"state={Uri.EscapeDataString(state2)}", cookie2);          // no code
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
        (res, html) = await w.CallbackAsync("state=short&code=x", "short");                             // not a state of ours
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
        (res, html) = await w.CallbackAsync($"state={state}&state={state}&code=x", state);              // a field twice
        Assert.Equal("/settings/google?outside=google&result=failed", World.GoneOn(res, html).PathAndQuery);
    }

    [Fact]
    public async Task The_way_back_is_always_a_local_path_whatever_the_request_said()
    {
        await using var w = await World.CreateAsync();
        var (state, cookie, _) = await w.BeginAsync(w.Anna);
        var (res, html) = await w.CallbackAsync($"code=c&state={Uri.EscapeDataString(state)}&next=https://evil.example&return=//evil.example&redirect_uri=https://evil.example", cookie);
        var landing = World.GoneOn(res, html);
        Assert.Equal("localhost", landing.Host);                                                          // GoneOn made it absolute against localhost: it was a path
        Assert.Equal("/settings/google?outside=google&result=ready", landing.PathAndQuery);
        Assert.DoesNotContain("evil", html);
    }
}
