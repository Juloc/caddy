using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Base.Tests;

/// <summary>The words of the asking half of connect that need no host (CONTRACT-03): the state and the verifier this app makes, what is made of an answer, and the words a connect can end with.</summary>
public class ConnectAskRulesTests
{
    private const string BaseUrl = "https://hub.example";
    private const string At = "@";            // written apart so that no address-like text stands in the file (SEC-06)

    private static string Answer(string? key = "cak_0123456789abcdefghijklmnopqrstuvwxyz", string? baseUrl = BaseUrl, string scopes = "[\"ai\",\"signin\"]", string signin = "null", string? extra = null) =>
        $$"""{"appId":"app-1","scopes":{{scopes}},"key":{{(key is null ? "null" : "\"" + key + "\"")}},"base":{{(baseUrl is null ? "null" : "\"" + baseUrl + "\"")}},"signin":{{signin}}{{(extra is null ? "" : "," + extra)}}}""";

    [Fact]
    public void The_state_and_the_verifier_are_256_random_bits_in_the_shape_the_protocol_wants()
    {
        var states = Enumerable.Range(0, 50).Select(_ => ConnectRules.NewState()).ToArray();
        var verifiers = Enumerable.Range(0, 50).Select(_ => ConnectRules.NewVerifier()).ToArray();
        Assert.Equal(50, states.Distinct().Count());
        Assert.Equal(50, verifiers.Distinct().Count());
        Assert.All(states, s => { Assert.Equal(43, s.Length); Assert.True(ConnectRules.StateShape(s)); Assert.Matches("^[A-Za-z0-9_-]+$", s); });
        // RFC 7636: 43 to 128 characters of the unreserved set; and the challenge made of it is one a granter accepts
        Assert.All(verifiers, v => { Assert.InRange(v.Length, 43, 128); Assert.True(ConnectRules.TokenShape(v)); Assert.True(ConnectRules.ChallengeOk(ConnectRules.S256(v))); Assert.True(ConnectRules.VerifierMatches(v, ConnectRules.S256(v))); });
        Assert.Empty(states.Intersect(verifiers));
    }

    [Fact]
    public void An_answer_is_used_only_when_every_field_is_what_the_protocol_says_and_unknown_fields_are_ignored()
    {
        var ok = ConnectClient.Parse(Answer(extra: "\"future\":{\"x\":1}"));
        Assert.True(ok.Ok);
        Assert.Equal("app-1", ok.Value.AppId);
        Assert.Equal(["ai", "signin"], ok.Value.Scopes);
        Assert.Equal(BaseUrl, ok.Value.Base);
        Assert.Null(ok.Value.SignIn);
        Assert.Null(ok.Value.Ai);

        var full = ConnectClient.Parse(Answer(signin: "{\"issuer\":\"https://hub.example\",\"clientId\":\"app.client-1\",\"clientSecret\":\"secret-0000\"}", extra: "\"ai\":{\"base\":\"https://ai.example\",\"key\":\"cak_aaaaaaaaaaaaaaaaaaaa\"}")).Value;
        Assert.Equal(new ConnectSignIn("https://hub.example", "app.client-1", "secret-0000"), full.SignIn);
        Assert.Equal(new ConnectAiLink("https://ai.example", "cak_aaaaaaaaaaaaaaaaaaaa"), full.Ai);

        var bad = new[]
        {
            "", "not json", "[]", "null", "{}",
            Answer(key: null), Answer(key: "short"), Answer(key: "has space in it 000000"), Answer(key: new string('k', 301)),
            Answer(baseUrl: null), Answer(baseUrl: "http://hub.example"), Answer(baseUrl: "https://hub.example/path"), Answer(baseUrl: "ftp://hub.example"), Answer(baseUrl: "https://" + "user:pass" + At + "hub.example"),
            Answer(scopes: "\"ai\""), Answer(scopes: "[1]"), Answer(scopes: "[\"has space\"]"), Answer(scopes: "[" + string.Join(",", Enumerable.Range(0, 21).Select(i => "\"s" + i + "\"")) + "]"),
            Answer(signin: "{\"issuer\":\"http://hub.example\",\"clientId\":\"c\",\"clientSecret\":\"secret-0000\"}"),
            Answer(signin: "{\"issuer\":\"https://hub.example\",\"clientId\":\"bad id\",\"clientSecret\":\"secret-0000\"}"),
            Answer(signin: "{\"issuer\":\"https://hub.example\",\"clientId\":\"c\",\"clientSecret\":\"short\"}"),
            Answer(signin: "{\"issuer\":\"https://hub.example\",\"clientId\":\"c\"}"),
            Answer(extra: "\"ai\":{\"base\":\"https://ai.example\",\"key\":\"short\"}"),
            Answer(extra: "\"ai\":{\"base\":\"http://ai.example\",\"key\":\"cak_aaaaaaaaaaaaaaaaaaaa\"}"),
        };
        foreach (var body in bad)
        {
            var result = ConnectClient.Parse(body);
            Assert.False(result.Ok, body);
            Assert.Equal("connect.bad_answer", result.Error!.Code);
        }
    }

    [Fact]
    public void An_answer_with_keyKept_is_used_and_a_key_together_with_keyKept_or_neither_is_not()
    {
        string Raw(string key, string? extra = null) => $$"""{"appId":"app-1","scopes":["ai"],{{key}}"base":"https://hub.example","signin":null{{(extra is null ? "" : "," + extra)}}}""";
        var kept = ConnectClient.Parse(Raw("\"keyKept\":true,", "\"ai\":{\"base\":\"https://ai.example\",\"keyKept\":true}"));
        Assert.True(kept.Ok);
        Assert.Null(kept.Value.Key);
        Assert.True(kept.Value.KeyKept);
        Assert.Equal(new ConnectAiLink("https://ai.example", null), kept.Value.Ai);
        Assert.True(kept.Value.Ai!.KeyKept);
        // a key AND a kept AI key (or the other way round) are two separate things and fine
        var mixed = ConnectClient.Parse(Raw("\"key\":\"cak_0123456789abcdefghijklmnopqrstuvwxyz\",", "\"ai\":{\"base\":\"https://ai.example\",\"keyKept\":true}"));
        Assert.Equal("cak_0123456789abcdefghijklmnopqrstuvwxyz", mixed.Value.Key);
        Assert.True(mixed.Value.Ai!.KeyKept);
        Assert.False(ConnectClient.Parse(Raw("\"keyKept\":true,", "\"ai\":{\"base\":\"https://ai.example\",\"key\":\"cak_aaaaaaaaaaaaaaaaaaaa\"}")).Value.Ai!.KeyKept);
        // nothing in doubt is used: both, neither, a keyKept that is not the boolean true, a bad key next to keyKept
        foreach (var bad in new[]
        {
            Raw("\"key\":\"cak_0123456789abcdefghijklmnopqrstuvwxyz\",\"keyKept\":true,"), Raw(""), Raw("\"keyKept\":false,"), Raw("\"keyKept\":\"true\","), Raw("\"keyKept\":1,"), Raw("\"keyKept\":null,"), Raw("\"key\":null,\"keyKept\":null,"),
            Raw("\"keyKept\":true,", "\"ai\":{\"base\":\"https://ai.example\",\"key\":\"cak_aaaaaaaaaaaaaaaaaaaa\",\"keyKept\":true}"),
            Raw("\"keyKept\":true,", "\"ai\":{\"base\":\"https://ai.example\"}"), Raw("\"keyKept\":true,", "\"ai\":{\"base\":\"https://ai.example\",\"keyKept\":false}"),
        })
        {
            var result = ConnectClient.Parse(bad);
            Assert.False(result.Ok, bad);
            Assert.Equal("connect.bad_answer", result.Error!.Code);
        }
        Assert.Contains("key_missing", ConnectOutcome.All);
    }

    [Fact]
    public void The_rights_after_a_connect_are_what_was_held_and_what_is_new_and_a_new_key_keeps_only_what_the_granter_still_lists()
    {
        // a kept key: nothing held is removed, whatever the answer lists
        Assert.Equal(["ai", "tools"], AskRules.Merge(["ai"], ["tools"], ["tools"], keyKept: true));
        Assert.Equal(["ai", "signin"], AskRules.Merge(["ai", "signin"], ["signin"], ["signin"], keyKept: true));
        // a new key: what the granter no longer lists stays gone (a key that was taken back and renewed), what it still lists stays
        Assert.Equal(["tools"], AskRules.Merge(["ai"], ["tools"], ["tools"], keyKept: false));
        Assert.Equal(["ai", "tools"], AskRules.Merge(["ai"], ["ai", "tools"], ["tools"], keyKept: false));
        Assert.Equal(["ai"], AskRules.Merge([], ["ai"], ["ai"], keyKept: false));
    }

    [Fact]
    public void A_connect_ends_with_one_word_of_a_fixed_list_and_an_error_the_list_does_not_know_is_the_granters_refusal()
    {
        Assert.Equal("expired", ConnectOutcome.Of(new Error(ErrorKind.Conflict, "connect.expired", "x")));
        Assert.Equal("granter_error", ConnectOutcome.Of(new Error(ErrorKind.Conflict, "connect.something_else", "x")));
        Assert.Equal("granter_error", ConnectOutcome.Of(new Error(ErrorKind.Conflict, "other", "x")));
        Assert.Equal("granter_error", ConnectOutcome.Of(new Error(ErrorKind.Conflict, "connect.", "x")));
        Assert.Contains("invalid_grant", ConnectOutcome.All);
        Assert.DoesNotContain("<script>", ConnectOutcome.All);
    }
}

/// <summary>
/// Connect, the ASKING half (CONTRACT-03), between two hosts of the base in one process: one grants (it offers connect; with extras that make it a hub), one asks. The browser's part is played by the test with the cookies of the two administrators: it
/// carries the address of the asking app to the granter, allows there, and carries the answer back. The server-to-server exchange runs through the real <see cref="ConnectClient"/> (its handler reaches the granter's test server in memory), so the test
/// sees every byte it sends. Every claim of the rule has a test here: the state (used once, ten minutes, this session, a wrong one uses nothing up), the issuer of RFC 9207, the return origin, the denial, an invalid grant, the words for the granter's errors,
/// only what was asked is stored, the key sealed, the hub's sign-in and AI, the unlink that runs on its press, and no secret in the history, the tables or the log.
/// </summary>
public class ConnectAskTests
{
    private const string Granter = "http://localhost:5001", Asker = "http://localhost:5002", AiAddress = "http://localhost:5003";
    private const string SignInSecret = "signin-secret-0000", AiKey = "cak_aikey_0000000000000000";
    private static readonly Regex Refresh = new("http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");

    /// <summary>A hub's granting side: the rights of JulOS and its extras (the sign-in client and the AI connection of the answer).</summary>
    private static ConnectOptions HubLike() => new()
    {
        Scopes = [new("ai", "connect.scope.demo"), new("signin", "connect.scope.demo"), new("demo.read", "connect.scope.demo")],
        Extra = _ => new Dictionary<string, JsonNode?>
        {
            ["signin"] = new JsonObject { ["issuer"] = Granter, ["clientId"] = "startapp-client", ["clientSecret"] = SignInSecret },
            ["ai"] = new JsonObject { ["base"] = AiAddress, ["key"] = AiKey },
        },
    };

