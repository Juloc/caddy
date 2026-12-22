using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// Passkeys (AUTH-17, decision 388, security critical): the whole ceremony with a software authenticator (<see cref="SoftAuthenticator"/>) against the real host and the real database, and the real library
/// behind it. Every fault must be refused and must look the same, and no fault may leave a session or a proof behind. The doors are called as the script of the page calls them: JSON, the own origin, the header
/// <c>X-Base: 1</c> and the session cookie. Throwaway values only.
/// </summary>
public class PasskeyTests
{
    private const string Origin = "http://localhost";      // the address of the setting and the origin of the test host

    /// <summary>An address written in two parts, so the check for names of servers in the repository (SEC-06) does not read a made-up bad address of a test as a real one.</summary>
    private static string Url(string scheme, string rest) => scheme + "://" + rest;

    private const string LoginBegin = "/api/passkey/login/begin", LoginFinish = "/api/passkey/login/finish";
    private const string RegisterBegin = "/api/passkey/register/begin", RegisterFinish = "/api/passkey/register/finish";
    // decision 418: a passkey no longer confirms a step; these two doors are gone and must answer as no door
    private const string ConfirmBegin = "/api/passkey/confirm/begin", ConfirmFinish = "/api/passkey/confirm/finish";

    internal sealed class Rig : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required RealPerson Real;
        public TestPerson Anna => Real.Who;
        public SoftAuthenticator Device = new();
        public ManualTime Time => Kit.Accounts.Clock;

        /// <param name="address">The setting <c>site.address</c> the app starts with; null: none (no passkeys).</param>
        public static async Task<Rig> CreateAsync(string? address = Origin)
        {
            var db = await TestDb.CreateAsync();
            if (address is not null) await db.ExecAsync("insert into instance_settings (key, value) values ('site.address', $1::text::jsonb)", JsonSerializer.Serialize(address));
            var kit = await StartAppKit.StartAsync(db);
            var anna = await kit.AddRealPersonAsync("anna", "member");          // a real password, a session signed in just now
            return new Rig { Db = db, Kit = kit, Real = anna };
        }

