using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The first start as the wizard (decision 802, AUTH-09, AUTH-17, AUTH-06, AUTH-07; security critical): the first account with a passkey, bound to the setup code and to the person who began, working once; the first account with a password, with the second factor offered and never forced;
/// the setup closed once an account exists; the choice of the way without script; the answers of the welcome step kept as the installation's defaults; the numbering that goes on in the guided frame. Throwaway values only.
/// </summary>
public class FirstSetupTests
{
    private const string Begin = "/api/passkey/setup/begin";
    private const string Origin = "http://localhost";
    private const string Name = "jul";

    private sealed class Rig(TestDb db, StartAppKit kit) : IAsyncDisposable
    {
        public TestDb Db => db;
        public StartAppKit Kit => kit;
        public SoftAuthenticator Device { get; } = new();

        /// <param name="address">The setting <c>site.address</c> the app starts with; null: none (no passkeys).</param>
        public static async Task<Rig> CreateAsync(string? address = Origin, bool optional = false)
        {
            var db = await TestDb.CreateAsync();
            if (address is not null) await db.ExecAsync("insert into instance_settings (key, value) values ('site.address', $1::text::jsonb)", JsonSerializer.Serialize(address));
            var kit = await StartAppKit.StartAsync(db, options: o => o with { SecondFactor = optional ? SecondFactorMode.Optional : SecondFactorMode.Required });
            return new Rig(db, kit);
        }

        public Task<HttpResponseMessage> BeginAsync(string code, string user, string? origin = "default")
        {
            var req = new HttpRequestMessage(HttpMethod.Post, Begin) { Content = new StringContent(JsonSerializer.Serialize(new { code, user }), Encoding.UTF8, "application/json") };
            if (origin is not null) req.Headers.Add("Origin", origin == "default" ? kit.Origin : origin);
            req.Headers.Add("X-Base", "1");
            return kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        }

        public Task<(HttpResponseMessage Response, string Html)> PostAsync(params (string, string)[] fields) => kit.SendFormAsync("/setup", null, fields);

        public Task<(HttpResponseMessage Response, string Html)> FinishAsync(string code, string user, string credentialJson, params (string, string)[] more) =>
            PostAsync([("step", "account"), ("way", "passkey"), ("code", code), ("user", user), ("credential", credentialJson), .. more]);

        public Task<long> Count(string table) => db.ScalarAsync<long>($"select count(*) from {table}");

        public async ValueTask DisposeAsync()
        {
            await kit.DisposeAsync();
            await db.DisposeAsync();
        }
    }

    // ---- the first account with a passkey ----