    /// <summary>A's way to G: the real granter in memory by default, a fake on demand; it records what was sent.</summary>
    private sealed class Net(HttpMessageHandler real) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage>? Fake;
        public List<(HttpMethod Method, string Url, string Body, string? Auth)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add((request.Method, request.RequestUri!.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct), request.Headers.Authorization?.ToString()));
            if (Fake is not null) return Fake(request);
            using var invoker = new HttpMessageInvoker(real, disposeHandler: false);
            return await invoker.SendAsync(request, ct);
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb GDb, ADb;
        public required StartAppKit G, A;
        public required RealPerson GAdmin, AAdmin;
        public required Net Net;

        public static CancellationToken Ct => TestContext.Current.CancellationToken;

        public static async Task<World> CreateAsync(ConnectOptions? connect = null, string[]? hubScopes = null)
        {
            var gdb = await TestDb.CreateAsync(migrate: false);
            var g = await StartAppKit.StartAsync(gdb, options: o => o with { Connect = connect ?? HubLike() });
            g.UseOrigin(Granter);
            var net = new Net(g.App.GetTestServer().CreateHandler());
            var adb = await TestDb.CreateAsync(migrate: false);
            var a = await StartAppKit.StartAsync(adb, options: hubScopes is null ? null : o => o with { HubScopes = hubScopes }, configure: b => b.Services.AddSingleton(new ConnectClient(net)));
            a.UseOrigin(Asker);
            return new World { GDb = gdb, ADb = adb, G = g, A = a, Net = net, GAdmin = await g.AddRealPersonAsync("root", "admin"), AAdmin = await a.AddRealPersonAsync("boss", "admin") };
        }

        public static Uri GoneOn(HttpResponseMessage response, string html)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var m = Refresh.Match(html);
            Assert.True(m.Success, "the answer does not move on: " + html);
            return new Uri(new Uri("http://localhost"), WebUtility.HtmlDecode(m.Groups[1].Value));
        }

        public static string Q(Uri uri, string name) => QueryHelpers.ParseQuery(uri.Query)[name].ToString();

        /// <summary>The way back with some fields changed (null leaves one out): the address a browser would be sent to, as a path.</summary>
        public static string Rebuilt(Uri back, params (string Name, string? Value)[] set)
        {
            var fields = QueryHelpers.ParseQuery(back.Query).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            foreach (var (name, value) in set) { if (value is null) fields.Remove(name); else fields[name] = value; }
            return QueryHelpers.AddQueryString(back.AbsolutePath, fields!);
        }

        /// <summary>The administrator of A types the address, chooses and presses Connect (the button names the purpose: the press, decision 465); the address of the granter's consent page the person goes on to.</summary>
        public async Task<Uri> StartAsync(string kind = "hub", string granter = Granter, string[]? want = null, string? scopes = null)
        {
            var fields = new List<(string, string)> { ("do", "start"), ("kind", kind), ("granter", granter), (Base.Service.StepUpRule.ButtonField, "connect.ask") };
            if (kind == "hub") fields.AddRange((want ?? ["ai", "signin"]).Select(w => (w is "ai" or "signin" or "notify" ? "want_" + w : "want_hub_" + w, "1")));
            else fields.Add(("scopes", scopes ?? "demo.read"));
            var (response, html) = await A.SendFormAsync("/settings/connect", AAdmin.Who, [.. fields]);
            return GoneOn(response, html);
        }

        /// <summary>The administrator of G opens the consent page of that address and allows (its button is the press of the grant): where G sends the person back to.</summary>
        public async Task<Uri> AllowAsync(Uri consent, params string[] scopes)
        {
            var opened = await G.VisitAsync(consent.PathAndQuery, GAdmin.Who);
            Assert.Equal(HttpStatusCode.OK, opened.Response.StatusCode);
            var (response, html) = await G.SendFormAsync(consent.PathAndQuery, GAdmin.Who, [("do", "allow"), (Base.Service.StepUpRule.ButtonField, "connect.grant"), .. scopes.Select(s => ("scope_" + s, "1"))]);
            return GoneOn(response, html);
        }

        public async Task<Uri> DenyAsync(Uri consent)
        {
            var (response, html) = await G.SendFormAsync(consent.PathAndQuery, GAdmin.Who, ("do", "deny"));
            return GoneOn(response, html);
        }

        /// <summary>The browser comes back to A with the address G sent it to (the person's own session cookie goes with it).</summary>
        public Task<(HttpResponseMessage Response, string Html)> BackAsync(string pathAndQuery, TestPerson? who = null) => A.VisitAsync(pathAndQuery, who ?? AAdmin.Who);

        public async Task<string> OutcomeAsync(string pathAndQuery, TestPerson? who = null)
        {
            var (response, _) = await BackAsync(pathAndQuery, who);
            Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
            var location = StartAppKit.Location(response);
            Assert.StartsWith("/settings/connect?r=", location);
            return location["/settings/connect?r=".Length..];
        }

        /// <summary>The whole way with the real granter: start, allow, back. The outcome word.</summary>
        public async Task<string> ConnectAsync(string kind = "hub", string[]? want = null, string? scopes = null)
        {
            var consent = await StartAsync(kind, want: want, scopes: scopes);
            var back = await AllowAsync(consent, kind == "hub" ? want ?? ["ai", "signin"] : [scopes ?? "demo.read"]);
            return await OutcomeAsync(back.PathAndQuery);
        }

        /// <summary>The form of a critical step as its button posts it: the fields and the purpose the button names (decision 465), from the administrator of A.</summary>
        public Task<(HttpResponseMessage Response, string Html)> PressAsync(string path, string purpose, params (string Name, string Value)[] fields) =>
            A.SendFormAsync(path, AAdmin.Who, [.. fields, (Base.Service.StepUpRule.ButtonField, purpose)]);

        /// <summary>How many times a step of that purpose ran by a press at A: the history line <c>stepup.confirmed</c> is written only when the step was done (decision 465).</summary>
        public Task<long> PressesAsync(string purpose) => ADb.ScalarAsync<long>("select count(*) from account_audit where event = 'stepup.confirmed' and detail = $1", purpose);
        public Task<long> ConnectionsAsync() => ADb.ScalarAsync<long>("select count(*) from app_connections");
        public Task<long> AsksAsync() => ADb.ScalarAsync<long>("select count(*) from connect_asks");
        public Task<string> StoredAsync(string key) => ADb.ScalarAsync<string>("select coalesce((select value::text from instance_settings where key = $1), '')", key);
        public Task<Guid> ConnectionIdAsync() => ADb.ScalarAsync<Guid>("select id from app_connections limit 1");

        public async Task<string> HistoryAsync(TestDb db) =>
            string.Join('\n', await db.Data.QueryAsync("select event || ' | ' || user_name || ' | ' || coalesce(detail, '') || ' | ' || coalesce(ip, '') from account_audit order by id", r => r.GetString(0), Ct));

        public T Get<T>() where T : notnull => A.App.Services.GetRequiredService<T>();

        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await G.DisposeAsync();
            await ADb.DisposeAsync();
            await GDb.DisposeAsync();
        }
    }

    // ---- the whole way ----

    [Fact]
    public async Task An_app_connects_to_another_app_through_the_consent_page_and_keeps_its_key_sealed()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app", scopes: "demo.read");

        // the browser is sent to the granter's consent page with everything the protocol needs, and nothing it does not
        Assert.Equal("localhost", consent.Host);
        Assert.Equal(5001, consent.Port);
        Assert.Equal("/connect", consent.AbsolutePath);
        Assert.Equal(["app", "client_id", "code_challenge", "code_challenge_method", "return", "state", "want"], QueryHelpers.ParseQuery(consent.Query).Keys.Order().ToArray());          // no newKey: that is the person's own choice at the granter (decision 369)
        Assert.Equal("startapp", World.Q(consent, "client_id"));                  // the id this app has at the hub: the granter keeps it for the hub's statements (azp)
        Assert.Equal(Asker + "/connect/back", World.Q(consent, "return"));
        Assert.Equal("demo.read", World.Q(consent, "want"));
        Assert.Equal("S256", World.Q(consent, "code_challenge_method"));
        Assert.Equal(43, World.Q(consent, "state").Length);
        Assert.Equal(43, World.Q(consent, "code_challenge").Length);
        Assert.False(string.IsNullOrWhiteSpace(World.Q(consent, "app")));
        // the press ran the start once, and the state is kept as a hash, the verifier sealed
        Assert.Equal(1, await w.PressesAsync("connect.ask"));
        Assert.Equal(1, await w.AsksAsync());
        var kept = await w.ADb.ScalarAsync<string>("select state_hash || ' ' || verifier_sealed from connect_asks");
        Assert.DoesNotContain(World.Q(consent, "state"), kept);
        Assert.Equal(ConnectRules.Hash(World.Q(consent, "state")), kept.Split(' ')[0]);

        var back = await w.AllowAsync(consent, "demo.read");
        Assert.Equal(5002, back.Port);
        Assert.Equal("/connect/back", back.AbsolutePath);
        Assert.Equal(World.Q(consent, "state"), World.Q(back, "state"));
        Assert.Equal(Granter, World.Q(back, "iss"));

        var (response, _) = await w.BackAsync(back.PathAndQuery);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/settings/connect?r=ok", StartAppKit.Location(response));

        // what went to the granter: the code, the verifier that matches the challenge, and the return address, nothing else, and not in an address
        var token = Assert.Single(w.Net.Sent);
        Assert.Equal(HttpMethod.Post, token.Method);
        Assert.Equal(Granter + "/api/connect/token", token.Url);
        var body = JsonDocument.Parse(token.Body).RootElement;
        Assert.Equal(["code", "code_verifier", "return"], body.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(World.Q(back, "code"), body.GetProperty("code").GetString());
        Assert.Equal(World.Q(consent, "code_challenge"), ConnectRules.S256(body.GetProperty("code_verifier").GetString()!));
        Assert.Equal(Asker + "/connect/back", body.GetProperty("return").GetString());
        Assert.Null(token.Auth);

        // stored: one connection of the kind app, the key sealed and readable only through the one small API
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(0, await w.AsksAsync());
        var connection = await w.Get<AppConnections>().GetAsync(Granter, World.Ct);
        Assert.NotNull(connection);
        Assert.Equal(Granter, connection.Base);
        Assert.Equal(["demo.read"], connection.Scopes);
        Assert.StartsWith(ConnectRules.KeyPrefix, connection.Key);
        Assert.Equal(await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"), ConnectRules.Hash(connection.Key));
        Assert.DoesNotContain(connection.Key, await w.ADb.ScalarAsync<string>("select string_agg(key_sealed || ' ' || base_url || ' ' || coalesce(app_id, ''), ' ') from app_connections"));
        Assert.NotNull(await w.Get<AppConnections>().GetAsync("HTTP://LOCALHOST:5001", World.Ct));            // the origin is compared in its one form
        Assert.Null(await w.Get<AppConnections>().GetAsync("http://localhost:5009", World.Ct));
        Assert.Equal("app", await w.ADb.ScalarAsync<string>("select kind from app_connections"));
        Assert.Equal("", await w.StoredAsync("hub.api_url"));                                                  // another app is not the hub

        // the person sees it, in words
        var page = await w.A.VisitAsync("/settings/connect?r=ok", w.AAdmin.Who);
        Assert.Contains("Connected.", StartAppKit.Plain(page.Html));
        Assert.Contains("localhost:5001", page.Html);
        Assert.Contains("/settings/connect/" + await w.ConnectionIdAsync() + "/unlink", page.Html);

        // the history: start, the way back and the connect, and nothing secret in it, in the tables or in the log
        var history = await w.HistoryAsync(w.ADb);
        Assert.Matches(@"(?s)connect\.link\.start \| boss \| app http://localhost:5001 want=demo\.read.*connect\.link\.back.*connect\.link\.done \| boss \| app http://localhost:5001 scopes=demo\.read", history);
        foreach (var secret in new[] { connection.Key, World.Q(back, "code"), World.Q(back, "state"), body.GetProperty("code_verifier").GetString()! })
        {
            Assert.DoesNotContain(secret, history);
            Assert.DoesNotContain(secret, w.A.Logs.All);
            Assert.DoesNotContain(secret, await w.ADb.ScalarAsync<string>("select coalesce(string_agg(detail, ' '), '') from account_audit"));
        }
        Assert.DoesNotContain(ConnectRules.KeyPrefix, history);
        Assert.Contains("connect.exchange", await w.HistoryAsync(w.GDb));
    }

    [Fact]
    public async Task The_hub_connects_with_its_key_its_sign_in_client_and_its_ai_and_only_what_was_asked_is_stored()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("hub");
        // the hub's extras: the addresses the sign-in through the hub already uses, and the roles of the app
        Assert.Equal("ai,signin,report", World.Q(consent, "want"));          // the right to report errors goes with every connect (decision 784)
        Assert.Equal(Asker + HubPaths.Callback, World.Q(consent, "signin_redirect"));
        Assert.Equal(Asker + HubPaths.SignedOut, World.Q(consent, "signin_post_logout"));
        Assert.Equal(Asker + HubPaths.BackChannelLogout, World.Q(consent, "signin_backchannel_logout"));
        Assert.Equal(string.Join(",", w.A.App.Services.GetRequiredService<AppRoles>().All.Select(r => r.Key)), World.Q(consent, "signin_roles"));
        Assert.StartsWith("admin,", World.Q(consent, "signin_roles"));

        var back = await w.AllowAsync(consent, "ai", "signin");
        Assert.Equal("ok", await w.OutcomeAsync(back.PathAndQuery));

        var hub = await w.Get<HubKeyStore>().GetAsync(World.Ct);
        Assert.Equal(Granter, hub.Url);
        Assert.Equal(await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"), ConnectRules.Hash(hub.Key!));
        var signin = await w.Get<HubSettingsStore>().GetAsync(World.Ct);
        Assert.Equal(Granter, signin.Url);
        Assert.Equal("startapp-client", signin.ClientId);
        Assert.Equal(SignInSecret, signin.Secret);
        Assert.True(signin.Enabled);
        var ai = await w.Get<HubKeyStore>().GetAiAsync(World.Ct);
        Assert.Equal(AiAddress, ai.Url);
        Assert.Equal(AiKey, ai.Key);
        Assert.True(ai.Own);

        var row = await w.ADb.Data.QueryAsync("select kind, key_sealed, signin_issuer, ai_base, base_url from app_connections", r => (r.GetString(0), r.IsDBNull(1), r.GetString(2), r.GetString(3), r.GetString(4)), World.Ct);
        Assert.Equal(("hub", true, Granter, AiAddress, Granter), Assert.Single(row));              // the hub's key lives with the hub's settings; the row remembers what the connect made
        Assert.Equal(hub.Key, (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Key);  // the hub's origin hands out the hub's one key (decision 416)
        var byHub = (await w.Get<AppConnections>().GetHubAsync(World.Ct))!;                              // the same connection without the origin (decision 580)
        var byOrigin = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        Assert.Equal((byOrigin.Origin, byOrigin.Base, byOrigin.Key), (byHub.Origin, byHub.Base, byHub.Key));
        Assert.Equal(byOrigin.Scopes, byHub.Scopes);

        // nothing is stored in clear: settings, rows, history, log
        var everything = string.Join(' ', await w.ADb.Data.QueryAsync("select value::text from instance_settings", r => r.GetString(0), World.Ct))
            + await w.ADb.ScalarAsync<string>("select string_agg(app_connections::text, ' ') from app_connections") + await w.HistoryAsync(w.ADb) + w.A.Logs.All;
        foreach (var secret in new[] { SignInSecret, AiKey, hub.Key!, World.Q(back, "code"), World.Q(back, "state") }) Assert.DoesNotContain(secret, everything);
        Assert.Contains("scopes=ai,signin signin ai=localhost:5003", await w.HistoryAsync(w.ADb));          // where the AI goes is named in the history
        var shown = await w.A.VisitAsync("/settings/connect?r=ok", w.AAdmin.Who);                                   // ... and on the page: the result and the list
        Assert.Contains("The AI of this app now goes to localhost:5003.", StartAppKit.Plain(shown.Html));
        Assert.Contains("AI: localhost:5003", StartAppKit.Plain(shown.Html));
        Assert.Contains("Sign-in: localhost:5001", StartAppKit.Plain(shown.Html));

        // the connections page names it
        var page = await w.A.VisitAsync("/settings/connect", w.AAdmin.Who);
        Assert.Contains("localhost:5001", page.Html);

        // connecting again replaces the connection (one row per granter)
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        Assert.Equal(1, await w.ConnectionsAsync());
    }

    [Fact]
    public async Task Only_the_rights_that_were_asked_for_are_used_even_when_the_granter_answers_with_more()
    {
        await using var w = await World.CreateAsync();      // the granter's extras always carry a sign-in client and an AI connection
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai"]));
        Assert.Equal(Granter, (await w.Get<HubKeyStore>().GetAsync(World.Ct)).Url);
        Assert.Equal(AiAddress, (await w.Get<HubKeyStore>().GetAiAsync(World.Ct)).Url);
        Assert.Equal("", await w.StoredAsync("hub.url"));
        Assert.Equal("", await w.StoredAsync("hub.client_id"));
        Assert.Equal("", await w.StoredAsync("hub.secret"));
        Assert.Null((await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Url);
        Assert.Null((await w.ADb.ScalarAsync<string>("select signin_issuer from app_connections")));

        // and the other way round: only the sign-in asked for, the AI of the answer is not taken
        await using var v = await World.CreateAsync();
        Assert.Equal("ok", await v.ConnectAsync("hub", ["signin"]));
        Assert.Equal(Granter, (await v.Get<HubSettingsStore>().GetAsync(World.Ct)).Url);
        Assert.Equal("", await v.StoredAsync("ai.api_url"));
        Assert.False((await v.Get<HubKeyStore>().GetAiAsync(World.Ct)).Own);
    }

    [Fact]
    public async Task A_sign_in_client_of_another_issuer_than_the_base_is_not_used_and_nothing_is_stored()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("hub");
        var back = await w.AllowAsync(consent, "ai", "signin");
        w.Net.Fake = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"appId":"x","scopes":["ai","signin"],"key":"cak_0123456789abcdefghijklmnopqr","base":"{{{Granter}}}","signin":{"issuer":"http://localhost:5009","clientId":"c","clientSecret":"secret-0000"}}""", Encoding.UTF8, "application/json"),
        };
        Assert.Equal("bad_answer", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Equal("", await w.StoredAsync("hub.url"));
        Assert.Contains("connect.link.failed", await w.HistoryAsync(w.ADb));
    }

    // ---- the start ----

    [Fact]
    public async Task The_start_asks_Really_keeps_what_was_typed_and_a_refused_start_costs_no_press()
    {
        await using var w = await World.CreateAsync();
        var page = await w.A.VisitAsync("/settings/connect", w.AAdmin.Who);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        Assert.DoesNotContain("Confirm that it is you first.", StartAppKit.Plain(page.Html));
        Assert.Contains("name=\"_confirms\" value=\"connect.ask\"", page.Html);          // the button of the form is the confirmation (decision 465)
        // a form that does not name the purpose: the same page answers "Really?" (no redirect, no confirm page), nothing is made, and what was typed is in the form of the question
        var (response, html) = await w.A.SendFormAsync("/settings/connect", w.AAdmin.Who, ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_ai", "1"));
        Assert.True(StartAppKit.IsReally(response, html), html);
        Assert.Null(response.Headers.Location);
        Assert.DoesNotContain("/confirm", html);
        Assert.Contains($"value=\"{Granter}\"", html);
        Assert.Equal(0, await w.AsksAsync());
        Assert.Equal(0, await w.PressesAsync("connect.ask"));
        // its button runs the start at once: the page goes on to the granter
        var (pressed, pressedHtml) = await w.A.PressReallyAsync(w.AAdmin.Who, html);
        Assert.Equal(5001, World.GoneOn(pressed, pressedHtml).Port);
        Assert.Equal(1, await w.AsksAsync());
        Assert.Equal(1, await w.PressesAsync("connect.ask"));
        // a wrong input is told at its field and never asks "Really?" (the press is given back: no history line)
        var bad = new (string, (string, string)[], string)[]
        {
            ("address", [("kind", "hub"), ("granter", "http://example.com"), ("want_ai", "1")], "must start with https://"),
            ("no address", [("kind", "hub"), ("granter", ""), ("want_ai", "1")], "must start with https://"),
            ("a name that only ends in localhost", [("kind", "hub"), ("granter", "http://" + "foo.localhost:5001"), ("want_ai", "1")], "must start with https://"),
            ("path", [("kind", "hub"), ("granter", Granter + "/path"), ("want_ai", "1")], "must start with https://"),
            ("another scheme", [("kind", "app"), ("granter", "ftp://localhost:5001"), ("scopes", "demo.read")], "must start with https://"),
            ("nothing asked of the hub", [("kind", "hub"), ("granter", Granter)], "at least one right"),
            ("no scopes", [("kind", "app"), ("granter", Granter), ("scopes", "")], "one to ten rights"),
            ("scope with a space inside a name", [("kind", "app"), ("granter", Granter), ("scopes", "good bad!")], "one to ten rights"),
            ("eleven scopes", [("kind", "app"), ("granter", Granter), ("scopes", string.Join(",", Enumerable.Range(0, 11).Select(i => "s" + i)))], "one to ten rights"),
            ("a kind nobody knows", [("kind", "other"), ("granter", Granter), ("scopes", "demo.read")], "centre or another app"),
            ("this app itself", [("kind", "app"), ("granter", Asker), ("scopes", "demo.read")], "this app itself"),
        };
        foreach (var (name, fields, words) in bad)
        {
            var (r, badHtml) = await w.PressAsync("/settings/connect", "connect.ask", [("do", "start"), .. fields]);
            Assert.True(r.StatusCode == HttpStatusCode.UnprocessableEntity, $"{name}: {(int)r.StatusCode}");
            Assert.False(StartAppKit.IsReally(r, badHtml), name);
            Assert.Contains(words, StartAppKit.Plain(badHtml));
            Assert.Equal(1, await w.AsksAsync());                                               // the one of the press above, nothing new
            Assert.Equal(1, await w.PressesAsync("connect.ask"));
        }
        // this app reached over plain http from a host that is not this machine cannot ask: the granter would send its code to an address that is not secure
        w.A.UseOrigin("http://asker.example");
        var (plain, plainHtml) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "app"), ("granter", Granter), ("scopes", "demo.read"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, plain.StatusCode);
        Assert.Contains("reached over https", StartAppKit.Plain(plainHtml));
        Assert.Equal(1, await w.AsksAsync());
        w.A.UseOrigin(Asker);
        // one start is one press, and a start replaces the open ask of the same person (one open ask each)
        await w.StartAsync("app");
        await w.StartAsync("app");
        Assert.Equal(1, await w.AsksAsync());
        Assert.Equal(3, await w.PressesAsync("connect.ask"));
        // a person without the permission can neither open the page nor start
        var member = await w.A.AddPersonAsync("member", "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.VisitAsync("/settings/connect", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.SendFormAsync("/settings/connect", member, ("do", "start"), ("kind", "app"), ("granter", Granter), ("scopes", "demo.read"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.VisitAsync("/connect/back?code=x&state=y&iss=z", member)).Response.StatusCode);
    }

    // ---- the way back ----

    [Fact]
    public async Task A_visit_from_another_site_is_bounced_once_so_the_session_comes_with_it()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        HttpRequestMessage Visit(string address, string site, string? token = null)
        {
            var req = w.A.Get(address, token);
            req.Headers.Add("Sec-Fetch-Site", site);
            return req;
        }
        // the granter sends the browser here from another site: SameSite=Strict withholds the cookie, so a page of ours goes on to the same address from our own site
        var first = await w.A.Client.SendAsync(Visit(back.PathAndQuery, "cross-site"), World.Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var gone = World.GoneOn(first, await first.Content.ReadAsStringAsync(World.Ct));
        Assert.Equal(back.PathAndQuery + "&_bounced=1", gone.PathAndQuery);
        Assert.Empty(w.Net.Sent);                                         // nothing was exchanged by a visit that has no session
        Assert.Equal(1, await w.AsksAsync());
        // the second visit carries the cookie: the connect is made
        var second = await w.A.Client.SendAsync(Visit(gone.PathAndQuery, "same-origin", w.AAdmin.Token), World.Ct);
        Assert.Equal(HttpStatusCode.SeeOther, second.StatusCode);
        Assert.Equal("/settings/connect?r=ok", StartAppKit.Location(second));
        Assert.Equal(1, await w.ConnectionsAsync());
    }

    [Fact]
    public async Task A_state_that_is_not_the_one_of_the_ask_uses_nothing_up_and_a_state_works_only_once()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        // a wrong, a missing, a given-twice and a malformed state: the ask is not found, nothing is exchanged, and the real one is still there
        foreach (var path in new[]
        {
            World.Rebuilt(back, ("state", new string('x', 43))), World.Rebuilt(back, ("state", null)), World.Rebuilt(back, ("state", "short")), back.PathAndQuery + "&state=" + new string('y', 43),
            World.Rebuilt(back, ("state", ConnectRules.Hash(World.Q(back, "state")))),
        })
            Assert.Equal("expired", await w.OutcomeAsync(path));
        Assert.Empty(w.Net.Sent);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(1, await w.AsksAsync());
        // the person's other session (another device) cannot use the state of this one
        var other = await w.A.AddDeviceAsync(w.AAdmin.Id);
        Assert.Equal("expired", await w.OutcomeAsync(back.PathAndQuery, other));
        Assert.Equal(1, await w.AsksAsync());
        Assert.Empty(w.Net.Sent);
        // the right one works, once
        Assert.Equal("ok", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal("expired", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Single(w.Net.Sent);
        Assert.Contains("connect.link.failed", await w.HistoryAsync(w.ADb));
    }

    [Fact]
    public async Task A_state_lives_ten_minutes()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        w.A.Accounts.Clock.Advance(AppConnectionStore.AskLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("expired", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Empty(w.Net.Sent);
        Assert.Equal(0, await w.ConnectionsAsync());
        // and just inside the ten minutes it still works
        var again = await w.StartAsync("app");
        var back2 = await w.AllowAsync(again, "demo.read");
        w.A.Accounts.Clock.Advance(AppConnectionStore.AskLifetime - TimeSpan.FromSeconds(5));
        Assert.Equal("ok", await w.OutcomeAsync(back2.PathAndQuery));
        Assert.Equal(TimeSpan.FromMinutes(10), AppConnectionStore.AskLifetime);
    }

    [Fact]
    public async Task An_answer_from_another_issuer_is_refused_before_any_code_is_given_away()
    {
        await using var w = await World.CreateAsync();
        // the mix-up (RFC 9207): the person was sent to one granter, the answer says another; also a missing, a given-twice, a longer and a differently written issuer
        foreach (var bad in new string?[] { "http://localhost:5009", null, Granter + "/", "HTTP://LOCALHOST:5001", "http://localhost:5001/x", "" })
        {
            var consent = await w.StartAsync("app");
            var back = await w.AllowAsync(consent, "demo.read");
            Assert.Equal("mixup", await w.OutcomeAsync(World.Rebuilt(back, ("iss", bad))));
            Assert.Empty(w.Net.Sent);                                       // the code never left this server
            Assert.Equal(0, await w.AsksAsync());                           // the ask is used up all the same: the person starts again
            Assert.Equal(0, await w.ConnectionsAsync());
        }
        var twice = await w.StartAsync("app");
        var backTwice = await w.AllowAsync(twice, "demo.read");
        Assert.Equal("mixup", await w.OutcomeAsync(backTwice.PathAndQuery + "&iss=http://localhost:5009"));
        Assert.Empty(w.Net.Sent);
        // the same answer with the right issuer after the mix-up finds no ask any more
        Assert.Equal("expired", await w.OutcomeAsync(backTwice.PathAndQuery));
        Assert.Contains("issuer differs", await w.HistoryAsync(w.ADb));
        Assert.DoesNotContain("localhost:5009", await w.HistoryAsync(w.ADb));      // what the other side said is not written down
    }

    [Fact]
    public async Task A_denial_is_a_word_and_nothing_is_stored_and_the_answer_must_still_come_from_the_right_granter()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var denied = await w.DenyAsync(consent);
        Assert.Equal("access_denied", World.Q(denied, "error"));
        var (response, _) = await w.BackAsync(denied.PathAndQuery);
        Assert.Equal("/settings/connect?r=denied", StartAppKit.Location(response));
        Assert.Empty(w.Net.Sent);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.AsksAsync());
        var page = await w.A.VisitAsync("/settings/connect?r=denied", w.AAdmin.Who);
        Assert.Contains("was not allowed to connect", StartAppKit.Plain(page.Html));
        Assert.Contains("denied", await w.HistoryAsync(w.ADb));
        // a "denial" from another issuer is a mix-up, and an error that is not access_denied is the other app's refusal, in words of ours
        var c2 = await w.StartAsync("app");
        var d2 = await w.DenyAsync(c2);
        Assert.Equal("mixup", await w.OutcomeAsync(World.Rebuilt(d2, ("iss", "http://localhost:5009"))));
        var c3 = await w.StartAsync("app");
        var d3 = await w.DenyAsync(c3);
        Assert.Equal("granter_error", await w.OutcomeAsync(World.Rebuilt(d3, ("error", "server_error"))));
        Assert.Empty(w.Net.Sent);
    }

    [Fact]
    public async Task A_code_the_granter_refuses_is_invalid_grant_in_words_with_a_way_to_start_again()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        Assert.Equal("invalid_grant", await w.OutcomeAsync(World.Rebuilt(back, ("code", new string('z', 43)))));
        Assert.Single(w.Net.Sent);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.AsksAsync());
        var page = await w.A.VisitAsync("/settings/connect?r=invalid_grant", w.AAdmin.Who);
        var words = StartAppKit.Plain(page.Html);
        Assert.Contains("This link has expired, please connect again.", words);
        Assert.Contains("name=\"do\" value=\"start\"", page.Html);          // the button to start again is on the page
        Assert.Contains("invalid_grant", await w.HistoryAsync(w.ADb));
        // a code of the right shape for nobody; the code that is not of the shape at all never leaves
        w.Net.Sent.Clear();
        var c2 = await w.StartAsync("app");
        var b2 = await w.AllowAsync(c2, "demo.read");
        Assert.Equal("invalid", await w.OutcomeAsync(World.Rebuilt(b2, ("code", "short"))));
        Assert.Empty(w.Net.Sent);
    }

    [Fact]
    public async Task The_answer_must_arrive_at_the_address_the_ask_began_at()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        // the same session cookie reaches this app under another origin (another port, as another name would): not the place the return address names
        w.A.UseOrigin("http://localhost:5009");
        Assert.Equal("origin", await w.OutcomeAsync(back.PathAndQuery));
        w.A.UseOrigin(Asker);
        Assert.Empty(w.Net.Sent);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(0, await w.AsksAsync());
        Assert.Contains("back at another address", await w.HistoryAsync(w.ADb));
    }

    [Fact]
    public async Task What_the_granter_says_when_it_fails_is_shown_in_the_words_of_the_page_and_nothing_is_stored()
    {
        await using var w = await World.CreateAsync();
        const string Evil = "<script>alert(1)</script> SECRET-TEXT-OF-THE-GRANTER";
        HttpResponseMessage Error(HttpStatusCode status, string code, int? retry = null)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent($$$"""{"error":{"code":"{{{code}}}","message":"{{{Evil.Replace("\"", "'")}}}"}}""", Encoding.UTF8, "application/json") };
            if (retry is { } seconds) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            return response;
        }
        var cases = new (string Word, Func<HttpRequestMessage, HttpResponseMessage> Fake, string Words)[]
        {
            ("invalid_grant", _ => Error(HttpStatusCode.BadRequest, "invalid_grant"), "This link has expired, please connect again."),
            ("invalid_request", _ => Error(HttpStatusCode.BadRequest, "invalid_request"), "did not understand the request"),
            ("rate_limited", _ => Error(HttpStatusCode.TooManyRequests, "rate_limited", 30), "asks to wait"),
            ("granter_error", _ => Error(HttpStatusCode.InternalServerError, "boom"), "The other app refused."),
            ("granter_error", _ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent(Evil) }, "The other app refused."),
            ("granter_error", _ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.example/") } }, "The other app refused."),
            ("bad_answer", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Evil) }, "is not valid"),
            ("bad_answer", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"appId\":\"a\",\"scopes\":[],\"key\":\"short\",\"base\":\"" + Granter + "\"}") }, "is not valid"),
            ("unreachable", _ => throw new HttpRequestException("refused", null, null), "could not be reached"),
        };
        foreach (var (word, fake, words) in cases)
        {
            w.Net.Fake = fake;
            var consent = await w.StartAsync("app");
            var back = await w.AllowAsync(consent, "demo.read");
            Assert.Equal(word, await w.OutcomeAsync(back.PathAndQuery));
            var page = await w.A.VisitAsync("/settings/connect?r=" + word, w.AAdmin.Who);
            Assert.Contains(words, StartAppKit.Plain(page.Html));
            Assert.DoesNotContain("SECRET-TEXT", page.Html);
            Assert.DoesNotContain("<script>alert", page.Html);
            Assert.Equal(0, await w.ConnectionsAsync());
            Assert.Equal(0, await w.AsksAsync());
            Assert.DoesNotContain("SECRET-TEXT", await w.HistoryAsync(w.ADb));
        }
        // a word that is not on the list is not shown: the page shows nothing of it
        var unknown = await w.A.VisitAsync("/settings/connect?r=%3Cscript%3E", w.AAdmin.Who);
        Assert.DoesNotContain("<script>", unknown.Html);
        Assert.DoesNotContain("class=\"notice", unknown.Html.Split("<main")[1].Split("id=\"f-")[0]);
        // every word has a text in both languages
        var texts = w.A.App.Services.GetRequiredService<Base.Ui.TextCatalog>();
        foreach (var language in new[] { "de", "en" })
            foreach (var word in ConnectOutcome.All) Assert.True(texts.For(language).Has("linkto.r." + word), $"{language} linkto.r.{word}");
    }

    [Fact]
    public async Task The_button_of_the_start_form_is_the_confirmation_one_press_starts_the_connect()
    {
        await using var w = await World.CreateAsync();
        var (response, html) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_ai", "1"));
        Assert.False(StartAppKit.IsReally(response, html));                             // no question: the page goes on to the granter
        Assert.Equal(1, await w.AsksAsync());
        Assert.Equal(1, await w.PressesAsync("connect.ask"));
        // a press of another purpose does not confirm this step: the question again, nothing started
        var (other, otherHtml) = await w.PressAsync("/settings/connect", "people.delete", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_ai", "1"));
        Assert.True(StartAppKit.IsReally(other, otherHtml));
        Assert.Equal(1, await w.PressesAsync("connect.ask"));
    }

    [Fact]
    public async Task The_buttons_of_unlink_and_forget_are_the_confirmation_of_their_own_step_in_one_press()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("app"));
        var id = await w.ConnectionIdAsync();
        var question = await w.A.VisitAsync($"/settings/connect/{id}/unlink", w.AAdmin.Who);
        Assert.Contains("name=\"_confirms\" value=\"connect.unlink\"", question.Html);
        var (done, _) = await w.PressAsync($"/settings/connect/{id}/unlink", "connect.unlink");
        Assert.Equal("/settings/connect", StartAppKit.Location(done));
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Contains("stepup.confirmed | boss | connect.unlink", await w.HistoryAsync(w.ADb));

        Assert.Equal("ok", await w.ConnectAsync("app"));
        var forget = await w.A.VisitAsync($"/settings/connect/{await w.ConnectionIdAsync()}/forget", w.AAdmin.Who);
        Assert.Contains("name=\"_confirms\" value=\"connect.unlink\"", forget.Html);
        var (forgot, _) = await w.PressAsync($"/settings/connect/{await w.ConnectionIdAsync()}/forget", "connect.unlink");
        Assert.Equal("/settings/connect", StartAppKit.Location(forgot));
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(2, await w.PressesAsync("connect.unlink"));
    }

    // ---- unlink ----

    [Fact]
    public async Task Unlinking_tells_the_granter_with_the_key_forgets_it_here_and_runs_on_the_press_alone()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("app"));
        var id = await w.ConnectionIdAsync();
        var key = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Key;
        w.Net.Sent.Clear();
        var address = $"/settings/connect/{id}/unlink";
        // the question names the connection; a post that does not name the purpose is answered with "Really?" and nothing happens, here or there
        var question = await w.A.VisitAsync(address, w.AAdmin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("localhost:5001", question.Html);
        var (unpressed, unpressedHtml) = await w.A.SendFormAsync(address, w.AAdmin.Who);
        Assert.True(StartAppKit.IsReally(unpressed, unpressedHtml), unpressedHtml);
        Assert.Null(unpressed.Headers.Location);
        Assert.Empty(w.Net.Sent);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(0, await w.PressesAsync("connect.unlink"));
        // the press: the granter is told with the key as Bearer (and nowhere else), the key is taken back there, forgotten here, the press is counted once
        var (done, _) = await w.PressAsync(address, "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("/settings/connect", StartAppKit.Location(done));
        var sent = Assert.Single(w.Net.Sent);
        Assert.Equal(HttpMethod.Delete, sent.Method);
        Assert.Equal(Granter + "/api/connect/me", sent.Url);
        Assert.Equal("Bearer " + key, sent.Auth);
        Assert.Equal("", sent.Body);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Null(await w.Get<AppConnections>().GetAsync(Granter, World.Ct));
        Assert.Equal(1, await w.PressesAsync("connect.unlink"));
        Assert.Equal(1, await w.GDb.ScalarAsync<long>("select count(*) from connected_apps where key_hash is null and revoked_at is not null"));
        Assert.Contains("connect.link.unlink | boss | app http://localhost:5001 remote=revoked", await w.HistoryAsync(w.ADb));
        Assert.Contains("connect.unlink", await w.HistoryAsync(w.GDb));
        Assert.DoesNotContain(key, await w.HistoryAsync(w.ADb));
        // it is gone: a second try finds nothing and does nothing
        var (again, _) = await w.PressAsync(address, "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, again.StatusCode);
        Assert.Single(w.Net.Sent);
        // a person without the permission cannot unlink
        var member = await w.A.AddPersonAsync("member", "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.SendFormAsync(address, member)).Response.StatusCode);
    }

    [Fact]
    public async Task Unlinking_the_hub_takes_back_what_the_connect_made_and_leaves_what_the_administrator_changed_by_hand()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub"));
        var id = await w.ConnectionIdAsync();
        // the sign-in client was pointed elsewhere by hand since: the connect did not make that one, so it stays
        await w.ADb.ExecAsync("update instance_settings set value = '\"https://other.example\"'::jsonb where key = 'hub.url'");
        var question = await w.A.VisitAsync($"/settings/connect/{id}/unlink", w.AAdmin.Who);
        Assert.Contains("sign-in client of the centre is removed", StartAppKit.Plain(question.Html));
        var (done, _) = await w.PressAsync($"/settings/connect/{id}/unlink", "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Equal("", await w.StoredAsync("ai.api_url"));
        Assert.Equal("", await w.StoredAsync("ai.app_key"));
        Assert.Equal("\"https://other.example\"", await w.StoredAsync("hub.url"));
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Contains("forgot=key,ai", await w.HistoryAsync(w.ADb));
        Assert.Equal(1, await w.GDb.ScalarAsync<long>("select count(*) from connected_apps where key_hash is null"));
        // and the whole of it when nothing was touched: the sign-in client goes too
        await using var v = await World.CreateAsync();
        Assert.Equal("ok", await v.ConnectAsync("hub"));
        await v.PressAsync($"/settings/connect/{await v.ConnectionIdAsync()}/unlink", "connect.unlink");
        Assert.Equal("", await v.StoredAsync("hub.url"));
        Assert.Equal("", await v.StoredAsync("hub.client_id"));
        Assert.Equal("", await v.StoredAsync("hub.secret"));
        Assert.Contains("forgot=key,signin,ai", await v.HistoryAsync(v.ADb));
    }

    [Fact]
    public async Task A_granter_that_cannot_be_told_leaves_everything_and_offers_to_forget_on_purpose_and_a_key_it_no_longer_knows_is_enough()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("app"));
        var id = await w.ConnectionIdAsync();
        var address = $"/settings/connect/{id}/unlink";
        w.Net.Fake = _ => throw new HttpRequestException("refused", null, null);
        var (failed, html) = await w.PressAsync(address, "connect.unlink");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
        var words = StartAppKit.Plain(html);
        Assert.Contains("The other app could not be reached.", words);
        Assert.Contains("nothing was forgotten", words);
        Assert.Contains($"/settings/connect/{id}/forget", html);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.NotNull(await w.Get<AppConnections>().GetAsync(Granter, World.Ct));
        Assert.False(StartAppKit.IsReally(failed, html));                          // a failure is told in words, not asked again
        Assert.Equal(0, await w.PressesAsync("connect.unlink"));                   // the press counts only for what was done
        // forget on purpose: the other side is not told and says so in the history
        var question = await w.A.VisitAsync($"/settings/connect/{id}/forget", w.AAdmin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("not told", StartAppKit.Plain(question.Html));
        var (forgot, _) = await w.PressAsync($"/settings/connect/{id}/forget", "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, forgot.StatusCode);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal(1, await w.PressesAsync("connect.unlink"));
        Assert.Contains("remote=skipped", await w.HistoryAsync(w.ADb));
        Assert.Equal(1, await w.GDb.ScalarAsync<long>("select count(*) from connected_apps where key_hash is not null"));   // the granter was never told
        // a key the granter took back already (it answers invalid_key): done, forgotten here
        w.Net.Fake = null;
        Assert.Equal("ok", await w.ConnectAsync("app"));
        await w.GDb.ExecAsync("update connected_apps set key_hash = null, revoked_at = now()");
        var (gone, _) = await w.PressAsync($"/settings/connect/{await w.ConnectionIdAsync()}/unlink", "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Contains("remote=gone", await w.HistoryAsync(w.ADb));
        // forget asks "Really?" too: a post without the press changes nothing
        Assert.Equal("ok", await w.ConnectAsync("app"));
        var (unpressed, unpressedHtml) = await w.A.SendFormAsync($"/settings/connect/{await w.ConnectionIdAsync()}/forget", w.AAdmin.Who);
        Assert.True(StartAppKit.IsReally(unpressed, unpressedHtml), unpressedHtml);
        Assert.Equal(1, await w.ConnectionsAsync());
    }


    // ---- the review of the asking half ----

    private static HttpResponseMessage Answer(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string AnswerJson(string baseUrl = Granter, string scopes = "[\"demo.read\"]", string signin = "null", string? extra = null) =>
        "{\"appId\":\"x\",\"scopes\":" + scopes + ",\"key\":\"cak_0123456789abcdefghijklmnopqr\",\"base\":\"" + baseUrl + "\",\"signin\":" + signin + (extra is null ? "" : "," + extra) + "}";

    private static string SignIn(string issuer) => "{\"issuer\":\"" + issuer + "\",\"clientId\":\"c\",\"clientSecret\":\"secret-0000\"}";

    [Fact]
    public async Task M1_the_base_the_sign_in_issuer_and_the_ai_must_be_where_the_person_looked_and_the_ai_host_is_named()
    {
        await using var w = await World.CreateAsync();
        // the answer names another base than the granter the person typed: for the hub and for another app nothing is stored
        foreach (var kind in new[] { "hub", "app" })
        {
            var consent = await w.StartAsync(kind, want: kind == "hub" ? ["ai"] : null);
            var back = await w.AllowAsync(consent, kind == "hub" ? "ai" : "demo.read");
            w.Net.Fake = _ => Answer(AnswerJson("http://localhost:5009", kind == "hub" ? "[\"ai\"]" : "[\"demo.read\"]"));
            Assert.Equal("bad_answer", await w.OutcomeAsync(back.PathAndQuery));
            Assert.Equal(0, await w.ConnectionsAsync());
            Assert.Equal("", await w.StoredAsync("hub.api_url"));
            Assert.Equal("", await w.StoredAsync("hub.app_key"));
            Assert.Null(await w.Get<AppConnections>().GetAsync("http://localhost:5009", World.Ct));
            Assert.Null(await w.Get<AppConnections>().GetAsync(Granter, World.Ct));
            Assert.Contains("base is not the granter", await w.HistoryAsync(w.ADb));
        }
        // the sign-in client of another origin than the granter (also than the base that is right) is not used
        var c2 = await w.StartAsync("hub");
        var b2 = await w.AllowAsync(c2, "ai", "signin");
        w.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"ai\",\"signin\"]", signin: SignIn("http://localhost:5009")));
        Assert.Equal("bad_answer", await w.OutcomeAsync(b2.PathAndQuery));
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        // the AI may live at another origin (the system app), but only when it was asked for AND granted, and it must pass the same address guard
        w.Net.Fake = null;
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        var ai = await w.Get<HubKeyStore>().GetAiAsync(World.Ct);
        Assert.Equal(AiAddress, ai.Url);
        Assert.NotEqual(Granter, ai.Url);
        // granted without the ai scope: an AI connection in the answer is not taken (the sign-in is)
        await using var v = await World.CreateAsync();
        var c3 = await v.StartAsync("hub");
        var b3 = await v.AllowAsync(c3, "ai", "signin");
        v.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"signin\"]", signin: SignIn(Granter), extra: "\"ai\":{\"base\":\"" + AiAddress + "\",\"key\":\"" + AiKey + "\"}"));
        Assert.Equal("ok", await v.OutcomeAsync(b3.PathAndQuery));
        Assert.Equal("", await v.StoredAsync("ai.api_url"));
        Assert.Equal(Granter, (await v.Get<HubSettingsStore>().GetAsync(World.Ct)).Url);
        Assert.Null(await v.ADb.ScalarAsync<string>("select ai_base from app_connections"));
    }

    [Fact]
    public async Task L1_what_is_stored_is_written_in_one_transaction_so_a_failure_halfway_leaves_nothing_and_the_next_connect_makes_a_fresh_key()
    {
        await using var w = await World.CreateAsync();
        // the sign-in client cannot be written (a trigger refuses it), after the key was made at the granter: the person sees an error, NOTHING is stored (the row, the hub's key and the AI are one transaction), the history says so
        await w.ADb.ExecAsync("create function refuse_client() returns trigger language plpgsql as $$ begin raise exception 'refused'; end $$");
        await w.ADb.ExecAsync("create trigger refuse_client before insert or update on instance_settings for each row when (new.key = 'hub.client_id') execute function refuse_client()");
        var consent = await w.StartAsync("hub");
        var back = await w.AllowAsync(consent, "ai", "signin");
        var (response, _) = await w.BackAsync(back.PathAndQuery);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Equal("", await w.StoredAsync("ai.app_key"));
        Assert.Contains("storing failed; nothing was stored", await w.HistoryAsync(w.ADb));
        await w.ADb.ExecAsync("drop trigger refuse_client on instance_settings");
        // the granter holds a key nobody here has; connecting again sends no marker and no key (this app holds none), so the granter makes a fresh one and the orphan stops
        var orphan = await w.GDb.ScalarAsync<string>("select key_hash from connected_apps");
        var again = await w.StartAsync("hub");
        Assert.Equal("ok", await w.OutcomeAsync((await w.AllowAsync(again, "ai", "signin")).PathAndQuery));
        Assert.Null(w.Net.Sent.Last().Auth);
        Assert.DoesNotContain("keyKeep", w.Net.Sent.Last().Body);
        Assert.NotEqual(orphan, await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"));
        // unlinking cleans up: the granter takes the key back and everything here goes
        var (done, _) = await w.PressAsync($"/settings/connect/{await w.ConnectionIdAsync()}/unlink", "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Contains("remote=revoked forgot=key,signin,ai", await w.HistoryAsync(w.ADb));
    }

    [Fact]
    public async Task L2_the_rights_kept_are_what_was_asked_and_granted_and_the_sign_in_and_ai_need_their_scope()
    {
        await using var w = await World.CreateAsync();
        var consent = await w.StartAsync("app");
        var back = await w.AllowAsync(consent, "demo.read");
        w.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"demo.read\",\"admin.all\",\"other\"]"));
        Assert.Equal("ok", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal(["demo.read"], (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Scopes);
        Assert.Contains("scopes=demo.read", await w.HistoryAsync(w.ADb));
        Assert.DoesNotContain("admin.all", await w.HistoryAsync(w.ADb));
        // nothing that was asked is granted: the answer is not used
        var c2 = await w.StartAsync("app");
        var b2 = await w.AllowAsync(c2, "demo.read");
        w.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"admin.all\"]"));
        Assert.Equal("bad_answer", await w.OutcomeAsync(b2.PathAndQuery));
        Assert.Contains("none of the asked rights granted", await w.HistoryAsync(w.ADb));
        // the hub's answer carries a sign-in client but its scopes do not name signin: it is not stored (the key is)
        await using var v = await World.CreateAsync();
        var c3 = await v.StartAsync("hub");
        var b3 = await v.AllowAsync(c3, "ai", "signin");
        v.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"ai\"]", signin: SignIn(Granter)));
        Assert.Equal("ok", await v.OutcomeAsync(b3.PathAndQuery));
        Assert.Equal(Granter, (await v.Get<HubKeyStore>().GetAsync(World.Ct)).Url);
        Assert.Equal("", await v.StoredAsync("hub.url"));
        Assert.Equal(["ai"], await v.ADb.ScalarAsync<string[]>("select scopes from app_connections"));
    }

    private sealed class Hang : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Fixed(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }

    [Fact]
    public async Task L3_and_L4_the_whole_call_is_bound_by_a_time_limit_and_a_cancelled_call_is_an_error_word_not_an_exception()
    {
        // a granter that sends the headers and then nothing: the call ends at the limit with the word for "cannot be reached"
        using var slow = new ConnectClient(new Fixed((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Hang()) })), TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;
        var late = await slow.ExchangeAsync(Granter, new string('c', 43), new string('v', 43), Asker + "/connect/back", World.Ct);
        Assert.Equal("connect.unreachable", late.Error!.Code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.Equal("connect.unreachable", (await slow.UnlinkAsync(Granter, "cak_0123456789abcdefghijklmnopqr", World.Ct)).Error!.Code);
        // a call that is cancelled (the browser went away) or a handler that throws a plain cancellation: the same word, no exception
        using var cancelled = new ConnectClient(new Fixed((_, _) => throw new OperationCanceledException()));
        Assert.Equal("connect.unreachable", (await cancelled.ExchangeAsync(Granter, "c", "v", Asker + "/connect/back", World.Ct)).Error!.Code);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        using var inMemory = new ConnectClient(new Fixed(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(); }));
        Assert.Equal("connect.unreachable", (await inMemory.UnlinkAsync(Granter, "cak_0123456789abcdefghijklmnopqr", gone.Token)).Error!.Code);
    }

    [Fact]
    public async Task L5_another_hub_is_refused_until_the_old_one_is_unlinked_and_the_same_hub_again_keeps_the_key_and_what_it_made()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        // at the start: another hub is told at the field, and no press is counted
        var started = await w.PressesAsync("connect.ask");
        var (refused, html) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", "http://localhost:5009"), ("want_ai", "1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Unlink it first", StartAppKit.Plain(html));
        Assert.Equal(started, await w.PressesAsync("connect.ask"));
        Assert.Equal(0, await w.AsksAsync());
        // the same hub again is fine and KEEPS the key (decision 369); asked for the sign-in only, the AI connection the earlier connect made stays (a reconnect never takes a right away), and so does the sign-in client
        var oldKey = ConnectRules.Hash((await w.Get<HubKeyStore>().GetAsync(World.Ct)).Key!);
        Assert.Equal("ok", await w.ConnectAsync("hub", ["signin"]));
        Assert.Equal(oldKey, ConnectRules.Hash((await w.Get<HubKeyStore>().GetAsync(World.Ct)).Key!));
        Assert.Equal(AiAddress, (await w.Get<HubKeyStore>().GetAiAsync(World.Ct)).Url);
        Assert.Equal(AiKey, (await w.Get<HubKeyStore>().GetAiAsync(World.Ct)).Key);
        Assert.Equal(Granter, (await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Url);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(AiAddress, await w.ADb.ScalarAsync<string>("select ai_base from app_connections"));
        Assert.Equal("ai,signin", await w.ADb.ScalarAsync<string>("select array_to_string(scopes, ',') from app_connections"));
        Assert.Equal(Granter, await w.ADb.ScalarAsync<string>("select signin_issuer from app_connections"));          // what the first connect made and is still there is still remembered
        // another hub appearing between the start and the way back: the answer is refused, nothing is stored (the connection of the other hub stays)
        var consent = await w.StartAsync("hub", want: ["ai"]);
        var back = await w.AllowAsync(consent, "ai");
        await w.ADb.ExecAsync("update app_connections set origin = 'http://localhost:5009'");
        var keyBefore = await w.StoredAsync("hub.app_key");
        Assert.Equal("other_hub", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal(keyBefore, await w.StoredAsync("hub.app_key"));
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal("http://localhost:5009", await w.ADb.ScalarAsync<string>("select origin from app_connections"));
        Assert.Contains("another hub is connected", await w.HistoryAsync(w.ADb));
        // a hub address left in the settings by hand counts too
        await w.ADb.ExecAsync("delete from app_connections");
        await w.ADb.ExecAsync("update instance_settings set value = '\"http://localhost:5009\"'::jsonb where key = 'hub.api_url'");
        var (hand, _) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_ai", "1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, hand.StatusCode);
        // another app is not a hub: it can be connected next to the hub
        await w.ADb.ExecAsync("delete from instance_settings where key like 'hub.%'");
        Assert.Equal("ok", await w.ConnectAsync("app"));
    }

    [Fact]
    public async Task L6_unlinking_counts_its_press_only_when_it_was_done_and_forgetting_is_one_transaction_so_a_failure_changes_nothing()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        var id = await w.ConnectionIdAsync();
        // the row cannot be deleted (a trigger refuses it): the settings that go with it are NOT taken, the press is given back, no entry says it happened
        await w.ADb.ExecAsync("create function refuse_delete() returns trigger language plpgsql as $$ begin raise exception 'refused'; return null; end $$");
        await w.ADb.ExecAsync("create trigger refuse_delete before delete on app_connections for each row execute function refuse_delete()");
        var (failed, _) = await w.PressAsync($"/settings/connect/{id}/unlink", "connect.unlink");
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.NotEqual("", await w.StoredAsync("hub.app_key"));
        Assert.NotEqual("", await w.StoredAsync("hub.client_id"));
        Assert.NotEqual("", await w.StoredAsync("ai.app_key"));
        Assert.Equal(0, await w.PressesAsync("connect.unlink"));
        Assert.DoesNotContain("connect.link.unlink", await w.HistoryAsync(w.ADb));
        await w.ADb.ExecAsync("drop trigger refuse_delete on app_connections");
        // the same way without the failure: everything goes together and the press is counted by the unlink itself (the granter already took the key back: gone)
        var (done, _) = await w.PressAsync($"/settings/connect/{id}/unlink", "connect.unlink");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal(1, await w.PressesAsync("connect.unlink"));
        Assert.Equal(0, await w.ConnectionsAsync());
        Assert.Equal("", await w.StoredAsync("hub.app_key"));
        Assert.Equal("", await w.StoredAsync("hub.client_id"));
        Assert.Equal("", await w.StoredAsync("ai.app_key"));
        Assert.Contains("forgot=key,signin,ai", await w.HistoryAsync(w.ADb));
        // one unlink is one press: a second one asks again
        Assert.Equal("ok", await w.ConnectAsync("app"));
        var second = $"/settings/connect/{await w.ConnectionIdAsync()}/unlink";
        var (askAgain, askHtml) = await w.A.SendFormAsync(second, w.AAdmin.Who);
        Assert.True(StartAppKit.IsReally(askAgain, askHtml));
        Assert.Equal(1, await w.PressesAsync("connect.unlink"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PressAsync(second, "connect.unlink")).Response.StatusCode);
        Assert.Equal(2, await w.PressesAsync("connect.unlink"));
    }

    [Fact]
    public async Task L7_forgetting_and_unlinking_take_only_what_still_matches_what_the_connect_stored()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        var id = await w.ConnectionIdAsync();
        // by hand since: another client id at the same address, another AI key at the same address
        await w.ADb.ExecAsync("update instance_settings set value = '\"client-by-hand\"'::jsonb where key = 'hub.client_id'");
        await w.Get<HubKeyStore>().SaveAiAsync(AiAddress, null, "cak_by_hand_0000000000000000", World.Ct);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PressAsync($"/settings/connect/{id}/unlink", "connect.unlink")).Response.StatusCode);
        Assert.Equal("", await w.StoredAsync("hub.api_url"));                              // the hub's key was the connect's own
        Assert.Equal("\"client-by-hand\"", await w.StoredAsync("hub.client_id"));          // the client set by hand stays
        Assert.NotEqual("", await w.StoredAsync("ai.app_key"));                            // so does the AI key set by hand
        Assert.Contains("remote=revoked forgot=key | ", await w.HistoryAsync(w.ADb));
        // a hub key pasted by hand at the same address is not this connect's: it is neither sent to the granter nor removed
        await using var v = await World.CreateAsync();
        Assert.Equal("ok", await v.ConnectAsync("hub", ["ai"]));
        await v.Get<HubKeyStore>().SaveKeyAsync("cak_pasted_by_hand_0000000000", World.Ct);
        v.Net.Sent.Clear();
        Assert.Equal(HttpStatusCode.SeeOther, (await v.PressAsync($"/settings/connect/{await v.ConnectionIdAsync()}/unlink", "connect.unlink")).Response.StatusCode);
        Assert.Empty(v.Net.Sent);
        Assert.NotEqual("", await v.StoredAsync("hub.app_key"));
        Assert.Contains("remote=none", await v.HistoryAsync(v.ADb));
        Assert.Equal(0, await v.ConnectionsAsync());
    }

    // ---- a reconnect keeps the key and adds rights (decision 369) ----

    /// <summary>A hub as JulOS does it: the app key is kept on a reconnect; the AI key (a second key) is sent only when it was made, else <c>{base, keyKept: true}</c>; the sign-in client comes with a new secret every time sign-in is asked.</summary>
    private static ConnectOptions HubThatKeeps(int[]? aiMade = null) => new()
    {
        Scopes = [new("ai", "connect.scope.demo"), new("signin", "connect.scope.demo"), ConnectScope.Tools],
        ExtraFor = (app, made) =>
        {
            var extra = new Dictionary<string, JsonNode?>();
            if (app.Scopes.Contains("signin")) extra["signin"] = new JsonObject { ["issuer"] = Granter, ["clientId"] = "startapp-client", ["clientSecret"] = SignInSecret };
            if (app.Scopes.Contains("ai"))
            {
                if (made) { if (aiMade is not null) aiMade[0]++; extra["ai"] = new JsonObject { ["base"] = AiAddress, ["key"] = AiKey }; }
                else extra["ai"] = new JsonObject { ["base"] = AiAddress, ["keyKept"] = true };
            }
            return extra;
        },
    };

    // ---- one connection to the hub carries all its rights (decision 416, CONTRACT-03) ----

    private static ConnectOptions HubWithVault() => new() { Scopes = [new("ai", "connect.scope.demo"), new("signin", "connect.scope.demo"), new("vault", "connect.scope.demo"), new("demo.read", "connect.scope.demo")], Extra = HubLike().Extra };

    [Fact]
    public async Task H1_a_declared_extra_right_of_the_hub_is_asked_stored_and_the_one_hub_key_carries_it()
    {
        await using var w = await World.CreateAsync(HubWithVault(), ["vault"]);
        // the page shows one tick for it, labelled with the name (the app has no text for it)
        var page = await w.A.VisitAsync("/settings/connect", w.AAdmin.Who);
        Assert.Contains("name=\"want_hub_vault\"", page.Html);
        Assert.Contains(">vault<", page.Html);
        Assert.Null(await w.Get<AppConnections>().GetHubAsync(World.Ct));                              // not connected to a hub yet (decision 580)
        var consent = await w.StartAsync("hub", want: ["signin", "vault"]);
        Assert.Equal("signin,vault,report", World.Q(consent, "want"));
        var back = await w.AllowAsync(consent, "signin", "vault");
        Assert.Equal("ok", await w.OutcomeAsync(back.PathAndQuery));
        var hub = await w.Get<HubKeyStore>().GetAsync(World.Ct);
        var connection = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;               // the hub's origin: the ONE key, with the rights the connect granted
        Assert.Equal(hub.Key, connection.Key);
        Assert.Equal(Granter, connection.Base);
        Assert.Equal(["signin", "vault"], connection.Scopes);
        var hubLink = (await w.Get<AppConnections>().GetHubAsync(World.Ct))!;                            // the address of the connected hub without knowing it (decision 580)
        Assert.Equal((connection.Origin, connection.Base, connection.Key), (hubLink.Origin, hubLink.Base, hubLink.Key));
        Assert.Equal(connection.Scopes, hubLink.Scopes);
        Assert.Equal(await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"), ConnectRules.Hash(connection.Key));
        Assert.NotNull(await w.G.App.Services.GetRequiredService<ConnectedApps>().CheckAsync(connection.Key, "vault", World.Ct));
        Assert.Equal(1, await w.ConnectionsAsync());
        // a key set by hand since is not the connection's: nothing is handed out
        await w.ADb.ExecAsync("delete from instance_settings where key = 'hub.app_key'");
        Assert.Null(await w.Get<AppConnections>().GetAsync(Granter, World.Ct));
        Assert.Null(await w.Get<AppConnections>().GetHubAsync(World.Ct));
    }

    [Fact]
    public async Task H2_a_right_the_app_did_not_declare_is_never_asked_for_the_hub()
    {
        await using var w = await World.CreateAsync(HubWithVault(), ["vault"]);
        // an undeclared name alone: nothing to ask for (the page reads only the declared ticks)
        var (_, html) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_hub_demo.read", "1"));
        Assert.DoesNotMatch(Refresh, html);
        Assert.Equal(0, await w.AsksAsync());
        // an app that declares none has no tick for it either
        await using var plain = await World.CreateAsync(HubWithVault());
        Assert.DoesNotContain("want_hub_", (await plain.A.VisitAsync("/settings/connect", plain.AAdmin.Who)).Html);
        var (r2, h2) = await plain.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_signin", "1"), ("want_hub_vault", "1"));
        Assert.Matches(Refresh, h2);                                                                    // the signin is asked ...
        Assert.DoesNotContain("vault", World.Q(World.GoneOn(r2, h2), "want"));                              // ... and the undeclared vault is not
    }

    [Fact]
    public async Task H3_an_address_is_connected_as_one_kind_only_and_nothing_is_overwritten()
    {
        // an app connection first: a connect as the hub to the same address is refused, the row stays
        await using var w = await World.CreateAsync(HubWithVault(), ["vault"]);
        Assert.Equal("ok", await w.ConnectAsync("app", scopes: "demo.read"));
        var key = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Key;
        var (_, html) = await w.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "hub"), ("granter", Granter), ("want_signin", "1"));
        Assert.DoesNotMatch(Refresh, html);
        Assert.Contains("connected as another app", StartAppKit.Plain(html));
        Assert.Equal(0, await w.AsksAsync());
        Assert.Equal("app", await w.ADb.ScalarAsync<string>("select kind from app_connections"));
        Assert.Equal(key, (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Key);
        // and the other way round: the hub's connection first, an app connect to its address is refused
        await using var v = await World.CreateAsync(HubWithVault(), ["vault"]);
        Assert.Equal("ok", await v.ConnectAsync("hub", ["signin", "vault"]));
        var (_, html2) = await v.PressAsync("/settings/connect", "connect.ask", ("do", "start"), ("kind", "app"), ("granter", Granter), ("scopes", "demo.read"));
        Assert.DoesNotMatch(Refresh, html2);
        Assert.Contains("connected as the hub", StartAppKit.Plain(html2));
        Assert.Equal(0, await v.AsksAsync());
        Assert.Equal("hub", await v.ADb.ScalarAsync<string>("select kind from app_connections"));
        Assert.Equal(["signin", "vault"], (await v.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Scopes);
    }

    [Fact]
    public async Task H4_a_row_of_the_other_kind_that_appears_between_start_and_answer_is_never_overwritten()
    {
        await using var w = await World.CreateAsync(HubWithVault(), ["vault"]);
        var consent = await w.StartAsync("hub", want: ["signin", "vault"]);
        var back = await w.AllowAsync(consent, "signin", "vault");
        // the race: an app connection to the same address is stored before the answer is taken
        await w.ADb.ExecAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, linked_at) values ($1, $2, 'app', 'x', $2, array['demo.read'], now())", Guid.NewGuid(), Granter);
        Assert.Equal("other_kind", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Equal("app", await w.ADb.ScalarAsync<string>("select kind from app_connections"));
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Null((await w.Get<HubKeyStore>().GetAsync(World.Ct)).Key);                                // no key of the hub was stored
        Assert.Equal("", await w.StoredAsync("hub.api_url"));
        // the store itself refuses too: the upsert never changes the kind
        var store = w.Get<AppConnectionStore>();
        await using var tx = await SqlTx.BeginAsync(w.Get<DataSources>().Write, World.Ct);
        Assert.False(await store.SaveAsync(tx, Granter, "hub", "x", Granter, null, ["signin"], null, null, null, null, null, null, null, World.Ct));
        await tx.RollbackAsync();
        Assert.Equal("app", await w.ADb.ScalarAsync<string>("select kind from app_connections"));
    }

    [Fact]
    public async Task H5_a_wrong_list_of_extra_hub_rights_stops_the_start()
    {
        foreach (var bad in new[] { new[] { "ai" }, ["signin"], ["notify"], ["bad name"], [""], ["vault", "vault"], ["a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8"] })
        {
            await using var db = await TestDb.CreateAsync(migrate: false);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await (await StartAppKit.StartAsync(db, options: o => o with { HubScopes = bad })).DisposeAsync());
        }
        await using var ok = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(ok, options: o => o with { HubScopes = ["vault", "hosts", "agent"] });
    }

    [Fact]
    public async Task K1_a_second_connect_for_another_right_keeps_the_one_key_and_both_rights_work_with_it()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = [new("ai", "connect.scope.demo"), ConnectScope.Tools] });
        Assert.Equal("ok", await w.ConnectAsync("app", scopes: "ai"));
        var first = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        Assert.Equal(["ai"], first.Scopes);
        // the second start holds a key for this granter, so it does not ask for a new one
        var consent = await w.StartAsync("app", scopes: "tools");
        Assert.False(QueryHelpers.ParseQuery(consent.Query).ContainsKey("newKey"));
        var back = await w.AllowAsync(consent, "tools");
        // the first exchange held no key and sent no marker; the second holds one and sends the marker and the key as Bearer, to the granter and nowhere else
        Assert.Null(w.Net.Sent[0].Auth);
        Assert.DoesNotContain("keyKeep", w.Net.Sent[0].Body);
        Assert.Equal("ok", await w.OutcomeAsync(back.PathAndQuery));
        var sent = w.Net.Sent[1];
        Assert.Equal(Granter + "/api/connect/token", sent.Url);
        Assert.Equal("Bearer " + first.Key, sent.Auth);
        Assert.Equal("1", JsonDocument.Parse(sent.Body).RootElement.GetProperty("keyKeep").GetString());
        Assert.DoesNotContain(first.Key, sent.Body);
        var second = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        Assert.Equal(first.Key, second.Key);                                              // the same key, kept sealed
        Assert.Equal(["ai", "tools"], second.Scopes);                                      // what it held and what was added
        Assert.Equal(1, await w.ConnectionsAsync());
        // at the granter: one key, one hash, and it opens both rights; the first connect's key was never replaced
        var apps = w.G.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Equal(ConnectRules.Hash(first.Key), await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"));
        Assert.Equal(1, await w.GDb.ScalarAsync<long>("select count(*) from connected_apps"));
        Assert.NotNull(await apps.CheckAsync(first.Key, "ai", World.Ct));
        Assert.NotNull(await apps.CheckAsync(first.Key, "tools", World.Ct));
        Assert.Contains("scopes=ai,tools key kept", await w.HistoryAsync(w.GDb));
        Assert.Contains("scopes=ai,tools key kept", await w.HistoryAsync(w.ADb));
        // the key never went over the wire twice: the answer of the second exchange has keyKept and no key field
        Assert.DoesNotContain(first.Key, await w.HistoryAsync(w.ADb));
        // unlinking takes the one key (and so both rights) back
        Assert.Equal(HttpStatusCode.SeeOther, (await w.PressAsync($"/settings/connect/{await w.ConnectionIdAsync()}/unlink", "connect.unlink")).Response.StatusCode);
        Assert.Null(await apps.CheckAsync(first.Key, "tools", World.Ct));
    }

    [Fact]
    public async Task K2_a_kept_key_this_app_does_not_hold_is_key_missing_and_changes_nothing_and_connecting_again_gets_a_fresh_key()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = [new("ai", "connect.scope.demo"), ConnectScope.Tools] });
        Assert.Equal("ok", await w.ConnectAsync("app", scopes: "ai"));
        var old = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        var consent = await w.StartAsync("app", scopes: "tools");
        var back = await w.AllowAsync(consent, "tools");
        // the key stored here goes between the start and the way back: this app holds none, so it sends no marker and no key; a granter that answers keyKept all the same (a mistake of the granter) points at a key this app does not hold
        await w.ADb.ExecAsync("update app_connections set key_sealed = null");
        w.Net.Fake = _ => Answer("{\"appId\":\"x\",\"scopes\":[\"ai\",\"tools\"],\"keyKept\":true,\"base\":\"" + Granter + "\",\"signin\":null}");
        Assert.Equal("key_missing", await w.OutcomeAsync(back.PathAndQuery));
        Assert.Null(w.Net.Sent.Last().Auth);
        Assert.Equal("ai", await w.ADb.ScalarAsync<string>("select array_to_string(scopes, ',') from app_connections"));            // nothing changed
        Assert.Equal(1, await w.ConnectionsAsync());
        Assert.Equal(0, await w.AsksAsync());
        Assert.Contains("key kept by the granter but not held here", await w.HistoryAsync(w.ADb));
        Assert.DoesNotContain("connect.link.done | boss | app http://localhost:5001 scopes=ai,tools", await w.HistoryAsync(w.ADb));
        // the person reads it in words, in both languages
        var page = await w.A.VisitAsync("/settings/connect?r=key_missing", w.AAdmin.Who);
        Assert.Contains("no longer holds a key", StartAppKit.Plain(page.Html));
        var hans = await w.A.AddRealPersonAsync("hans", "admin", language: "de");
        var german = await w.A.VisitAsync("/settings/connect?r=key_missing", hans.Who, "de");
        Assert.Contains("keinen Schl\u00fcssel", StartAppKit.Plain(german.Html));
        // connecting again: this app holds no key, so it sends neither marker nor key and the real granter makes a fresh one; the old key stops, the rights are the union
        w.Net.Fake = null;
        var again = await w.StartAsync("app", scopes: "tools");
        Assert.Equal("ok", await w.OutcomeAsync((await w.AllowAsync(again, "tools")).PathAndQuery));
        Assert.Null(w.Net.Sent.Last().Auth);
        var now = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        Assert.NotEqual(old.Key, now.Key);
        Assert.Equal(["ai", "tools"], now.Scopes);
        var apps = w.G.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Null(await apps.CheckAsync(old.Key, "ai", World.Ct));
        Assert.NotNull(await apps.CheckAsync(now.Key, "ai", World.Ct));
        Assert.NotNull(await apps.CheckAsync(now.Key, "tools", World.Ct));
    }

    [Fact]
    public async Task K2b_a_key_the_granter_no_longer_knows_is_healed_by_the_next_connect_with_a_fresh_key()
    {
        await using var w = await World.CreateAsync(new ConnectOptions { Scopes = [new("ai", "connect.scope.demo"), ConnectScope.Tools] });
        Assert.Equal("ok", await w.ConnectAsync("app", scopes: "ai"));
        var k1 = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!.Key;
        // the answer of an exchange was lost: the granter made a new key, this app still holds the old one (simulated by changing the key at the granter)
        var k2 = ConnectRules.NewKey();
        await w.GDb.ExecAsync("update connected_apps set key_hash = $1", ConnectRules.Hash(k2));
        var consent = await w.StartAsync("app", scopes: "tools");
        Assert.Equal("ok", await w.OutcomeAsync((await w.AllowAsync(consent, "tools")).PathAndQuery));
        // this app sent the key it holds, the granter saw that it is not live and made a fresh one: no "kept" answer for a key that is dead
        Assert.Equal("Bearer " + k1, w.Net.Sent.Last().Auth);
        var now = (await w.Get<AppConnections>().GetAsync(Granter, World.Ct))!;
        Assert.NotEqual(k1, now.Key);
        Assert.NotEqual(k2, now.Key);
        Assert.Equal(["ai", "tools"], now.Scopes);
        var apps = w.G.App.Services.GetRequiredService<ConnectedApps>();
        Assert.Equal(ConnectRules.Hash(now.Key), await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"));
        Assert.NotNull(await apps.CheckAsync(now.Key, "ai", World.Ct));
        Assert.NotNull(await apps.CheckAsync(now.Key, "tools", World.Ct));
        Assert.Null(await apps.CheckAsync(k1, "ai", World.Ct));
        Assert.Null(await apps.CheckAsync(k2, "ai", World.Ct));
    }

    [Fact]
    public async Task K3_an_answer_that_carries_a_key_replaces_every_copy_in_one_transaction_and_a_failure_replaces_none()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        var hubKeys = w.Get<HubKeyStore>();
        var before = (key: (await hubKeys.GetAsync(World.Ct)).Key!, ai: (await hubKeys.GetAiAsync(World.Ct)).Key!, secret: (await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Secret!, row: await w.ADb.ScalarAsync<string>("select key_hash from app_connections"));
        const string NewHubKey = "cak_0123456789abcdefghijklmnopqr", NewAiKey = "cak_aikey_rotated_000000000";
        // the granter answers with a NEW key, a new AI key and a new sign-in secret; the last of the writes is refused: not one copy of the old keys is replaced
        await w.ADb.ExecAsync("create function refuse_ai() returns trigger language plpgsql as $$ begin raise exception 'refused'; end $$");
        await w.ADb.ExecAsync("create trigger refuse_ai before insert or update on instance_settings for each row when (new.key = 'ai.app_key') execute function refuse_ai()");
        var consent = await w.StartAsync("hub");
        var back = await w.AllowAsync(consent, "ai", "signin");
        w.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"ai\",\"signin\"]", signin: SignIn(Granter), extra: "\"ai\":{\"base\":\"" + AiAddress + "\",\"key\":\"" + NewAiKey + "\"}"));
        Assert.Equal(HttpStatusCode.InternalServerError, (await w.BackAsync(back.PathAndQuery)).Response.StatusCode);
        Assert.Equal(before.key, (await hubKeys.GetAsync(World.Ct)).Key);
        Assert.Equal(before.ai, (await hubKeys.GetAiAsync(World.Ct)).Key);
        Assert.Equal(before.secret, (await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Secret);
        Assert.Equal(before.row, await w.ADb.ScalarAsync<string>("select key_hash from app_connections"));
        Assert.Contains("storing failed; nothing was stored", await w.HistoryAsync(w.ADb));
        await w.ADb.ExecAsync("drop trigger refuse_ai on instance_settings");
        // without the failure every copy is replaced together, and the row remembers the hashes of the new ones
        var consent2 = await w.StartAsync("hub");
        var back2 = await w.AllowAsync(consent2, "ai", "signin");
        Assert.Equal("ok", await w.OutcomeAsync(back2.PathAndQuery));
        Assert.Equal(NewHubKey, (await hubKeys.GetAsync(World.Ct)).Key);
        Assert.Equal(NewAiKey, (await hubKeys.GetAiAsync(World.Ct)).Key);
        Assert.Equal("secret-0000", (await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Secret);
        Assert.Equal(ConnectRules.Hash(NewHubKey), await w.ADb.ScalarAsync<string>("select key_hash from app_connections"));
        Assert.Equal(ConnectRules.Hash(NewAiKey), await w.ADb.ScalarAsync<string>("select ai_key_hash from app_connections"));
        Assert.Equal(1, await w.ConnectionsAsync());
        foreach (var secret in new[] { before.key, before.ai, NewHubKey, NewAiKey }) Assert.DoesNotContain(secret, await w.HistoryAsync(w.ADb));
    }

    [Fact]
    public async Task K4_the_hub_keeps_its_app_key_and_its_ai_key_when_another_right_is_added_and_a_lost_ai_key_gets_fresh_ones()
    {
        var made = new[] { 0 };
        await using var w = await World.CreateAsync(HubThatKeeps(made));
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai"]));
        var hubKeys = w.Get<HubKeyStore>();
        var keyHash = ConnectRules.Hash((await hubKeys.GetAsync(World.Ct)).Key!);
        Assert.Equal(1, made[0]);
        Assert.Equal("", await w.StoredAsync("hub.client_id"));
        // adding the sign-in: the app key is kept, the answer's ai is {base, keyKept} and is not asked for now so it is ignored; the sign-in client is new (the hub sends a new secret when sign-in is asked)
        Assert.Equal("ok", await w.ConnectAsync("hub", ["signin"]));
        Assert.Equal(1, made[0]);
        Assert.Equal(keyHash, ConnectRules.Hash((await hubKeys.GetAsync(World.Ct)).Key!));
        Assert.Equal(keyHash, await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"));
        Assert.Equal(AiKey, (await hubKeys.GetAiAsync(World.Ct)).Key);
        Assert.Equal(SignInSecret, (await w.Get<HubSettingsStore>().GetAsync(World.Ct)).Secret);
        Assert.Equal("ai,signin", await w.ADb.ScalarAsync<string>("select array_to_string(scopes, ',') from app_connections"));
        Assert.Equal(AiAddress, await w.ADb.ScalarAsync<string>("select ai_base from app_connections"));
        // asking for both again keeps everything: the AI answer {base, keyKept} points at the AI key this app holds
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        Assert.Equal(1, made[0]);
        Assert.Equal(keyHash, ConnectRules.Hash((await hubKeys.GetAsync(World.Ct)).Key!));
        Assert.Contains("key kept", await w.HistoryAsync(w.ADb));
        // the AI key here is cleared by hand: a kept AI key could not be completed here, so this app offers no key at all (no marker, no Bearer) and the hub makes fresh keys
        await hubKeys.ClearAiAsync(World.Ct);
        var consent = await w.StartAsync("hub", want: ["ai"]);
        Assert.Equal("ok", await w.OutcomeAsync((await w.AllowAsync(consent, "ai")).PathAndQuery));
        Assert.Null(w.Net.Sent.Last().Auth);                                                  // AI asked and no AI key held: no marker, the hub makes fresh keys
        Assert.Equal(2, made[0]);
        Assert.Equal(AiKey, (await hubKeys.GetAiAsync(World.Ct)).Key);
        Assert.NotEqual(keyHash, await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"));              // the hub made a new app key too
        Assert.Equal(await w.GDb.ScalarAsync<string>("select key_hash from connected_apps"), ConnectRules.Hash((await hubKeys.GetAsync(World.Ct)).Key!));
        // an AI answer {base, keyKept} when this app holds no AI key at all is key_missing and nothing changes (a granter that keeps what this app did not prove it holds)
        var c2 = await w.StartAsync("hub", want: ["ai"]);
        var b2 = await w.AllowAsync(c2, "ai");
        await hubKeys.ClearAiAsync(World.Ct);
        w.Net.Fake = _ => Answer("{\"appId\":\"x\",\"scopes\":[\"ai\",\"signin\"],\"keyKept\":true,\"base\":\"" + Granter + "\",\"signin\":null,\"ai\":{\"base\":\"" + AiAddress + "\",\"keyKept\":true}}");
        var hubBefore = await w.StoredAsync("hub.app_key");
        Assert.Equal("key_missing", await w.OutcomeAsync(b2.PathAndQuery));
        Assert.Equal(hubBefore, await w.StoredAsync("hub.app_key"));
        Assert.Equal("", await w.StoredAsync("ai.api_url"));
    }

    [Fact]
    public async Task K5_a_kept_key_without_an_ai_object_keeps_the_ai_connection_and_a_fresh_key_without_one_still_clears_it()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("ok", await w.ConnectAsync("hub", ["ai", "signin"]));
        var hubKeys = w.Get<HubKeyStore>();
        var keyBefore = (await hubKeys.GetAsync(World.Ct)).Key;
        // the hub kept the key and says nothing about the AI: what this app holds of the AI stays as it is
        var c1 = await w.StartAsync("hub", want: ["ai"]);
        var b1 = await w.AllowAsync(c1, "ai");
        w.Net.Fake = _ => Answer("{\"appId\":\"x\",\"scopes\":[\"ai\",\"signin\"],\"keyKept\":true,\"base\":\"" + Granter + "\",\"signin\":null}");
        Assert.Equal("ok", await w.OutcomeAsync(b1.PathAndQuery));
        Assert.Equal(keyBefore, (await hubKeys.GetAsync(World.Ct)).Key);
        Assert.Equal(AiAddress, (await hubKeys.GetAiAsync(World.Ct)).Url);
        Assert.Equal(AiKey, (await hubKeys.GetAiAsync(World.Ct)).Key);
        Assert.Equal(AiAddress, await w.ADb.ScalarAsync<string>("select ai_base from app_connections"));
        Assert.Equal(ConnectRules.Hash(AiKey), await w.ADb.ScalarAsync<string>("select ai_key_hash from app_connections"));
        // a fresh key without an AI connection in the answer: the old rule stays, the one an earlier connect made goes
        var c2 = await w.StartAsync("hub", want: ["ai"]);
        var b2 = await w.AllowAsync(c2, "ai");
        w.Net.Fake = _ => Answer(AnswerJson(scopes: "[\"ai\",\"signin\"]"));
        Assert.Equal("ok", await w.OutcomeAsync(b2.PathAndQuery));
        Assert.Equal("", await w.StoredAsync("ai.api_url"));
        Assert.Equal("", await w.StoredAsync("ai.app_key"));
        Assert.Null(await w.ADb.ScalarAsync<string>("select ai_base from app_connections"));
        Assert.Equal("cak_0123456789abcdefghijklmnopqr", (await hubKeys.GetAsync(World.Ct)).Key);
    }

    // ---- the client against real sockets ----

    [Fact]
    public async Task The_client_reaches_a_granter_on_this_machine_through_the_guard_and_never_a_metadata_address()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        string? seen = null, auth = null;
        app.MapPost("/api/connect/token", async (HttpContext ctx) =>
        {
            seen = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            return Results.Json(new { appId = "app-1", scopes = new[] { "demo.read" }, key = "cak_0123456789abcdefghijklmnopqr", @base = (string?)ctx.Request.Scheme + "://" + ctx.Request.Host, signin = (object?)null });
        });
        app.MapDelete("/api/connect/me", (HttpContext ctx) => { auth = ctx.Request.Headers.Authorization; return Results.NoContent(); });
        await app.StartAsync(World.Ct);
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        using var client = new ConnectClient();
        var answer = await client.ExchangeAsync(url, new string('c', 43), new string('v', 43), "http://localhost:5002/connect/back", World.Ct);
        Assert.True(answer.Ok, answer.Error?.Message);
        Assert.Equal(url, answer.Value.Base);
        Assert.Contains("\"code_verifier\":\"" + new string('v', 43) + "\"", seen);
        var told = await client.UnlinkAsync(url, "cak_0123456789abcdefghijklmnopqr", World.Ct);
        Assert.True(told.Ok && told.Value);
        Assert.Equal("Bearer cak_0123456789abcdefghijklmnopqr", auth);
        // an address that is not allowed (plain http to another host, a path) never connects
        Assert.False((await client.ExchangeAsync("http://granter.example", "c", "v", "http://localhost:5002/connect/back", World.Ct)).Ok);
        Assert.False((await client.ExchangeAsync(url + "/x", "c", "v", "http://localhost:5002/connect/back", World.Ct)).Ok);
        Assert.False((await client.UnlinkAsync("http://granter.example", "cak_0123456789abcdefghijklmnopqr", World.Ct)).Ok);
        // a name that resolves to the metadata address (or to a link-local one) is refused by the connection itself, the base's one outbound guard
        Outbound.TestResolve.Value = _ => [IPAddress.Parse(string.Join('.', 169, 254, 169, 254))];
        try
        {
            var refused = await client.ExchangeAsync("https://granter.example", "c", "v", "http://localhost:5002/connect/back", World.Ct);
            Assert.Equal("connect.unreachable", refused.Error!.Code);
            Assert.Equal("connect.unreachable", (await client.UnlinkAsync("https://granter.example", "cak_0123456789abcdefghijklmnopqr", World.Ct)).Error!.Code);
        }
        finally { Outbound.TestResolve.Value = null; }
    }
}