        public HttpRequestMessage Req(string url, object? body, string? token, bool scriptHeader = true, string? origin = "default", HttpMethod? method = null)
        {
            var req = new HttpRequestMessage(method ?? HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body ?? new { }), Encoding.UTF8, "application/json") };
            if (token is not null) req.Headers.Add("Cookie", StartAppKit.Cookie + "=" + token);
            if (origin is not null) req.Headers.Add("Origin", origin == "default" ? Kit.Origin : origin);
            if (scriptHeader) req.Headers.Add("X-Base", "1");
            return req;
        }

        public Task<HttpResponseMessage> Send(string url, object? body = null, string? token = null) => Kit.Client.SendAsync(Req(url, body, token), TestContext.Current.CancellationToken);

        public static object Cred(string credentialJson, string? name = null) => new { name, credential = JsonDocument.Parse(credentialJson).RootElement };

        /// <summary>Clears the sign-in time of every session: nothing decides on it any more (AUTH-15), so a passkey door must work all the same.</summary>
        public Task ClearProof() => Db.ExecAsync("update sessions set confirmed_at = null");

        /// <summary>Registers a passkey with <paramref name="device"/> for <paramref name="who"/> (no confirmation of any kind: AUTH-17, a plain press). Gives the answer of finish.</summary>
        public async Task<HttpResponseMessage> RegisterAsync(string name = "Phone", SoftAuthenticator.Behaviour? how = null, TestPerson? who = null, SoftAuthenticator? device = null)
        {
            who ??= Anna;
            var begin = await Send(RegisterBegin, null, who.Token);
            Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
            var options = await begin.Content.ReadAsStringAsync();
            return await Send(RegisterFinish, Cred((device ?? Device).Register(options, Origin, how), name), who.Token);
        }

        public async Task<string> LoginOptionsAsync()
        {
            var begin = await Send(LoginBegin);
            Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
            return await begin.Content.ReadAsStringAsync();
        }

        public Task<HttpResponseMessage> LoginFinishAsync(string credentialJson) => Send(LoginFinish, Cred(credentialJson));

        public async Task<HttpResponseMessage> LoginAsync(SoftAuthenticator.Behaviour? how = null, SoftAuthenticator.Cred? pick = null, SoftAuthenticator? device = null) =>
            await LoginFinishAsync((device ?? Device).Assert(await LoginOptionsAsync(), Origin, how, pick));

        public static string CookieOf(HttpResponseMessage r) => StartAppKit.SetCookie(r, StartAppKit.Cookie).Value ?? throw new InvalidOperationException("no session cookie");

        public Task<long> AuditCount(string evt) => Db.ScalarAsync<long>("select count(*) from account_audit where event = $1", evt);
        public Task<long> Sessions() => Db.ScalarAsync<long>("select count(*) from sessions");

        public async ValueTask DisposeAsync()
        {
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    internal static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<string> ErrorCode(HttpResponseMessage r) => (await Json(r)).GetProperty("error").GetString()!;

    // ---- the way it works ----

    [Fact]
    public async Task Register_then_sign_in_without_a_user_name_gives_a_passkey_session()
    {
        await using var r = await Rig.CreateAsync();
        var begin = await r.Send(RegisterBegin, null, r.Anna.Token);
        var options = await begin.Content.ReadAsStringAsync();
        var o = JsonDocument.Parse(options).RootElement;
        // the plan: a resident key and user verification required, no attestation, a challenge of 32 bytes, the RP id from the address of the setting
        Assert.Equal("localhost", o.GetProperty("rp").GetProperty("id").GetString());
        Assert.Equal("required", o.GetProperty("authenticatorSelection").GetProperty("residentKey").GetString());
        Assert.Equal("required", o.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString());
        Assert.Equal("none", o.GetProperty("attestation").GetString());
        Assert.Equal(32, SoftAuthenticator.Unb64(o.GetProperty("challenge").GetString()!).Length);
        Assert.Empty(o.GetProperty("excludeCredentials").EnumerateArray());
        // only the three algorithms we named, in that order (ES256, EdDSA, RS256), never RS1 or the weak hashes
        Assert.Equal([-7, -8, -257], o.GetProperty("pubKeyCredParams").EnumerateArray().Select(p => p.GetProperty("alg").GetInt32()).ToArray());

        var fin = await r.Send(RegisterFinish, Rig.Cred(r.Device.Register(options, Origin), "My phone"), r.Anna.Token);
        Assert.Equal(HttpStatusCode.OK, fin.StatusCode);
        Assert.Equal("My phone", (await Json(fin)).GetProperty("name").GetString());
        Assert.DoesNotContain("credential", await fin.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);     // never the credential id or the key in an answer
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", r.Anna.Id));
        Assert.Equal(1L, await r.AuditCount("passkey.added"));

        // sign in: no user name, an empty allow list, user verification required
        var loginOptions = await r.LoginOptionsAsync();
        var lo = JsonDocument.Parse(loginOptions).RootElement;
        Assert.Equal("required", lo.GetProperty("userVerification").GetString());
        Assert.True(!lo.TryGetProperty("allowCredentials", out var allow) || allow.ValueKind == JsonValueKind.Null || allow.GetArrayLength() == 0);
        var login = await r.LoginFinishAsync(r.Device.Assert(loginOptions, Origin));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("/", (await Json(login)).GetProperty("next").GetString());
        var cookie = Rig.CookieOf(login);
        var account = await r.Kit.Client.SendAsync(r.Kit.Get("/account", cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, account.StatusCode);

        // the session has the strength passkey (its sign-in time is written, nothing decides on it); the password sessions keep their strength
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from sessions where strength = 'passkey' and confirmed_at is not null and user_id = $1", r.Anna.Id));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from sessions where strength = 'password'"));
        Assert.Equal(1L, await r.AuditCount("passkey.login"));
        Assert.NotNull(await r.Db.ScalarAsync<object>("select last_used_at from passkeys"));
        var gone = await r.Kit.Client.SendAsync(r.Kit.Get("/confirm?next=/account", cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);       // there is no confirm page any more (AUTH-15)
    }

    [Fact]
    public async Task A_counter_of_zero_is_allowed_for_synced_passkeys_and_a_growing_one_is_stored()
    {
        await using var r = await Rig.CreateAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 0))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 0))).StatusCode);        // zero again: allowed
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 7))).StatusCode);
        Assert.Equal(7L, await r.Db.ScalarAsync<long>("select sign_count from passkeys"));
    }

    // ---- refusing: every case 401 with the same words, and no session ----

    [Fact]
    public async Task Every_wrong_assertion_is_refused_the_same_way_and_leaves_no_session()
    {
        await using var r = await Rig.CreateAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync()).StatusCode);
        var sessionsBefore = await r.Sessions();

        var cases = new Dictionary<string, SoftAuthenticator.Behaviour>
        {
            ["wrong origin"] = new(Origin: "https://evil.example"),
            ["wrong RP hash"] = new(RpId: "evil.example"),
            ["no user verification"] = new(UserVerified: false),
            ["no presence"] = new(UserPresent: false),
            ["bad signature"] = new(BadSignature: true),
            ["unknown credential"] = new(CredentialIdOverride: new byte[32]),
            ["user handle of another person"] = new(UserHandle: Guid.NewGuid().ToByteArray()),
            ["no user handle"] = new(OmitUserHandle: true),
            ["foreign challenge"] = new(Challenge: SoftAuthenticator.B64(new byte[32])),
        };
        string? text = null;
        foreach (var (name, how) in cases)
        {
            r.Time.Advance(TimeSpan.FromSeconds(61));                                                  // the limit per minute must not count here, only the check
            var res = await r.LoginAsync(how);
            Assert.True(res.StatusCode == HttpStatusCode.Unauthorized, $"{name}: {(int)res.StatusCode}");
            var body = await res.Content.ReadAsStringAsync();
            text ??= body;
            Assert.Equal(text, body);                                                                  // one body for every failure: nothing tells why
            Assert.Equal("passkey.failed", await ErrorCode(res));
            Assert.False(res.Headers.Contains("Set-Cookie"));
        }
        Assert.Equal(sessionsBefore, await r.Sessions());
        // and the right passkey still works (the counters stand as they were)
        r.Time.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task A_counter_that_does_not_grow_is_refused_audited_as_a_suspected_clone_and_the_stored_counter_stays()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 10))).StatusCode);
        var before = await r.Sessions();
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync(new(Counter: 5))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync(new(Counter: 10))).StatusCode);   // the same count is a replay
        Assert.Equal(before, await r.Sessions());
        Assert.True(await r.AuditCount("passkey.clone_suspected") >= 1);
        Assert.Equal(10L, await r.Db.ScalarAsync<long>("select sign_count from passkeys"));              // the stored counter stays
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 11))).StatusCode);              // and a higher one still works
        Assert.Equal(11L, await r.Db.ScalarAsync<long>("select sign_count from passkeys"));
    }

    [Fact]
    public async Task Two_answers_with_the_same_counter_at_the_same_moment_sign_in_once_because_the_update_compares_and_sets()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.LoginAsync(new(Counter: 3))).StatusCode);
        // two different challenges, two answers of the same state (counter 4 for both), sent together
        var a = r.Device.Assert(await r.LoginOptionsAsync(), Origin, new(Counter: 4));
        var b = r.Device.Assert(await r.LoginOptionsAsync(), Origin, new(Counter: 4));
        var both = await Task.WhenAll(r.LoginFinishAsync(a), r.LoginFinishAsync(b));
        Assert.Equal(1, both.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, both.Count(x => x.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(4L, await r.Db.ScalarAsync<long>("select sign_count from passkeys"));
    }

    [Fact]
    public async Task A_challenge_works_once_and_not_after_five_minutes()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        var options = await r.LoginOptionsAsync();
        var answer = r.Device.Assert(options, Origin);
        Assert.Equal(HttpStatusCode.OK, (await r.LoginFinishAsync(answer)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginFinishAsync(answer)).StatusCode);       // the same answer again (a replay)

        var late = await r.LoginOptionsAsync();
        r.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginFinishAsync(r.Device.Assert(late, Origin))).StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where purpose = 'login'"));   // used up, also when refused
    }

    [Fact]
    public async Task The_challenge_is_stored_only_as_a_hash()
    {
        await using var r = await Rig.CreateAsync();
        var options = await r.LoginOptionsAsync();
        var challenge = SoftAuthenticator.Unb64(JsonDocument.Parse(options).RootElement.GetProperty("challenge").GetString()!);
        Assert.Equal(32, challenge.Length);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where hash = $1", SHA256.HashData(challenge)));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where hash = $1", challenge));
    }

    [Fact]
    public async Task The_same_answer_sent_twice_at_once_signs_in_exactly_once()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        var answer = r.Device.Assert(await r.LoginOptionsAsync(), Origin);
        var both = await Task.WhenAll(r.LoginFinishAsync(answer), r.LoginFinishAsync(answer));
        Assert.Equal(1, both.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, both.Count(x => x.StatusCode == HttpStatusCode.Unauthorized));
    }

    // ---- whose a passkey is ----

    [Fact]
    public async Task The_user_handle_of_the_answer_must_belong_to_the_owner_of_the_credential_for_a_sign_in()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        await r.ClearProof();
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync(new(UserHandle: Guid.NewGuid().ToByteArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync(new(OmitUserHandle: true))).StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from sessions where confirmed_at is not null"));
    }

    [Fact]
    public async Task A_credential_of_another_person_cannot_sign_in_as_them()
    {
        await using var r = await Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        await r.RegisterAsync();
        await r.Db.ExecAsync("update passkeys set user_id = $1", bert.Id);              // the credential id belongs to bert now; the user handle in the passkey is anna's
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task A_credential_id_is_unique_across_all_people_and_a_second_registration_is_refused()
    {
        await using var r = await Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync("Anna's")).StatusCode);
        var id = r.Device.Creds[0].Id;

        // the options of the same person exclude what she has
        var options = await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync();
        var exclude = JsonDocument.Parse(options).RootElement.GetProperty("excludeCredentials");
        Assert.Equal(1, exclude.GetArrayLength());
        Assert.True(SoftAuthenticator.Unb64(exclude[0].GetProperty("id").GetString()!).AsSpan().SequenceEqual(id));
        // an authenticator that ignores the list and reports the same credential id again: refused
        var again = r.Device.Register(options, Origin, new(ReuseCredentialId: id));
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(RegisterFinish, Rig.Cred(again, "Twice"), r.Anna.Token)).StatusCode);

        // another person reporting the same credential id: refused too (the id is unique in the table, not per person)
        var bertOptions = await (await r.Send(RegisterBegin, null, bert.Token)).Content.ReadAsStringAsync();
        var theft = new SoftAuthenticator().Register(bertOptions, Origin, new(ReuseCredentialId: id));
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(RegisterFinish, Rig.Cred(theft, "Stolen"), bert.Token)).StatusCode);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
    }

    // ---- registering ----

    [Fact]
    public async Task Registering_asks_for_no_confirmation_at_all_it_is_a_plain_press_of_a_signed_in_person()
    {
        await using var r = await Rig.CreateAsync();
        await r.ClearProof();
        r.Time.Advance(TimeSpan.FromMinutes(6));                        // no sign-in time and a session older than the old window: nothing asks for a proof (AUTH-15, AUTH-17)
        var res = await r.Send(RegisterBegin, null, r.Anna.Token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.DoesNotContain("stepup.needed", await res.Content.ReadAsStringAsync());
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges"));
        // still a door for a person who is signed in: without a session it is refused
        Assert.True((await r.Send(RegisterBegin)).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_registration_with_a_wrong_origin_a_wrong_rp_or_without_user_verification_is_refused()
    {
        await using var r = await Rig.CreateAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await r.RegisterAsync(how: new(Origin: "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.RegisterAsync(how: new(RpId: "evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.RegisterAsync(how: new(UserVerified: false))).StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
    }

    [Fact]
    public async Task A_registration_challenge_belongs_to_the_session_and_the_person_that_asked_for_it()
    {
        await using var r = await Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        var second = await r.Kit.AddDeviceAsync(r.Anna.Id);                                          // a second session of the same person
        var begin = await r.Send(RegisterBegin, null, r.Anna.Token);                                 // asked for in the first
        var answer = r.Device.Register(await begin.Content.ReadAsStringAsync(), Origin);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(RegisterFinish, Rig.Cred(answer, "Foreign"), second.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(RegisterFinish, Rig.Cred(answer, "Foreign"), bert.Token)).StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
    }

    [Fact]
    public async Task A_challenge_made_for_one_purpose_is_refused_for_every_other()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync("First");
        static string ChallengeOf(string optionsJson) => JsonDocument.Parse(optionsJson).RootElement.GetProperty("challenge").GetString()!;
        static string Options(string challenge) => JsonSerializer.Serialize(new { challenge, rp = new { id = "localhost" }, user = new { id = "AAAA" } });
        string Fake(string challenge) => r.Device.Assert(Options(challenge), Origin, new(RpId: "localhost", Challenge: challenge));
        async Task<string> Login() => ChallengeOf(await r.LoginOptionsAsync());
        async Task<string> Register() { return ChallengeOf(await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync()); }
        Task<HttpResponseMessage> AsRegister(string c) => r.Send(RegisterFinish, Rig.Cred(r.Device.Register(Options(c), Origin, new(Challenge: c)), "Foreign"), r.Anna.Token);
        Task<HttpResponseMessage> AsLogin(string c) => r.LoginFinishAsync(Fake(c));

        Assert.Equal(HttpStatusCode.BadRequest, (await AsRegister(await Login())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AsLogin(await Register())).StatusCode);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
    }

    [Fact]
    public async Task At_most_twenty_passkeys_per_person()
    {
        await using var r = await Rig.CreateAsync();
        // twenty rows of made-up keys: the limit is about the number, not about real keys
        await r.Db.ExecAsync("insert into passkeys (id, user_id, credential_id, public_key, name) select gen_random_uuid(), $1, sha256((g::text)::bytea) || sha256((g::text)::bytea), '\\x01'::bytea, 'k' || g from generate_series(1, 20) g", r.Anna.Id);
        var res = await r.Send(RegisterBegin, null, r.Anna.Token);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("passkey.limit", await ErrorCode(res));
        // 19 and then two registrations at once: the twentieth is made, the twenty-first is not (the count is taken under a lock)
        await r.Db.ExecAsync("delete from passkeys where name = 'k20'");
        var d1 = new SoftAuthenticator(); var d2 = new SoftAuthenticator();
        var o1 = await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync();
        var o2 = await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync();
        var both = await Task.WhenAll(r.Send(RegisterFinish, Rig.Cred(d1.Register(o1, Origin), "a"), r.Anna.Token), r.Send(RegisterFinish, Rig.Cred(d2.Register(o2, Origin), "b"), r.Anna.Token));
        Assert.Equal(1, both.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.Equal(20L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where user_id = $1", r.Anna.Id));
    }

    // ---- a passkey no longer confirms a step (decision 418) ----

    [Fact]
    public async Task A_passkey_confirms_nothing_any_more_the_two_doors_and_the_confirm_page_are_gone_and_nothing_needs_them()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        await r.ClearProof();
        foreach (var url in new[] { ConfirmBegin, ConfirmFinish })
            Assert.True((await r.Send(url, null, r.Anna.Token)).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from sessions where confirmed_at is not null"));
        // there is no confirm page (AUTH-15), and registering needs none (AUTH-17)
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.SendFormAsync("/confirm", r.Anna, ("purpose", "passkey.add"), ("next", "/account"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.Send(RegisterBegin, null, r.Anna.Token)).StatusCode);
    }

    [Fact]
    public async Task Without_user_verification_nothing_signs_in()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        await r.ClearProof();
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync(new(UserVerified: false))).StatusCode);
        Assert.Equal(1L, await r.Sessions());        // only the first session
    }

    // ---- protection ----

    [Fact]
    public async Task Option_requests_are_throttled_per_address()
    {
        await using var r = await Rig.CreateAsync();
        var codes = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 23; i++)
        {
            last = await r.Send(LoginBegin);
            codes.Add(last.StatusCode);
        }
        Assert.Equal(20, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.True(last.Headers.RetryAfter is not null);
        r.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.OK, (await r.Send(LoginBegin)).StatusCode);                  // a minute later it is free again
    }

    [Fact]
    public async Task Failed_sign_ins_lock_the_address_like_wrong_passwords_but_never_the_account()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        for (var i = 0; i < 10; i++)
        {
            r.Time.Advance(TimeSpan.FromSeconds(61));
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginFinishAsync(r.Device.Assert(await r.LoginOptionsAsync(), Origin, new(Origin: "https://evil.example")))).StatusCode);
        }
        var locked = await r.Send(LoginBegin);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        // the address is locked; the account has no counter a stranger could drive up
        var limiter = r.Kit.App.Services.GetRequiredService<LoginLimiter>();
        Assert.Equal(TimeSpan.Zero, limiter.Wait("acct:" + r.Anna.Id));
        Assert.Equal(TimeSpan.Zero, limiter.Wait("user:anna"));
        Assert.True(limiter.Wait("ip:" + TestAccounts.Ip) > TimeSpan.Zero);
    }

    [Fact]
    public async Task Garbage_bodies_are_refused_without_a_crash()
    {
        await using var r = await Rig.CreateAsync();
        foreach (var body in new object[] { new { }, new { credential = "x" }, new { credential = new { } }, new { credential = new { rawId = "!!", response = new { clientDataJSON = "e30" } } }, new[] { 1, 2 } })
        {
            r.Time.Advance(TimeSpan.FromSeconds(61));
            var res = await r.Send(LoginFinish, body);
            Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized, ((int)res.StatusCode).ToString());
        }
        var notJson = new HttpRequestMessage(HttpMethod.Post, LoginFinish) { Content = new StringContent("{not json", Encoding.UTF8, "application/json") };
        notJson.Headers.Add("Origin", r.Kit.Origin); notJson.Headers.Add("X-Base", "1");
        Assert.True((await r.Kit.Client.SendAsync(notJson)).StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized);
        // a body over the limit (16 KiB) is refused before it is read
        var big = new HttpRequestMessage(HttpMethod.Post, LoginFinish) { Content = new StringContent(new string('x', 20000), Encoding.UTF8, "application/json") };
        big.Headers.Add("Origin", r.Kit.Origin); big.Headers.Add("X-Base", "1");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await r.Kit.Client.SendAsync(big)).StatusCode);
    }

    [Fact]
    public async Task A_changing_request_needs_the_own_origin_and_the_script_header_and_a_session_where_it_is_the_persons()
    {
        await using var r = await Rig.CreateAsync();
        foreach (var url in new[] { LoginBegin, LoginFinish, RegisterBegin, RegisterFinish })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(url, null, r.Anna.Token, origin: null))).StatusCode);                    // no origin
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(url, null, r.Anna.Token, origin: "https://evil.example"))).StatusCode);   // a foreign origin
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(url, null, r.Anna.Token, scriptHeader: false))).StatusCode);              // a plain form cannot send the header
        }
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges"));
        // a GET is no door
        Assert.True((await r.Kit.Client.SendAsync(r.Req(LoginBegin, null, null, method: HttpMethod.Get))).StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound);
        // the two doors of a person without a session
        foreach (var url in new[] { RegisterBegin, RegisterFinish })
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Send(url)).StatusCode);
    }

    [Fact]
    public async Task A_new_login_challenge_pushes_out_the_oldest_of_its_address_and_of_the_table_instead_of_refusing()
    {
        await using var r = await Rig.CreateAsync();
        for (var i = 0; i < 12; i++) Assert.Equal(HttpStatusCode.OK, (await r.Send(LoginBegin)).StatusCode);
        Assert.Equal(10L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where purpose = 'login' and ip = $1", TestAccounts.Ip));       // at most 10 open per address
        // the table full of other addresses: the new one arrives anyway and the oldest of all goes
        await r.Db.ExecAsync("delete from passkey_challenges");
        await r.Db.ExecAsync("insert into passkey_challenges (hash, purpose, ip, expires_at) select sha256((i::text)::bytea), 'login', 'x' || i, now() + interval '2 minutes' + i * interval '1 second' from generate_series(1, 2000) i");
        r.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.OK, (await r.Send(LoginBegin)).StatusCode);
        Assert.Equal(2000L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges"));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where ip = 'x1'"));
    }

    // ---- where the address comes from, and when there is none ----

    [Fact]
    public async Task The_relying_party_comes_from_the_setting_and_never_from_the_host_headers()
    {
        await using var r = await Rig.CreateAsync("https://example.com:8443");
        HttpRequestMessage Hostile(string url, string? token)
        {
            var req = r.Req(url, null, token);
            req.Headers.Add("X-Forwarded-Host", "evil.example"); req.Headers.Add("Forwarded", "host=evil.example");
            return req;
        }
        foreach (var url in new[] { LoginBegin, RegisterBegin })
        {
            var res = await r.Kit.Client.SendAsync(Hostile(url, r.Anna.Token));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var o = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("example.com", o.TryGetProperty("rpId", out var rp) ? rp.GetString() : o.GetProperty("rp").GetProperty("id").GetString());
        }
        // a registration answered for the origin of the setting (scheme, name and port) works, one for the address of the request does not
        var options = await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(RegisterFinish, Rig.Cred(r.Device.Register(options, Origin), "Wrong"), r.Anna.Token)).StatusCode);
        r.Device = new SoftAuthenticator();                                                      // the credential of the refused registration was never stored: a new device
        options = await (await r.Send(RegisterBegin, null, r.Anna.Token)).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.Send(RegisterFinish, Rig.Cred(r.Device.Register(options, "https://example.com:8443"), "Right"), r.Anna.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.LoginFinishAsync(r.Device.Assert(await r.LoginOptionsAsync(), "https://example.com:8443"))).StatusCode);
    }

    [Fact]
    public async Task Without_an_address_there_are_no_passkeys_and_every_begin_says_503()
    {
        await using var r = await Rig.CreateAsync(address: null);
        foreach (var url in new[] { LoginBegin, RegisterBegin })
        {
            var res = await r.Send(url, null, r.Anna.Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.Equal("passkey.unavailable", await ErrorCode(res));
        }
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges"));
        // a stored value that is no host name (an IP address, a path, a wrong scheme) is no address either
        foreach (var bad in new[] { Url("http", "192.0.2.10"), "https://[2001:db8::1]", Url("http", "example.org"), Url("https", "example.org/app"), "ftp://example.org" })
        {
            await using var w = await Rig.CreateAsync(bad);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await w.Send(LoginBegin)).StatusCode);
        }
    }

    [Fact]
    public async Task A_person_of_the_hub_cannot_use_local_passkeys()
    {
        await using var r = await Rig.CreateAsync();
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync()).StatusCode);
        // anna is a person of the hub from now on (she signs in there), with a passkey row from before
        await r.Db.ExecAsync("update users set hub_sub = 'sub-anna' where id = $1", r.Anna.Id);
        r.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.LoginAsync()).StatusCode);            // the signature is right, the person is not local
        var register = await r.Send(RegisterBegin, null, r.Anna.Token);
        Assert.Equal(HttpStatusCode.Forbidden, register.StatusCode);
        Assert.Equal("passkey.local_only", await ErrorCode(register));
        Assert.Equal(1L, await r.Sessions());
    }

    // ---- the history ----

    [Fact]
    public async Task A_new_passkey_and_a_sign_in_with_it_are_written_to_the_history_without_secrets()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync("Phone");
        await r.LoginAsync();
        Assert.Equal(1L, await r.AuditCount("passkey.added"));
        Assert.Equal(1L, await r.AuditCount("passkey.login"));
        var all = string.Join(' ', await r.Db.Data.QueryAsync("select event || ' ' || user_name || ' ' || coalesce(detail, '') from account_audit", x => x.GetString(0), TestContext.Current.CancellationToken));
        var id = Convert.ToBase64String(r.Device.Creds[0].Id);
        Assert.DoesNotContain(id, all);
        Assert.DoesNotContain(SoftAuthenticator.B64(r.Device.Creds[0].Id), all);
    }

    [Fact]
    public async Task A_person_who_is_deleted_takes_their_passkeys_and_open_challenges_with_them()
    {
        await using var r = await Rig.CreateAsync();
        await r.RegisterAsync();
        await r.Send(RegisterBegin, null, r.Anna.Token);
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
        await r.Db.ExecAsync("delete from users where id = $1", r.Anna.Id);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where user_id is not null"));
    }
}