    [Fact]
    public async Task The_first_account_with_a_passkey_is_bound_to_the_setup_code_signs_in_shows_the_recovery_codes_once_and_works_once()
    {
        await using var r = await Rig.CreateAsync();

        // the account step offers the passkey as the default, and the password under it
        var (_, account) = await r.PostAsync(("step", "welcome"), ("code", TestKeys.SetupCode));
        Assert.Contains("<b-passkey", account);
        Assert.Contains("data-mode=\"setup\"", account);
        Assert.Contains("Passkey (recommended)", account);
        Assert.Matches("""<input[^>]*type="radio"[^>]*name="way"[^>]*value="passkey"[^>]*checked|<input[^>]*type="radio"[^>]*value="passkey"[^>]*checked""", account);

        var begin = await r.BeginAsync(TestKeys.SetupCode, Name);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var options = await begin.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("none", JsonDocument.Parse(options).RootElement.GetProperty("attestation").GetString());
        Assert.Equal(0L, await r.Count("sessions"));                                       // no session before the account exists
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from passkey_challenges where user_id = (select id from users where name = $1) and session_id is null", Name));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));       // not confirmed: nobody can sign in with it yet

        var done = await r.FinishAsync(TestKeys.SetupCode, Name, r.Device.Register(options, Origin));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);                          // the answer is the page, so the codes are shown once
        Assert.Equal("no-store", done.Response.Headers.CacheControl?.ToString());
        var session = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Contains("Account created", done.Html);
        var codes = StartAppKit.CodesOf(done.Html);
        Assert.Equal(RecoveryCodes.Count, codes.Length);
        var user = await r.Db.ScalarAsync<Guid>("select id from users where name = $1", Name);
        Assert.Equal((long)RecoveryCodes.Count, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = $1", user));
        foreach (var code in codes) Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from recovery_codes where code_hash in ($1, $2)", code, RecoveryCodes.Normalize(code)));
        Assert.Equal("active  true true passkey", await r.Db.ScalarAsync<string>(
            "select u.state || ' ' || u.password_hash || ' ' || u.no_totp::text || ' ' || u.totp_confirmed::text || ' ' || (select strength from sessions s where s.user_id = u.id limit 1) from users u where u.name = $1", Name));
        Assert.Equal(1L, await r.Count("passkeys"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'setup.done'"));
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", session), TestContext.Current.CancellationToken)).StatusCode);

        // once: the answer again, a new begin and the page are all closed, and nothing is added
        Assert.Equal(HttpStatusCode.Conflict, (await r.FinishAsync(TestKeys.SetupCode, Name, r.Device.Register(options, Origin))).Response.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await r.BeginAsync(TestKeys.SetupCode, "eve")).StatusCode);
        Assert.Equal(1L, await r.Count("users"));
        Assert.Equal(1L, await r.Count("passkeys"));
        Assert.Equal(1L, await r.Count("sessions"));
    }

    [Fact]
    public async Task A_passkey_ceremony_is_bound_to_the_setup_code_and_to_the_person_who_began()
    {
        await using var r = await Rig.CreateAsync();

        // the begin needs the right code: a wrong one makes nobody
        var wrong = await r.BeginAsync("WRONG-CODE-0000", Name);
        Assert.NotEqual(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Equal(0L, await r.Count("users"));
        Assert.Equal(0L, await r.Count("passkey_challenges"));
        // and the script header and the origin of this server, as any door of the passkeys
        Assert.NotEqual(HttpStatusCode.OK, (await r.BeginAsync(TestKeys.SetupCode, Name, origin: "https://evil.example")).StatusCode);
        Assert.Equal(0L, await r.Count("users"));

        var options = await (await r.BeginAsync(TestKeys.SetupCode, Name)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        async Task Refused(HttpResponseMessage response)
        {
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0L, await r.Count("passkeys"));
            Assert.Equal(0L, await r.Count("sessions"));
            Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));
            Assert.True(string.IsNullOrEmpty(StartAppKit.SetCookie(response, StartAppKit.Cookie).Value));
        }

        // a wrong code at the finish; another name than the one who began; no answer at all
        await Refused((await r.FinishAsync("WRONG-CODE-0000", Name, r.Device.Register(options, Origin))).Response);
        var again = await (await r.BeginAsync(TestKeys.SetupCode, Name)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        await Refused((await r.FinishAsync(TestKeys.SetupCode, "eve", r.Device.Register(again, Origin))).Response);

        // an answer made for another address does not finish it, and the challenge is used by that try: it works once
        var third = await (await r.BeginAsync(TestKeys.SetupCode, Name)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        await Refused((await r.FinishAsync(TestKeys.SetupCode, Name, r.Device.Register(third, Origin, new SoftAuthenticator.Behaviour(Origin: "http://evil.example.com")))).Response);
        await Refused((await r.FinishAsync(TestKeys.SetupCode, Name, r.Device.Register(third, Origin))).Response);

        // the right begin and the right finish work, and the answer shows the account
        var fresh = await (await r.BeginAsync(TestKeys.SetupCode, Name)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, (await r.FinishAsync(TestKeys.SetupCode, Name, r.Device.Register(fresh, Origin))).Response.StatusCode);
        Assert.Equal(1L, await r.Count("passkeys"));
        Assert.Equal(1L, await r.Count("users"));
    }

    [Fact]
    public async Task Wrong_setup_codes_at_the_passkey_begin_count_and_lock_the_door_like_the_page()
    {
        await using var r = await Rig.CreateAsync();
        for (var i = 0; i < 5; i++) await r.BeginAsync("WRONG-CODE-000" + i, Name);
        var locked = await r.BeginAsync(TestKeys.SetupCode, Name);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Equal(0L, await r.Count("users"));
    }

    // ---- the first account with a password ----

    [Fact]
    public async Task The_first_account_with_a_password_signs_in_at_once_and_offers_the_second_factor_without_forcing_it()
    {
        await using var r = await Rig.CreateAsync(address: null, optional: true);

        var done = await r.PostAsync(("step", "account"), ("code", TestKeys.SetupCode), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        var session = StartAppKit.SetCookie(done.Response, StartAppKit.Cookie).Value;
        Assert.False(string.IsNullOrEmpty(session));
        Assert.Contains("Account created", done.Html);
        Assert.Contains("Second protection, optional", done.Html);
        Assert.Contains("Later", done.Html);
        Assert.Contains("href=\"/account/authenticator?next=", done.Html);
        Assert.DoesNotContain(TestAccounts.Password, done.Html);
        Assert.Empty(StartAppKit.CodesOf(done.Html));                                       // there is no authenticator yet, so no codes to show

        Assert.Equal("active true true", await r.Db.ScalarAsync<string>("select state || ' ' || no_totp::text || ' ' || totp_confirmed::text from users"));
        Assert.Equal(1L, await r.Count("sessions"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'setup.done'"));
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", session), TestContext.Current.CancellationToken)).StatusCode);

        // "Set up now" is the account's own page; it comes back to where it was sent from and never to another site
        var page = await r.Kit.VisitAsync("/account/authenticator?next=%2F", new TestPerson(Guid.Empty, session!, ""));
        Assert.Contains("name=\"next\" value=\"/\"", page.Html);
        var foreign = await r.Kit.VisitAsync("/account/authenticator?next=https%3A%2F%2Fevil.example.com%2F", new TestPerson(Guid.Empty, session!, ""));
        Assert.DoesNotContain("evil.example.com", foreign.Html);
    }

    [Fact]
    public async Task An_app_that_requires_the_second_factor_keeps_the_key_and_the_codes_after_the_account_step()
    {
        await using var r = await Rig.CreateAsync(address: null, optional: false);
        var begun = await r.PostAsync(("step", "account"), ("code", TestKeys.SetupCode), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, begun.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(StartAppKit.SetCookie(begun.Response, StartAppKit.Cookie).Value));      // not signed in before the first code
        Assert.Equal(RecoveryCodes.Count, StartAppKit.CodesOf(begun.Html).Length);
        Assert.Equal(0L, await r.Count("sessions"));
    }

    [Fact]
    public async Task The_welcome_answers_become_the_installation_defaults_and_the_language_of_the_first_administrator()
    {
        await using var r = await Rig.CreateAsync(address: null, optional: true);
        var done = await r.PostAsync(("step", "account"), ("code", TestKeys.SetupCode), ("lang", "de"), ("zone", "Europe/Berlin"), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        Assert.Contains("Konto angelegt", done.Html);                                       // the page after the language was chosen speaks it
        Assert.Equal("\"de\"", await r.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'default_lang'"));
        Assert.Equal("\"Europe/Berlin\"", await r.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'zone'"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'lang' and value::text = '\"de\"'"));
    }

    [Fact]
    public async Task A_language_the_app_does_not_offer_and_a_zone_nobody_knows_are_left_out_and_the_account_is_made_all_the_same()
    {
        await using var r = await Rig.CreateAsync(address: null, optional: true);
        var done = await r.PostAsync(("step", "account"), ("code", TestKeys.SetupCode), ("lang", "xx"), ("zone", "Mars/Olympus"), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, done.Response.StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from instance_settings where key in ('default_lang', 'zone')"));
        Assert.Equal(1L, await r.Count("users"));
    }

    // ---- closed once an account exists ----

    [Fact]
    public async Task The_setup_is_refused_once_an_account_exists_for_every_step_and_for_the_passkey_door()
    {
        await using var r = await Rig.CreateAsync(optional: true);
        var first = await r.PostAsync(("step", "account"), ("way", "password"), ("code", TestKeys.SetupCode), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, first.Response.StatusCode);

        foreach (var step in new[] { "", "welcome", "account", "totp" })
        {
            var post = await r.PostAsync(("step", step), ("way", "password"), ("code", TestKeys.SetupCode), ("user", "evil"), ("password", TestAccounts.Password));
            Assert.Equal(HttpStatusCode.Conflict, post.Response.StatusCode);
        }
        var begin = await r.BeginAsync(TestKeys.SetupCode, "evil");
        Assert.NotEqual(HttpStatusCode.OK, begin.StatusCode);
        var visit = await r.Kit.Client.SendAsync(r.Kit.Get("/setup", null), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, visit.StatusCode);
        Assert.Equal(1L, await r.Count("users"));
        Assert.Equal(0L, await r.Count("passkeys"));
    }

    // ---- two at the same moment ----

    [Fact]
    public async Task Two_password_creates_at_the_same_moment_make_exactly_one_administrator_and_the_other_gets_the_normal_refusal()
    {
        await using var r = await Rig.CreateAsync(address: null, optional: true);
        // the same name and different names, four posts that all hold the code
        var posts = new[] { Name, Name, "eve", "eve2" }.Select(n => r.PostAsync(("step", "account"), ("code", TestKeys.SetupCode), ("user", n), ("password", TestAccounts.Password))).ToArray();
        var done = await Task.WhenAll(posts);
        Assert.Equal(1, done.Count(d => d.Response.StatusCode == HttpStatusCode.OK));
        Assert.All(done.Where(d => d.Response.StatusCode != HttpStatusCode.OK), d => Assert.Contains(d.Response.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.SeeOther }));      // "the setup is done" (409), or the visit that leads to the sign-in once it is closed (303), never a 500
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));
        Assert.Equal(1L, await r.Count("users"));
        Assert.Equal(1L, await r.Count("sessions"));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'setup.done'"));
    }

    [Fact]
    public async Task A_password_create_and_a_passkey_finish_at_the_same_moment_make_exactly_one_administrator()
    {
        await using var r = await Rig.CreateAsync(optional: true);
        var options = await (await r.BeginAsync(TestKeys.SetupCode, Name)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var credential = r.Device.Register(options, Origin);

        var passkey = r.FinishAsync(TestKeys.SetupCode, Name, credential);
        var password = r.PostAsync(("step", "account"), ("way", "password"), ("code", TestKeys.SetupCode), ("user", "eve"), ("password", TestAccounts.Password));
        var done = await Task.WhenAll(passkey, password);

        Assert.Equal(1, done.Count(d => d.Response.StatusCode == HttpStatusCode.OK));
        Assert.All(done.Where(d => d.Response.StatusCode != HttpStatusCode.OK), d => Assert.Contains(d.Response.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.SeeOther, HttpStatusCode.UnprocessableEntity }));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));
        Assert.Equal(1L, await r.Count("sessions"));
        // a passkey belongs to the administrator there is, and to nobody else
        Assert.Equal(await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed and password_hash = ''"), await r.Count("passkeys"));
    }

    [Fact]
    public async Task At_the_store_two_passkey_finishes_at_the_same_moment_make_one_administrator_even_without_the_code_check()
    {
        // the store alone (no page, no code): two finishes of two pending people at the same moment, the second sees the first's account because the lock holds it back
        await using var r = await Rig.CreateAsync();
        var users = r.Kit.App.Services.GetRequiredService<Base.Accounts.UserStore>();
        var one = await users.CreateAsync("one", "", Totp.NewSecret(), confirmed: false, [], [Roles.Admin], replacePending: false);
        var two = await users.CreateAsync("two", "", Totp.NewSecret(), confirmed: false, [], [Roles.Admin], replacePending: false);
        var key = new PasskeyNew(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(), new byte[] { 4, 5, 6 }, 0, Guid.Empty, false, false);
        var a = users.ConfirmFirstWithPasskeyAsync(one.Id, key, "a", [], DateTimeOffset.UtcNow, () => true);
        var b = users.ConfirmFirstWithPasskeyAsync(two.Id, key with { CredentialId = Enumerable.Range(41, 32).Select(i => (byte)i).ToArray() }, "b", [], DateTimeOffset.UtcNow, () => true);
        var made = await Task.WhenAll(a, b);
        Assert.Equal(1, made.Count(x => x));
        Assert.Equal(1L, await r.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));
    }

    // ---- the choice without script ----

    [Fact]
    public async Task Without_script_the_choice_posts_and_the_server_shows_the_fields_of_the_chosen_way_and_a_passkey_says_it_needs_script()
    {
        await using var r = await Rig.CreateAsync();

        // the default is the passkey: its hint stands, the password field is hidden
        var (_, start) = await r.PostAsync(("step", "welcome"), ("code", TestKeys.SetupCode));
        Assert.Matches("""<div class="way-fields" data-way="password" hidden>""", start);
        Assert.DoesNotMatch("""<div class="way-fields" data-way="passkey" hidden>""", start);
        Assert.Matches("""<button[^>]*name="do" value="way" formnovalidate""", start);                                   // the button of a browser without script

        // the choice: "Password" shows its field and hides the passkey's
        var chosen = await r.PostAsync(("step", "account"), ("do", "way"), ("way", "password"), ("code", TestKeys.SetupCode), ("user", Name));
        Assert.Equal(HttpStatusCode.OK, chosen.Response.StatusCode);
        Assert.Matches("""<div class="way-fields" data-way="passkey" hidden>""", chosen.Html);
        Assert.DoesNotMatch("""<div class="way-fields" data-way="password" hidden>""", chosen.Html);
        Assert.Contains($"value=\"{Name}\"", chosen.Html);                                     // the name stays
        Assert.Equal(0L, await r.Count("users"));                                              // choosing makes nobody

        // the passkey without the answer of a device: nobody is made, and the choice says why
        var noScript = await r.PostAsync(("step", "account"), ("way", "passkey"), ("code", TestKeys.SetupCode), ("user", Name));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noScript.Response.StatusCode);
        Assert.Contains("A passkey needs script in your browser. Choose the password.", noScript.Html);
        Assert.Equal(0L, await r.Count("users"));

        // the password works as it stands (with the second factor required: the key and the codes follow)
        var password = await r.PostAsync(("step", "account"), ("way", "password"), ("code", TestKeys.SetupCode), ("user", Name), ("password", TestAccounts.Password));
        Assert.Equal(HttpStatusCode.OK, password.Response.StatusCode);
        Assert.Equal(RecoveryCodes.Count, StartAppKit.CodesOf(password.Html).Length);
    }

    [Fact]
    public async Task Where_the_app_has_no_address_for_passkeys_the_account_step_offers_the_password_alone_and_the_passkey_door_is_closed()
    {
        await using var r = await Rig.CreateAsync(address: null);
        var (_, account) = await r.PostAsync(("step", "welcome"), ("code", TestKeys.SetupCode));
        Assert.DoesNotContain("name=\"way\"", account);
        Assert.DoesNotContain("<b-passkey", account);
        Assert.Contains("name=\"password\"", account);
        Assert.NotEqual(HttpStatusCode.OK, (await r.BeginAsync(TestKeys.SetupCode, Name)).StatusCode);
        Assert.Equal(0L, await r.Count("users"));
    }

    // ---- the numbering ----

    [Fact]
    public void The_door_steps_are_the_first_two_and_the_guided_steps_of_an_administrator_go_on_from_three()
    {
        Assert.Equal((2, 8), SetupPlan.Numbering(5, admin: true));              // "Step 3 of 8" for the first of five, and the end page is the eighth
        Assert.Equal((0, 5), SetupPlan.Numbering(5, admin: false));             // anybody else's steps start at one
        Assert.Equal(2, SetupPlan.DoorTotal([]));                               // without guided steps the first start is the two door steps
    }
}
