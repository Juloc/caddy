using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The whole connect of an outside account (decision 367) against a real PostgreSQL, the start app and the stand-in provider: the finish under the person's own session, PKCE S256, the granted scope, one account per person and one person per account, the
/// tokens (sealed, refreshed one at a time, a refusal ends the connection), the queue of tokens to revoke, the services, and the guards of the stand-in itself.
/// </summary>
public class OutsideFlowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Scope = "https://scope.example/a";

    /// <summary>The network between the app and the provider: the in-memory server of the app, which a test can take down.</summary>
    private sealed class LateHandler : HttpMessageHandler
    {
        public HttpMessageHandler? Inner;
        public bool Down;
        public TaskCompletionSource? Hold;                    // while set, a call to the provider waits (a provider that answers slowly)
        public TaskCompletionSource? Entered;                 // told when a call is waiting
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down) throw new HttpRequestException("the network is down");
            if (Hold is { } hold) { Entered?.TrySetResult(); await hold.Task; }
            return await new HttpMessageInvoker(Inner!).SendAsync(request, ct);
        }
    }

    /// <summary>What a test does at the moment the app asks the provider which account a grant is for (after the exchange, before anything is kept).</summary>
    private sealed class HookBox { public Func<Task>? Run; }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestPerson Anna, Ben, Cy;            // an administrator, a member, a member
        public required LateHandler Late;
        public required HookBox Hook;
        public bool OwnsDb = true;
        public required HttpClient Browser;                  // no redirects followed: the browser's own steps are taken one by one
        public OutsideStandInState Stand => Kit.App.Services.GetRequiredService<OutsideStandInState>();
        public OutsideStore Store => Kit.App.Services.GetRequiredService<OutsideStore>();
        public T Svc<T>() where T : class => Kit.App.Services.GetRequiredService<T>();
        public ManualTime Clock => Kit.Accounts.Clock;

        public static async Task<World> CreateAsync(bool standIn = true, string environment = "Development", TestDb? shared = null)
        {
            var db = shared ?? await TestDb.CreateAsync(migrate: false);
            var late = new LateHandler();
            OutsideStandInState? state = null;
            var hook = new HookBox();
            async Task<OutsideIdentity?> Who(OutsideAccountRequest r, CancellationToken ct)
            {
                if (hook.Run is { } run) await run();
                return state?.AccountOf(r.AccessToken) is { Length: > 0 } a ? new OutsideIdentity(a) : null;          // the account call of a real provider, here the stand-in's own
            }
            var kit = await StartAppKit.StartAsync(db,
                options: o => o with { Outside = new OutsideOptions([OutsideProviders.Google([Scope], "/settings/google", Who, "items.write")]) },
                configure: b =>
                {
                    b.Environment.EnvironmentName = environment;
                    if (standIn) b.Configuration["BASE_OUTSIDE_STANDIN"] = "http://localhost";
                    b.Services.AddSingleton(new OutsideHttp(new HttpClient(late)));
                });
            late.Inner = kit.App.GetTestServer().CreateHandler();
            var w = new World
            {
                OwnsDb = shared is null, Db = db, Kit = kit, Late = late, Hook = hook, Browser = new HttpClient(kit.App.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://localhost") },
                Anna = await kit.AddPersonAsync("anna", "admin"), Ben = await kit.AddPersonAsync("ben", "member"), Cy = await kit.AddPersonAsync("cy", "member"),
            };
            if (w.Kit.App.Services.GetService<OutsideStandInState>() is not null) { state = w.Stand; await w.Store.SetClientAsync("google", "standin-client", OutsideStandInGuard.Secret, Ct); }
            return w;
        }

        /// <summary>A service as a person's request calls it. A critical step runs as after the press of its button (AUTH-15), unless <paramref name="press"/> is false: then it is refused as the press was not there.</summary>
        public async Task<Result<TOut>> RunAsync<TIn, TOut>(string token, Service<TIn, TOut> service, TIn input, bool press = true)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo(TestAccounts.Ip, "test agent"));
            await rs.ResolveCallerAsync(token, Ct);
            if (press && service.Info.StepUp is { } purpose) rs.ConfirmByButton(purpose);
            return await rs.Run(service, input, Ct);
        }

        public Task<Result<OutsideConnected>> FinishAsync(string token) => RunAsync(token, Svc<FinishOutsideConnect>(), new OutsideProviderInput("google"));

        public Task<long> Count(string sql, params object?[] args) => Db.ScalarAsync<long>(sql, args);

        /// <summary>The browser's way: the connect form, the consent at the stand-in (which approves at once), and the callback with the Lax cookie. Returns what the provider sent and the cookie.</summary>
        public async Task<(string State, string Code, string Cookie, Uri Auth)> BeginAsync(TestPerson who)
        {
            var res = await Browser.SendAsync(Kit.Post("/outside/google/connect", who, who.FormToken, []), Ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var auth = OutsideDoorTests.World.GoneOn(res, await res.Content.ReadAsStringAsync(Ct));
            var cookie = StartAppKit.SetCookie(res, OutsideDoorTests.FlowCookie).Value!;
            var consent = await Browser.GetAsync(auth.PathAndQuery, Ct);
            Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
            var back = new Uri(new Uri("http://localhost"), consent.Headers.Location!.ToString());
            var q = System.Web.HttpUtility.ParseQueryString(back.Query);
            return (q["state"]!, q["code"]!, cookie, auth);
        }

        public async Task<HttpResponseMessage> CallbackAsync(string state, string code, string? cookie) =>
            await Browser.SendAsync(Kit.Get($"/outside/google/callback?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}", null, null, cookie is null ? null : OutsideDoorTests.FlowCookie + "=" + cookie), Ct);

        /// <summary>The whole flow, as the person does it: connect, consent, callback, finish under their own session.</summary>
        public async Task<Result<OutsideConnected>> ConnectAsync(TestPerson who, string account)
        {
            Stand.Account = account;
            var (state, code, cookie, _) = await BeginAsync(who);
            var cb = await CallbackAsync(state, code, cookie);
            Assert.Contains("result=ready", await cb.Content.ReadAsStringAsync(Ct));
            return await FinishAsync(who.Token);
        }

        public async ValueTask DisposeAsync() { Browser.Dispose(); await Kit.DisposeAsync(); if (OwnsDb) await Db.DisposeAsync(); }
    }

    private static string Refresh(World w) => w.Stand.Refresh.Keys.Single();

    // ---- the finish ----

    [Fact]
    public async Task The_finish_belongs_to_the_session_that_began_it_and_works_once()
    {
        await using var w = await World.CreateAsync();
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync(state, code, cookie);
        // another person, and the same person in another session, find nothing to finish
        Assert.Equal(404, (await w.FinishAsync(w.Ben.Token)).Error!.Status);
        var second = await w.Kit.Accounts.Sessions.CreateAsync(w.Anna.Id, "192.0.2.8", "second device", Ct);
        var other = await w.FinishAsync(second);
        Assert.Equal("outside.flow", other.Error!.Code);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.True((await w.FinishAsync(w.Anna.Token)).Ok);                                   // the right session finishes it
        Assert.Equal("outside.flow", (await w.FinishAsync(w.Anna.Token)).Error!.Code);        // and only once
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
    }

    [Fact]
    public async Task The_exchange_sends_the_PKCE_verifier_of_the_challenge_and_a_wrong_verifier_is_refused_by_the_provider()
    {
        await using var w = await World.CreateAsync();
        var (state, code, cookie, auth) = await w.BeginAsync(w.Anna);
        var challenge = System.Web.HttpUtility.ParseQueryString(auth.Query)["code_challenge"]!;
        await w.CallbackAsync(state, code, cookie);
        Assert.True((await w.FinishAsync(w.Anna.Token)).Ok);
        var sent = w.Stand.Exchanges.Single(e => e["grant_type"] == "authorization_code");
        Assert.Equal(challenge, ConnectRules.S256(sent["code_verifier"]));                      // the S256 of the verifier that was sent is the challenge the person's browser carried
        Assert.Equal("http://localhost/outside/google/callback", sent["redirect_uri"]);
        // a code with another verifier is not accepted: the exchange fails and keeps nothing
        var (state2, code2, cookie2, _) = await w.BeginAsync(w.Cy);
        await w.CallbackAsync(state2, code2, cookie2);
        var client = w.Svc<OutsideClient>();
        var e = await Assert.ThrowsAsync<OutsideException>(() => client.ExchangeAsync(w.Svc<OutsideRegistry>().Find("google")!, "standin-client", OutsideStandInGuard.Secret, code2, "http://localhost/outside/google/callback", ConnectRules.NewVerifier(), Ct));
        Assert.Equal(OutsideFailure.InvalidGrant, e.Failure);
    }

    [Fact]
    public async Task The_code_and_the_tokens_are_sealed_and_bound_to_their_person_and_a_response_never_shows_one()
    {
        await using var w = await World.CreateAsync();
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync(state, code, cookie);
        Assert.DoesNotContain(code, await w.Db.ScalarAsync<string>("select code_sealed from outside_flows"));
        Assert.True((await w.FinishAsync(w.Anna.Token)).Ok);
        var refresh = Refresh(w);
        var stored = await w.Db.ScalarAsync<string>("select refresh_sealed from outside_accounts");
        Assert.DoesNotContain(refresh, stored);
        Assert.DoesNotContain(w.Stand.Access.Keys.Single(), await w.Db.ScalarAsync<string>("select access_sealed from outside_accounts"));
        var box = w.Svc<SecretBox>();
        Assert.Equal(refresh, box.Decrypt(Convert.FromBase64String(stored), OutsideStore.Owner("refresh", "google", w.Anna.Id)));
        Assert.Null(box.Decrypt(Convert.FromBase64String(stored), OutsideStore.Owner("refresh", "google", w.Ben.Id)));        // under another person's id it does not open
        Assert.Null(box.Decrypt(Convert.FromBase64String(stored), OutsideStore.Owner("access", "google", w.Anna.Id)));       // nor in another column
        var view = await w.RunAsync(w.Anna.Token, w.Svc<ReadOutsideAccount>(), new OutsideProviderInput("google"));
        var json = JsonSerializer.Serialize(view.Value);
        Assert.DoesNotContain(refresh, json);
        Assert.DoesNotContain(w.Stand.Access.Keys.Single(), json);
        Assert.Equal(("account-1", true, "connected"), (view.Value.Label, view.Value.Connected, view.Value.State));
        // another person sees nothing of it
        var ben = await w.RunAsync(w.Ben.Token, w.Svc<ReadOutsideAccount>(), new OutsideProviderInput("google"));
        Assert.Equal((false, null), (ben.Value.Connected, ben.Value.Label));
        Assert.Equal("outside.unknown_provider", (await w.RunAsync(w.Anna.Token, w.Svc<ReadOutsideAccount>(), new OutsideProviderInput("other"))).Error!.Code);
        // the history names the provider, never a label or a token
        var line = await w.Db.ScalarAsync<string>("select detail from account_audit where event = 'outside.connect'");
        Assert.Equal("provider=google", line);
    }

    [Fact]
    public async Task Another_scope_than_the_one_asked_for_is_refused_and_the_grant_revoked()
    {
        await using var w = await World.CreateAsync();
        w.Stand.GrantedScope = Scope + " https://scope.example/more";
        var r = await w.ConnectAsync(w.Anna, "acc");
        Assert.Equal("outside.scope", r.Error!.Code);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Contains(Refresh(w), w.Stand.Revoked);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));         // revoked at once: the queue is empty again
        // fewer than asked is refused too, and a provider that says nothing about the scope
        w.Stand.GrantedScope = "https://scope.example/other";
        Assert.Equal("outside.scope", (await w.ConnectAsync(w.Anna, "acc")).Error!.Code);
    }

    [Fact]
    public async Task One_account_belongs_to_one_person_and_the_refusal_revokes_nothing_of_the_other_persons_grant()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var annas = Refresh(w);
        var r = await w.ConnectAsync(w.Ben, "ACC");                                              // the same account, any case
        Assert.Equal("outside.account_in_use", r.Error!.Code);
        Assert.Equal(1, await w.Count("select count(*) from outside_accounts"));
        Assert.DoesNotContain(annas, w.Stand.Revoked);                                           // a provider revokes by grant: Anna's would die with it
        Assert.Empty(w.Stand.RevokeCalls);
        Assert.Equal(w.Anna.Id, await w.Store.HolderOfAsync("google", "acc", Ct));
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben")).Ok);                                // another account works
    }

    [Fact]
    public async Task Another_account_for_the_same_person_queues_the_old_grant_and_the_same_account_again_revokes_nothing()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-one")).Ok);
        var first = Refresh(w);
        var second = await w.ConnectAsync(w.Anna, "acc-two");
        Assert.True(second.Value.Switched);
        Assert.Contains(first, w.Stand.Revoked);                                                 // the old grant is revoked, not just overwritten
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.Equal(1, await w.Count("select count(*) from outside_accounts"));
        var newer = w.Stand.Refresh.Keys.Single(k => k != first);
        var again = await w.ConnectAsync(w.Anna, "acc-two");
        Assert.False(again.Value.Switched);
        Assert.DoesNotContain(newer, w.Stand.Revoked);                                           // the same account again is the same grant
    }

    [Fact]
    public async Task When_the_provider_does_not_say_which_account_it_is_or_gives_no_refresh_token_nothing_is_kept()
    {
        await using var w = await World.CreateAsync();
        var unknown = await w.ConnectAsync(w.Anna, "");                                          // the hook cannot tell
        Assert.Equal("outside.account_unknown", unknown.Error!.Code);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Contains(w.Stand.Refresh.Keys.Single(), w.Stand.Revoked);                         // the grant is revoked: nothing depends on it
        w.Stand.NoRefreshToken = true;
        Assert.Equal("outside.no_refresh", (await w.ConnectAsync(w.Anna, "acc")).Error!.Code);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
    }

    // ---- disconnect and the queue ----

    [Fact]
    public async Task Disconnect_queues_the_revoke_deletes_the_rows_and_keeps_the_queue_when_the_provider_does_not_answer()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var refresh = Refresh(w);
        w.Stand.FailRevoke = 503;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectOutside>(), new OutsideProviderInput("google"))).Ok);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.Count("select count(*) from outside_flows"));
        Assert.DoesNotContain(refresh, w.Stand.Revoked);                                         // the provider did not answer: the token is NOT forgotten
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue where attempts = 1"));
        // a second disconnect has nothing to queue
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectOutside>(), new OutsideProviderInput("google"))).Ok);
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));
        // not due yet: backed off a minute
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));
        w.Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Contains(refresh, w.Stand.Revoked);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.Equal("provider=google", await w.Db.ScalarAsync<string>("select detail from account_audit where event = 'outside.disconnect'"));
    }

    [Fact]
    public async Task The_queue_keeps_a_token_on_the_network_429_and_5xx_and_drops_it_on_2xx_and_400()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var refresh = Refresh(w);
        await w.Store.ForgetAsync(w.Anna.Id, "google", Ct);
        var revoker = w.Svc<OutsideRevoker>();
        async Task<long> TryAsync(Action? arrange)
        {
            w.Clock.Advance(TimeSpan.FromHours(2));                                              // every wait is over
            arrange?.Invoke();
            await revoker.RunDueAsync(Ct);
            w.Late.Down = false;
            return await w.Count("select count(*) from outside_revoke_queue");
        }
        Assert.Equal(1, await TryAsync(() => w.Late.Down = true));                               // the network is down
        Assert.Equal(1, await TryAsync(() => w.Stand.FailRevoke = 429));
        Assert.Equal(1, await TryAsync(() => w.Stand.FailRevoke = 500));
        Assert.Equal(1, await TryAsync(() => w.Stand.FailRevoke = 403));                         // a refusal is not an answer that the token is dead
        Assert.Equal(4, await w.Db.ScalarAsync<int>("select attempts from outside_revoke_queue"));
        Assert.DoesNotContain(refresh, w.Stand.Revoked);
        Assert.Equal(0, await TryAsync(null));                                                   // 2xx: gone
        Assert.Contains(refresh, w.Stand.Revoked);
        // 400 (the provider says the token is invalid: revoked already) is as good as done
        await w.Store.QueueRevokeAsync(w.Ben.Id, "google", "a-token-the-provider-does-not-know", ct: Ct);
        Assert.Equal(0, await TryAsync(null));
        Assert.Contains("a-token-the-provider-does-not-know", w.Stand.RevokeCalls);
    }

    [Fact]
    public async Task Deleting_a_person_queues_their_token_by_trigger_and_the_worker_revokes_it()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben")).Ok);
        var refresh = Refresh(w);
        Assert.Equal(1, await w.Kit.Accounts.Users.DeleteAsync(w.Ben.Id, Ct));
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.DoesNotContain(refresh, await w.Db.ScalarAsync<string>("select token_sealed from outside_revoke_queue"));        // still sealed in the queue
        w.Clock.Advance(TimeSpan.FromSeconds(10));
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Contains(refresh, w.Stand.Revoked);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
    }

    // ---- the tokens of a person ----

    [Fact]
    public async Task The_access_token_is_refreshed_one_at_a_time_and_a_refused_refresh_token_ends_the_connection()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var tokens = w.Svc<OutsideTokens>();
        var first = await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct);
        Assert.Equal(w.Stand.Access.Keys.Single(), first);                                       // the saved one is fresh: no call
        Assert.Equal(0, w.Stand.Exchanges.Count(e => e["grant_type"] == "refresh_token"));
        w.Clock.Advance(TimeSpan.FromMinutes(59));                                               // runs out in less than two minutes
        var many = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => tokens.AccessTokenAsync(w.Anna.Id, "google", Ct)));
        Assert.Single(many.Distinct());                                                          // one refresh, the same token for all six
        Assert.Equal(1, w.Stand.Exchanges.Count(e => e["grant_type"] == "refresh_token"));
        Assert.NotEqual(first, many[0]);
        // the provider is down: the caller hears of it (and backs off), the connection stays
        w.Clock.Advance(TimeSpan.FromMinutes(59));
        w.Stand.FailRefresh = "503";
        await Assert.ThrowsAsync<OutsideException>(() => tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));
        Assert.Equal("connected", (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.State);
        // the refresh token is refused: needs_reconnect, and nothing more is tried
        w.Stand.FailRefresh = "invalid_grant";
        Assert.Null(await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));
        Assert.Equal(("needs_reconnect", "invalid_grant"), ((await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.State, (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.StateReason));
        var calls = w.Stand.Exchanges.Count;
        Assert.Null(await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));
        Assert.Equal(calls, w.Stand.Exchanges.Count);
        Assert.Null(await tokens.AccessTokenAsync(w.Ben.Id, "google", Ct));                      // a person who is not connected has none
        Assert.Null(await tokens.AccessTokenAsync(w.Anna.Id, "other", Ct));                      // a provider the app does not name
        // connecting again makes it good
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        Assert.Equal("connected", (await w.RunAsync(w.Anna.Token, w.Svc<ReadOutsideAccount>(), new OutsideProviderInput("google"))).Value.State);
    }

    [Fact]
    public async Task A_second_401_on_the_fresh_token_ends_the_connection_and_a_stale_token_only_asks_for_a_retry()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var tokens = w.Svc<OutsideTokens>();
        var one = (await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct))!;
        Assert.Equal(OutsideRejection.Retry, await tokens.RejectedAsync(w.Anna.Id, "google", "some-older-token", Ct));        // not the saved token: another caller refreshed already
        Assert.Equal(OutsideRejection.Retry, await tokens.RejectedAsync(w.Anna.Id, "google", one, Ct));                       // the first 401: refresh and try once more
        var two = (await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct))!;
        Assert.NotEqual(one, two);
        Assert.Equal(OutsideRejection.Reconnect, await tokens.RejectedAsync(w.Anna.Id, "google", two, Ct));                   // the second: it is over
        Assert.Equal("needs_reconnect", (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.State);
        Assert.Null(await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));
        // a 401 long after the first is a first one again
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var three = (await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct))!;
        Assert.Equal(OutsideRejection.Retry, await tokens.RejectedAsync(w.Anna.Id, "google", three, Ct));
        var four = (await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct))!;
        w.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(OutsideRejection.Retry, await tokens.RejectedAsync(w.Anna.Id, "google", four, Ct));
    }

    // ---- the review fixes (decision 367) ----

    [Fact]
    public async Task A_late_revoke_never_ends_a_newer_grant_of_the_same_account()
    {
        await using var w = await World.CreateAsync();
        // 1. disconnect while the provider is down, then connect the same account again
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        w.Late.Down = true;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectOutside>(), new OutsideProviderInput("google"))).Ok);
        w.Late.Down = false;
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));              // the revoke for that account is gone
        w.Clock.Advance(TimeSpan.FromHours(2));
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Empty(w.Stand.Revoked);                                                           // nothing was sent: the live grant is alive
        Assert.True((await w.Svc<OutsideTokens>().AccessTokenAsync(w.Anna.Id, "google", Ct)) is not null);
        // 2. a person is deleted (the trigger queues the token), another person connects the same account
        Assert.True((await w.ConnectAsync(w.Ben, "acc-b")).Ok);
        Assert.Equal(1, await w.Kit.Accounts.Users.DeleteAsync(w.Ben.Id, Ct));
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.True((await w.ConnectAsync(w.Cy, "acc-b")).Ok);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
        w.Clock.Advance(TimeSpan.FromHours(2));
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Empty(w.Stand.Revoked);
        // 3. a row that arrives late (queued after the live connection) is dropped by the worker, not sent
        await w.Store.QueueRevokeAsync(w.Ben.Id, "google", "a-grant-of-acc-b", "ACC-B", Ct);
        w.Clock.Advance(TimeSpan.FromHours(2));
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
        Assert.DoesNotContain("a-grant-of-acc-b", w.Stand.RevokeCalls);
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_stored_and_used_for_the_next_refresh()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        var first = Refresh(w);
        w.Stand.RotateRefreshTokens = true;
        var tokens = w.Svc<OutsideTokens>();
        w.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.NotNull(await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));
        var rotated = w.Stand.Refresh.Keys.Single();
        Assert.NotEqual(first, rotated);                                                         // the provider moved on
        Assert.Equal(rotated, (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.RefreshToken);
        w.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.NotNull(await tokens.AccessTokenAsync(w.Anna.Id, "google", Ct));                   // the old one would be invalid_grant now: the new one works
        Assert.Equal(OutsideState.Connected, (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.State);
        Assert.NotEqual(rotated, (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!.RefreshToken);
    }

    [Fact]
    public async Task A_request_never_waits_behind_the_worker_that_is_waiting_for_a_slow_provider()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        await w.Store.QueueRevokeAsync(w.Cy.Id, "google", "some-token", ct: Ct);
        w.Clock.Advance(TimeSpan.FromSeconds(10));
        w.Late.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Late.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Run(() => w.Svc<OutsideRevoker>().RunDueAsync(Ct), Ct);                // the worker is inside a call that does not answer
        await w.Late.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        var refresh = Refresh(w);
        var disconnect = await w.RunAsync(w.Anna.Token, w.Svc<DisconnectOutside>(), new OutsideProviderInput("google")).WaitAsync(TimeSpan.FromSeconds(20), Ct);   // must not wait for it
        Assert.True(disconnect.Ok);
        Assert.False(worker.IsCompleted);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue where purpose = 'refresh'"));       // the row is queued; the worker takes it later
        w.Late.Hold.SetResult();
        await worker.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        w.Late.Hold = null;
        Assert.DoesNotContain(refresh, w.Stand.Revoked);
        await w.Svc<OutsideRevoker>().RunDueAsync(Ct);
        Assert.Contains(refresh, w.Stand.Revoked);
    }

    [Fact]
    public async Task A_session_that_ended_or_a_person_who_was_blocked_during_the_exchange_keeps_nothing_and_the_grant_is_revoked()
    {
        await using var w = await World.CreateAsync();
        // signed out (or the session ran out) while the provider was asked
        Stand(w, "acc-one");
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync(state, code, cookie);
        w.Hook.Run = () => w.Db.ExecAsync("delete from sessions where user_id = $1", w.Anna.Id);
        var ended = await w.FinishAsync(w.Anna.Token);
        Assert.Equal(401, ended.Error!.Status);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.Count("select count(*) from account_audit where event = 'outside.connect'"));
        Assert.Contains(Refresh(w), w.Stand.Revoked);                                            // nothing depends on the grant: it is revoked
        // blocked meanwhile
        w.Stand.Revoked.Clear(); w.Stand.Refresh.Clear();
        Stand(w, "acc-two");
        (state, code, cookie, _) = await w.BeginAsync(w.Ben);
        await w.CallbackAsync(state, code, cookie);
        w.Hook.Run = () => w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Ben.Id);
        var blocked = await w.FinishAsync(w.Ben.Token);
        Assert.Equal(401, blocked.Error!.Status);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Contains(Refresh(w), w.Stand.Revoked);
    }

    [Fact]
    public async Task A_client_removed_during_the_exchange_leaves_nothing_saved_and_the_grant_is_revoked()
    {
        await using var w = await World.CreateAsync();
        Stand(w, "acc-one");
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync(state, code, cookie);
        w.Hook.Run = async () => Assert.True(await w.Store.RemoveClientAsync("google", Ct));          // the administrator removes the client between the flow and the save (decision 581)
        var result = await w.FinishAsync(w.Anna.Token);
        Assert.Equal("outside.no_client", result.Error!.Code);
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.Count("select count(*) from account_audit where event = 'outside.connect'"));
        Assert.Contains(Refresh(w), w.Stand.Revoked);                                            // the new grant was queued by the save itself and revoked at once
        Assert.Equal(0, await w.Count("select count(*) from outside_revoke_queue"));
    }

    [Fact]
    public async Task A_code_made_for_another_client_is_not_exchanged_and_the_person_is_asked_to_connect_again()
    {
        await using var w = await World.CreateAsync();
        Stand(w, "acc-one");
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync(state, code, cookie);
        await w.Store.SetClientAsync("google", "standin-other", OutsideStandInGuard.Secret, Ct);          // the client changed between the authorize step and the finish
        var result = await w.FinishAsync(w.Anna.Token);
        Assert.Equal("outside.client_changed", result.Error!.Code);
        Assert.Empty(w.Stand.Exchanges);                                                                 // nothing was sent to the provider
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
    }

    [Fact]
    public async Task A_connection_made_with_another_client_is_not_refreshed_and_needs_a_new_connect()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc")).Ok);
        Assert.Equal("standin-client", await w.Db.ScalarAsync<string>("select client_id from outside_accounts"));          // the connection remembers its client
        w.Clock.Advance(TimeSpan.FromMinutes(59));
        await w.Store.SetClientAsync("google", "standin-other", OutsideStandInGuard.Secret, Ct);          // another client now (an own one over the hub's, or the hub's changed)
        Assert.Null(await w.Svc<OutsideTokens>().AccessTokenAsync(w.Anna.Id, "google", Ct));
        var row = (await w.Store.GetAsync(w.Anna.Id, "google", Ct))!;
        Assert.Equal(("needs_reconnect", "client_changed"), (row.State, row.StateReason));
        Assert.Equal(0, w.Stand.Exchanges.Count(e => e["grant_type"] == "refresh_token"));
    }

    private static void Stand(World w, string account) => w.Stand.Account = account;

    // ---- the client of the installation ----

    [Fact]
    public async Task Only_an_administrator_with_a_fresh_proof_enters_the_client_and_the_secret_is_sealed()
    {
        await using var w = await World.CreateAsync();
        var save = w.Svc<SaveOutsideClient>();
        var good = new OutsideClientInput("google", "standin-other", "standin-secret");
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, save, good)).Error!.Status);          // a member lacks base.settings
        Assert.Equal("outside.unknown_provider", (await w.RunAsync(w.Anna.Token, save, good with { Provider = "other" })).Error!.Code);
        Assert.Equal("invalid", (await w.RunAsync(w.Anna.Token, save, good with { ClientId = "has space" })).Error!.Code);
        Assert.True((await w.RunAsync(w.Anna.Token, save, good with { ClientSecret = "" })).Ok);          // an empty secret keeps the stored one (decision 381)
        await w.Db.ExecAsync("delete from outside_clients");
        Assert.Equal("invalid", (await w.RunAsync(w.Anna.Token, save, good with { ClientSecret = "" })).Error!.Code);          // nothing to keep on a first save
        // while the stand-in is on, only a stand-in client is taken
        Assert.Equal("outside.standin_client", (await w.RunAsync(w.Anna.Token, save, new OutsideClientInput("google", "1234-real.example", "real-secret-value"))).Error!.Code);
        Assert.True((await w.RunAsync(w.Anna.Token, save, good)).Ok);
        Assert.DoesNotContain("standin-secret", await w.Db.ScalarAsync<string>("select secret_sealed from outside_clients"));
        Assert.Equal("standin-other", (await w.Store.GetClientAsync("google", Ct))!.ClientId);
        // without the press it is refused before anything is written
        Assert.Equal("stepup.needed", (await w.RunAsync(w.Anna.Token, save, good with { ClientId = "standin-third" }, press: false)).Error!.Code);
        Assert.Equal("standin-other", (await w.Store.GetClientAsync("google", Ct))!.ClientId);
    }

    [Fact]
    public async Task Removing_the_client_asks_for_the_same_permission_and_the_press_ends_the_connections_and_writes_a_history_line()
    {
        await using var w = await World.CreateAsync();
        Stand(w, "acc-one");
        Assert.True((await w.ConnectAsync(w.Ben, "acc-one")).Ok);
        var remove = w.Svc<RemoveOutsideClient>();
        var input = new OutsideProviderInput("google");
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, remove, input)).Error!.Status);                                        // a member lacks base.settings
        Assert.Equal("outside.unknown_provider", (await w.RunAsync(w.Anna.Token, remove, new OutsideProviderInput("other"))).Error!.Code);
        Assert.Equal("stepup.needed", (await w.RunAsync(w.Anna.Token, remove, input, press: false)).Error!.Code);                // no press is refused before anything is written
        Assert.NotNull(await w.Store.GetClientAsync("google", Ct));
        Assert.True((await w.RunAsync(w.Anna.Token, remove, input)).Ok);
        Assert.Null(await w.Store.GetClientAsync("google", Ct));
        Assert.Equal(0, await w.Count("select count(*) from outside_accounts"));
        Assert.Equal(1, await w.Count("select count(*) from outside_revoke_queue"));                                              // Ben's grant waits for the worker
        Assert.Equal(1, await w.Count("select count(*) from account_audit where event = 'outside.client_removed' and detail = 'provider=google'"));
        Assert.True((await w.RunAsync(w.Anna.Token, remove, input)).Ok);                                                         // nothing left: no second line
        Assert.Equal(1, await w.Count("select count(*) from account_audit where event = 'outside.client_removed'"));
    }

    // ---- the guards of the stand-in ----

    [Fact]
    public async Task The_stand_in_does_not_exist_without_its_switch_nor_outside_Development_and_answers_only_to_this_machine()
    {
        await using (var off = await World.CreateAsync(standIn: false))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await off.Browser.GetAsync("/standin/outside/google/auth?x=1", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.Browser.PostAsync("/standin/outside/google/token", new FormUrlEncodedContent([]), Ct)).StatusCode);
            Assert.False(off.Svc<OutsideStandInGuard>().On);
        }
        await using (var production = await World.CreateAsync(standIn: true, environment: "Production"))        // the switch alone does nothing
        {
            Assert.False(production.Svc<OutsideStandInGuard>().On);
            Assert.Equal(HttpStatusCode.NotFound, (await production.Browser.GetAsync("/standin/outside/google/auth?x=1", Ct)).StatusCode);
            Assert.Equal(OutsideProviders.Google([Scope], "/x", (_, _) => Task.FromResult<OutsideIdentity?>(null)).AuthorizeUrl, production.Svc<OutsideRegistry>().Find("google")!.AuthorizeUrl);     // the real addresses stay
        }
        await using var on = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await on.Browser.GetAsync("/standin/outside/google/auth", Ct)).StatusCode);                  // there, and picky
        var foreign = new HttpRequestMessage(HttpMethod.Get, "/standin/outside/google/auth");
        foreign.Headers.Host = "example.com";
        Assert.Equal(HttpStatusCode.NotFound, (await on.Browser.SendAsync(foreign, Ct)).StatusCode);                                          // any host but this machine: 404
        var sub = new HttpRequestMessage(HttpMethod.Get, "/standin/outside/google/auth");
        sub.Headers.Host = "app.localhost";
        Assert.Equal(HttpStatusCode.BadRequest, (await on.Browser.SendAsync(sub, Ct)).StatusCode);                                            // *.localhost is this machine too
        // it is not an open redirect: a return address that is not the app's own callback is refused
        Assert.Equal(HttpStatusCode.BadRequest, (await on.Browser.GetAsync($"/standin/outside/google/auth?response_type=code&client_id=standin-client&redirect_uri={Uri.EscapeDataString("https://evil.example/outside/google/callback")}&code_challenge={ConnectRules.S256("x" + new string('y', 42))}&code_challenge_method=S256&state=s", Ct)).StatusCode);
        // the provider's addresses are the stand-in's while it is on
        Assert.Equal("http://localhost/standin/outside/google/token", on.Svc<OutsideRegistry>().Find("google")!.TokenUrl);
        // no token, no exchange
        Assert.Equal(HttpStatusCode.Unauthorized, (await on.Browser.PostAsync("/standin/outside/google/token", new FormUrlEncodedContent([new("client_id", "1234-real.example"), new("client_secret", "x")]), Ct)).StatusCode);
    }

    [Fact]
    public void The_switch_takes_this_machine_only_and_is_ignored_outside_Development()
    {
        var dev = new FakeEnvironment("Development");
        Assert.False(OutsideStandInGuard.From(null, dev).On);
        Assert.False(OutsideStandInGuard.From("", dev).On);
        Assert.False(OutsideStandInGuard.From("0", dev).On);
        Assert.Equal("http://localhost:8080", OutsideStandInGuard.From("1", dev).Origin);
        Assert.Equal("http://localhost:5000", OutsideStandInGuard.From("http://localhost:5000", dev).Origin);
        Assert.Equal("http://127.0.0.1:5000", OutsideStandInGuard.From("http://127.0.0.1:5000/", dev).Origin);
        Assert.Equal("http://[::1]:5000", OutsideStandInGuard.From("http://[::1]:5000", dev).Origin);
        Assert.False(OutsideStandInGuard.From("1", new FakeEnvironment("Production")).On);
        Assert.False(OutsideStandInGuard.From("http://localhost:5000", new FakeEnvironment("Staging")).On);
        foreach (var bad in new[] { "http://example.com", "https://accounts.example", "http://localhost.example", "http://localhost/path", "http://localhost:5000/?x=1", "http://localhost@localhost", "ftp://localhost", "yes", "localhost:8080" })
            Assert.Throws<InvalidOperationException>(() => OutsideStandInGuard.From(bad, dev));
        var guard = OutsideStandInGuard.From("1", dev);
        Assert.True(guard.Refuses("1234-real.example"));
        Assert.False(guard.Refuses("standin-client"));
        Assert.False(OutsideStandInGuard.From(null, dev).Refuses("1234-real.example"));
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "x";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact]
    public async Task The_start_stops_while_the_stand_in_is_on_and_a_real_client_is_stored()
    {
        var db = await TestDb.CreateAsync(migrate: false);
        try
        {
            await using (var first = await World.CreateAsync(standIn: false, shared: db))
                await first.Store.SetClientAsync("google", "1234-real.example", "real-secret-value", Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => World.CreateAsync(standIn: true, shared: db));
        }
        finally { await db.DisposeAsync(); }
    }

    [Fact]
    public void No_compose_file_of_the_repository_names_the_switch_of_the_stand_in()
    {
        var files = Directory.EnumerateFiles(Repo.Root, "*", SearchOption.AllDirectories)
            .Where(f => !System.Text.RegularExpressions.Regex.IsMatch(Path.GetRelativePath(Repo.Root, f).Replace('\\', '/'), @"(^|/)(\.git|\.claude|bin|obj|node_modules)/"))
            .Where(f => Path.GetFileName(f).StartsWith("docker-compose", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("compose", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".yml" or ".yaml" or ".tmpl" or "")
            .ToArray();
        Assert.NotEmpty(files);                                                                  // the Compose file of a new app is among them
        foreach (var f in files) Assert.DoesNotContain("STANDIN", File.ReadAllText(f), StringComparison.OrdinalIgnoreCase);
    }
}
