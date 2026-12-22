using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The door as server pages (1.0 step 3, AUTH-01 to AUTH-10, SEC-01 to SEC-04): setup, sign-in with the second factor, a recovery code, sign-out, all through plain forms
/// without script, on the skeleton with a real database. The codes come from the base's own <c>Totp</c> and the clock of the test, which the app shares. Throwaway values only.
/// </summary>
public partial class DoorPageTests
{
    private const string Password = TestAccounts.Password;

    // ---- helpers ----

    private static async Task<(StartAppKit Kit, TestDb Db)> StartAsync(TestDb db, bool https = false) => (await StartAppKit.StartAsync(db, https), db);

    /// <summary>A get as a browser sends it; the language is English so the tests read the English texts.</summary>
    private static HttpRequestMessage Get(StartAppKit kit, string url, string? cookie = null, string language = "en")
    {
        var req = kit.Get(url, cookie is null ? null : "x", extraCookie: null);
        req.Headers.Remove("Cookie");
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        req.Headers.Add("Accept-Language", language);
        return req;
    }

    /// <summary>A form post as the door's own page sends it: the origin of this server and no token (a public page has none).</summary>
    private static HttpRequestMessage Post(StartAppKit kit, string url, IEnumerable<KeyValuePair<string, string>> fields, string? origin = "default", string? cookie = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        if (origin is not null) req.Headers.Add("Origin", origin == "default" ? kit.Origin : origin);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        req.Headers.Add("Accept-Language", "en");
        return req;
    }

    private static KeyValuePair<string, string>[] Fields(params (string, string)[] pairs) => [.. pairs.Select(p => new KeyValuePair<string, string>(p.Item1, p.Item2))];

    private static async Task<(HttpResponseMessage Response, string Html)> Send(StartAppKit kit, HttpRequestMessage req)
    {
        var response = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static string CookieValue(HttpResponseMessage r, string name = StartAppKit.Cookie) => StartAppKit.SetCookie(r, name).Value ?? "";

    [GeneratedRegex("""<div class="notice-text">(.*?)</div>""")]
    private static partial Regex NoticeText();

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")]
    private static partial Regex SecretText();

    [GeneratedRegex("""<span>([A-Z0-9]{4}(?:-[A-Z0-9]{4}){3})</span>""")]
    private static partial Regex RecoveryCode();

    [GeneratedRegex("""<input type="hidden" name="([^"]+)" value="([^"]*)">""")]
    private static partial Regex Hidden();

    [GeneratedRegex("""<path d="([^"]*)" fill="#000">""")]
    private static partial Regex QrPath();

    private static string Notice(string html) => WebUtility.HtmlDecode(NoticeText().Match(html).Groups[1].Value);

    private static Dictionary<string, string> HiddenFields(string html) => Hidden().Matches(html).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value));

    /// <summary>The first account made by the logic itself, as a person who has been through the setup; the shared clock then moves to the next step, so the next code is fresh.</summary>
    private static async Task<(string Secret, string[] Recovery)> AccountAsync(StartAppKit kit, string user = "jul")
    {
        var (secret, _, recovery) = await kit.Accounts.SetUpAsync(user);
        await kit.Db.ExecAsync("delete from sessions");                          // the logic signed the person in; the tests sign in through the page
        kit.Accounts.NextStep();
        return (secret, recovery);
    }

    private static KeyValuePair<string, string>[] SignInFields(string user, string password, string code, params (string, string)[] more) =>
        Fields([("user", user), ("password", password), ("code", code), .. more]);

    /// <summary>
    /// A person who signs in as a browser does, in two steps (decision 417): name and password to <c>/sign-in</c>, then, when that led to the second step with its cookie, the code to <c>/sign-in/code</c>. The answer is the last one: the second step's, or the first
    /// step's when the password was refused. <c>next</c> and <c>recovery</c> go where a page writes them.
    /// </summary>
    private static async Task<HttpResponseMessage> SignInFull(StartAppKit kit, KeyValuePair<string, string>[] fields)
    {
        string? Of(string name) => fields.Where(f => f.Key == name).Select(f => f.Value).FirstOrDefault();
        var first = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields(("user", Of("user") ?? ""), ("password", Of("password") ?? "")).Concat(Of("next") is { } n ? [new KeyValuePair<string, string>("next", n)] : [])), TestContext.Current.CancellationToken);
        if (first.StatusCode != HttpStatusCode.SeeOther || !(first.Headers.Location?.OriginalString.StartsWith("/sign-in/code") ?? false)) return first;
        var name = StartAppKit.SetCookie(first, StepCookie).Value is not null ? StepCookie : StartAppKit.SecureStepCookie;
        var step = StartAppKit.SetCookie(first, name).Value ?? "";
        return await kit.Client.SendAsync(Post(kit, "/sign-in/code", Fields(("code", Of("code") ?? "")).Concat(fields.Where(f => f.Key is "next" or "recovery")), cookie: name + "=" + step), TestContext.Current.CancellationToken);
    }

    /// <summary>Step 1 only: the password was right, and the cookie of the pending step comes back as a <c>Cookie</c> header value (<c>name=value</c>).</summary>
    private static async Task<string> BeginStepAsync(StartAppKit kit, string user, string password, string? next = null)
    {
        var first = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields([("user", user), ("password", password), .. next is null ? Array.Empty<(string, string)>() : [("next", next)]])), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, first.StatusCode);
        var name = StartAppKit.SetCookie(first, StepCookie).Value is not null ? StepCookie : StartAppKit.SecureStepCookie;
        return name + "=" + StartAppKit.SetCookie(first, name).Value;
    }

    private static async Task<(HttpResponseMessage Response, string Html)> SendFull(StartAppKit kit, KeyValuePair<string, string>[] fields)
    {
        var response = await SignInFull(kit, fields);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private const string StepCookie = StartAppKit.StepCookie;

    private static Task<long> Users(TestDb db) => db.ScalarAsync<long>("select count(*) from users");
    private static Task<long> Sessions(TestDb db) => db.ScalarAsync<long>("select count(*) from sessions");

    // ---- a fresh installation ----

    [Fact]
    public async Task A_fresh_installation_leads_from_the_start_page_to_the_sign_in_and_on_to_the_setup()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;

        var start = await kit.Client.SendAsync(Get(kit, "/"));
        Assert.Equal(HttpStatusCode.SeeOther, start.StatusCode);
        Assert.Equal("/sign-in?next=%2F", start.Headers.Location!.OriginalString);

        var signIn = await kit.Client.SendAsync(Get(kit, "/sign-in?next=%2F"));
        Assert.Equal(HttpStatusCode.SeeOther, signIn.StatusCode);
        Assert.Equal("/setup", signIn.Headers.Location!.OriginalString);

        var (setup, html) = await Send(kit, Get(kit, "/setup"));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Contains("<form class=\"auth-form\" method=\"post\" action=\"/setup\">", html);
        Assert.Contains("<main class=\"auth\"><div class=\"auth-card\">", html);
        Assert.Contains("Welcome to Start App", html);                            // the page before step 1: the code, in the frame of the wizard
        // the code has a visible label and the hint where it stands (the owner's wizard)
        Assert.Matches("""<label[^>]*for="f-code">Setup code</label>""", html);
        Assert.Contains("placeholder=\"Setup code from the log\"", html);
        Assert.Contains("You enter it only this once.", html);
        Assert.DoesNotContain("type=\"password\"", html);                         // the password is asked at step 2, not here
    }

    [Fact]
    public async Task The_setup_through_two_forms_without_script_ends_signed_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;

        // before step 1 the code of the log; step 1 Welcome; step 2 Account (a name, a password), then the key and the codes
        var code = await Send(kit, Post(kit, "/setup", Fields(("code", TestKeys.SetupCode))));
        Assert.Contains("aria-label=\"Step 1 of 2\"", code.Html);
        Assert.Contains("name=\"zone\"", code.Html);
        var welcome = await Send(kit, Post(kit, "/setup", Fields(("step", "welcome"), ("code", TestKeys.SetupCode), ("lang", "en"), ("zone", "Europe/Berlin"))));
        Assert.Contains("name=\"user\"", welcome.Html);
        Assert.Contains("value=\"Europe/Berlin\"", welcome.Html);                // what was chosen travels on
        var (first, step2) = await Send(kit, Post(kit, "/setup", Fields(("step", "account"), ("code", TestKeys.SetupCode), ("lang", "en"), ("zone", "Europe/Berlin"), ("user", "jul"), ("password", Password))));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);                       // the answer, never a redirect
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Contains("aria-label=\"Step 2 of 2\"", step2);
        Assert.Contains("Second factor", step2);

        // what must be shown once: the key as text, the QR code of the authenticator address, ten recovery codes
        var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
        Assert.Matches("^[A-Z2-7]{20,}$", secret);
        var recovery = RecoveryCode().Matches(step2).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(RecoveryCodes.Count, recovery.Length);
        Assert.Equal(Qr.PathData(Qr.Matrix(Totp.Uri("Start App", "jul", secret))), WebUtility.HtmlDecode(QrPath().Match(step2).Groups[1].Value));
        Assert.Contains("role=\"img\" aria-label=\"QR code for the authenticator app\"", step2);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/(?:kit|c/[A-Za-z]+)\.js"")", step2);      // the door has no script of its own; the kit's one file (the eye and Copy, 1.3.1) is the only one it may link

        // what travels again: the setup code and the name, as hidden fields, and the step
        var hidden = HiddenFields(step2);
        Assert.Equal(("totp", TestKeys.SetupCode, "jul"), (hidden["step"], hidden["code"], hidden["user"]));
        Assert.DoesNotContain(Password, step2);
        Assert.Equal(1L, await Users(db));                                       // not confirmed yet: nobody can sign in with it

        // without ticking "I have saved the codes" the form shows again and nothing is confirmed
        var unticked = await Send(kit, Post(kit, "/setup", Fields(("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", kit.Accounts.Code(secret)))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unticked.Response.StatusCode);
        Assert.Equal(0L, await Sessions(db));

        // step 2: the first code. A wrong one shows the step again, at the code's own field
        var wrong = await Send(kit, Post(kit, "/setup", Fields(("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", "000000"), ("saved", "1"))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The code is not right.", wrong.Html);
        Assert.Contains("aria-invalid=\"true\"", wrong.Html);
        Assert.DoesNotContain(secret, wrong.Html);                               // the key is not rendered a second time
        Assert.Equal(0L, await Sessions(db));

        var done = await Send(kit, Post(kit, "/setup", Fields(("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", kit.Accounts.Code(secret)), ("saved", "1"))));
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/", done.Response.Headers.Location!.OriginalString);
        var cookie = CookieValue(done.Response);
        Assert.NotEmpty(cookie);

        var home = await Send(kit, Get(kit, "/", StartAppKit.Cookie + "=" + cookie));
        Assert.Equal(HttpStatusCode.OK, home.Response.StatusCode);              // the first person is the administrator: every permission
        Assert.Contains("Things to remember", home.Html);
        Assert.Equal(1L, await Sessions(db));

        // the recovery codes of step 2 are the ones the account has
        Assert.Equal(RecoveryCodes.Count, await db.ScalarAsync<long>("select count(*) from recovery_codes where user_id = (select id from users)"));
    }

    [Fact]
    public async Task A_wrong_setup_code_is_refused_and_guessing_locks_the_door_for_a_while()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;

        var wrong = await Send(kit, Post(kit, "/setup", Fields(("step", "account"), ("code", "WRONG-CODE-0000"), ("user", "jul"), ("password", Password))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Contains("The setup code is not right. It stands in the log of the server.", wrong.Html);
        Assert.DoesNotContain(Password, wrong.Html);                             // the password is never given back

        for (var i = 0; i < 5; i++) await Send(kit, Post(kit, "/setup", Fields(("step", "account"), ("code", "WRONG-CODE-000" + i), ("user", "jul"), ("password", Password))));
        // after five wrong codes even the right one waits (AUTH-05)
        var locked = await Send(kit, Post(kit, "/setup", Fields(("step", "account"), ("code", TestKeys.SetupCode), ("user", "jul"), ("password", Password))));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.Matches(@"Too many attempts\. Please try again in \d+ seconds\.", Notice(locked.Html));
        Assert.NotNull(locked.Response.Headers.RetryAfter);
        Assert.Equal(0L, await Users(db));

        // a weak password and a bad name stand at their fields, with the same words as the 0.x door
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var (kit2, _) = await StartAsync(db2);
        await using var _2 = kit2;
        var weak = await Send(kit2, Post(kit2, "/setup", Fields(("step", "account"), ("code", TestKeys.SetupCode), ("user", "bad name!"), ("password", "short"))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.Response.StatusCode);
        Assert.Contains("1 to 32 characters of a-z, 0-9, dot, dash and underscore.", weak.Html);
        Assert.Equal(0L, await Users(db2));
    }

    [Fact]
    public async Task The_setup_is_closed_once_an_account_exists_for_a_visit_and_for_a_post()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit);

        var visit = await kit.Client.SendAsync(Get(kit, "/setup"));
        Assert.Equal(HttpStatusCode.SeeOther, visit.StatusCode);
        Assert.Equal("/sign-in", visit.Headers.Location!.OriginalString);

        foreach (var fields in new[] { Fields(("code", TestKeys.SetupCode), ("user", "evil"), ("password", Password)), Fields(("step", "2"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", "123456"), ("saved", "1")) })
        {
            var post = await kit.Client.SendAsync(Post(kit, "/setup", fields));
            Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        }
        Assert.Equal(1L, await Users(db));
        Assert.Equal(0L, await Sessions(db));

        // the sign-in page is a sign-in page again, not a redirect to the setup
        var (signIn, html) = await Send(kit, Get(kit, "/sign-in"));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains("action=\"/sign-in\"", html);
    }

    // ---- sign-in ----

    [Fact]
    public async Task A_sign_in_with_password_and_code_sets_the_cookie_and_leads_to_a_local_next_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var (page, form) = await Send(kit, Get(kit, "/sign-in?next=%2F%3Fafter%3Dabc"));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/?after=abc", HiddenFields(form)["next"]);                 // the way to the next page travels with the form

        var ok = await SendFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret), ("next", "/?after=abc")));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Response.StatusCode);
        Assert.Equal("/?after=abc", ok.Response.Headers.Location!.OriginalString);
        Assert.Equal("no-store", ok.Response.Headers.CacheControl?.ToString());

        var (value, header) = StartAppKit.SetCookie(ok.Response, StartAppKit.Cookie);
        Assert.False(string.IsNullOrEmpty(value));
        Assert.Contains("httponly", header!.ToLowerInvariant());
        Assert.Contains("samesite=strict", header.ToLowerInvariant());
        Assert.Contains("path=/", header.ToLowerInvariant());
        Assert.Contains("max-age=", header.ToLowerInvariant());
        Assert.DoesNotContain("secure", header.ToLowerInvariant());              // plain http on this machine
        Assert.Equal(1L, await Sessions(db));
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Get(kit, "/", StartAppKit.Cookie + "=" + value))).StatusCode);
    }

    [Fact]
    public async Task Over_https_the_cookie_is_secure_and_carries_the_host_prefix()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db, https: true);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        var ok = await SendFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Response.StatusCode);
        var (_, header) = StartAppKit.SetCookie(ok.Response, StartAppKit.SecureCookie);
        Assert.NotNull(header);
        var lower = header!.ToLowerInvariant();
        Assert.Contains("secure", lower);
        Assert.Contains("httponly", lower);
        Assert.Contains("samesite=strict", lower);
        Assert.Contains("strict-transport-security", string.Join(' ', ok.Response.Headers.Select(h => h.Key.ToLowerInvariant())));
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("evil")]
    public async Task A_next_page_outside_this_server_is_ignored(string next)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        // in the address: not even written into the form
        var (_, form) = await Send(kit, Get(kit, "/sign-in?next=" + Uri.EscapeDataString(next)));
        Assert.False(HiddenFields(form).ContainsKey("next"));
        // in the form: the sign-in works and leads to the start
        var ok = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret), ("next", next)));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/", ok.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_wrong_name_a_wrong_password_and_a_wrong_code_look_exactly_alike_and_keep_only_the_name()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var code = kit.Accounts.Code(secret);
        const string Wrong = "wrong horse battery staple";

        var wrongName = await SendFull(kit, SignInFields("nobody", Password, code));
        var wrongPassword = await SendFull(kit, SignInFields("jul", Wrong, code));
        // the right password with a wrong code: step 2
        var step = await BeginStepAsync(kit, "jul", Password);
        var wrongCode = await Send(kit, Post(kit, "/sign-in/code", Fields(("code", "000000")), cookie: step));

        foreach (var attempt in new[] { wrongName, wrongPassword, wrongCode })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, attempt.Response.StatusCode);
            Assert.Equal("Sign-in failed. Check your entries.", Notice(attempt.Html));
            Assert.Contains("role=\"alert\"", attempt.Html);
            Assert.DoesNotContain(Password, attempt.Html);
            Assert.DoesNotContain(Wrong, attempt.Html);
            Assert.DoesNotContain(code, attempt.Html);
            Assert.DoesNotContain("000000", attempt.Html);
            Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/(?:kit|c/[A-Za-z]+)\.js"")", attempt.Html);      // the door has no script of its own; the kit's one file (the eye and Copy, 1.3.1) is the only one it may link
            Assert.Null(StartAppKit.SetCookie(attempt.Response, StartAppKit.Cookie).Value);
        }
        Assert.Contains("value=\"nobody\"", wrongName.Html);
        Assert.Contains("value=\"jul\"", wrongPassword.Html);
        // a wrong name and a wrong password are the same page, down to the byte, apart from the name that comes back; the password comes back empty
        Assert.Equal(wrongName.Html.Replace("value=\"nobody\"", "value=\"jul\""), wrongPassword.Html);
        Assert.Matches(@"id=""f-password"" name=""password"" type=""password"" value=""""", wrongPassword.Html);
        // the second step shows no name and no password at all, and the code comes back empty
        Assert.DoesNotContain("name=\"user\"", wrongCode.Html);
        Assert.DoesNotContain("name=\"password\"", wrongCode.Html);
        Assert.Matches(@"id=""f-code"" name=""code"" type=""text"" value=""""", wrongCode.Html);
        Assert.Equal(0L, await Sessions(db));

        // the page of a failed first step is the same page as the first one, apart from the notice
        var fresh = await Send(kit, Get(kit, "/sign-in"));
        Assert.Equal(wrongName.Html.Replace(" value=\"nobody\"", " value=\"\"").Replace(NoticeBlock(wrongName.Html), ""), fresh.Html);
    }

    private static string NoticeBlock(string html) => Regex.Match(html, """<div class="auth-note">.*?</div></div></div>""").Value;

    [Fact]
    public async Task Repeated_failures_show_the_lockout_with_the_time_to_wait()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SignInFull(kit, SignInFields("jul", "wrong horse battery staple", "000000"))).StatusCode);

        // now even the right answer waits, and the page says for how long (30 seconds at first)
        var locked = await SendFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.Equal("Too many attempts. Please try again in 30 seconds.", Notice(locked.Html));
        Assert.Equal("30", locked.Response.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ToString());
        Assert.Equal(0L, await Sessions(db));

        // when the wait is over the right answer signs in
        kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(31));
        var ok = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_signs_in_once_and_not_twice_and_has_its_own_field()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (_, recovery) = await AccountAsync(kit);

        // the number keyboard of the normal page, a plain text field on the page for a recovery code, a link between them (decision 79 did it with script); both are the second step (decision 417)
        var step = await BeginStepAsync(kit, "jul", Password);
        var normal = (await Send(kit, Get(kit, "/sign-in/code", step))).Html;
        Assert.Contains("inputmode=\"numeric\"", normal);
        Assert.Contains("<a class=\"quiet-link\" href=\"/sign-in/code?recovery=1\">Use a recovery code instead</a>", normal);
        var plain = (await Send(kit, Get(kit, "/sign-in/code?recovery=1&next=%2F", step))).Html;
        Assert.DoesNotContain("inputmode", plain);
        Assert.Contains("placeholder=\"Recovery code\"", plain);
        Assert.Contains("<a class=\"quiet-link\" href=\"/sign-in/code?next=%2F\">Use the code from the app instead</a>", plain);
        Assert.Equal("1", HiddenFields(plain)["recovery"]);
        // the first step has no field for a code at all
        Assert.DoesNotContain("name=\"code\"", (await Send(kit, Get(kit, "/sign-in"))).Html);

        var first = await SendFull(kit, SignInFields("jul", Password, recovery[0], ("recovery", "1")));
        Assert.Equal(HttpStatusCode.SeeOther, first.Response.StatusCode);
        Assert.Equal(1L, await Sessions(db));

        var second = await SendFull(kit, SignInFields("jul", Password, recovery[0], ("recovery", "1")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.Response.StatusCode);
        Assert.Equal("Sign-in failed. Check your entries.", Notice(second.Html));
        Assert.DoesNotContain("inputmode", second.Html);                         // the failed page stays in the mode the person was in
        Assert.Equal(1L, await Sessions(db));

        // another code works, and in the same form the one before the person has spaces in it
        Assert.Equal(HttpStatusCode.SeeOther, (await SignInFull(kit, SignInFields("jul", Password, recovery[1].ToLowerInvariant().Replace("-", " ")))).StatusCode);
    }

    [Fact]
    public async Task A_signed_in_person_who_opens_the_sign_in_or_the_setup_goes_to_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var ok = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        var cookie = StartAppKit.Cookie + "=" + CookieValue(ok);

        var signIn = await kit.Client.SendAsync(Get(kit, "/sign-in?next=%2Fabout", cookie));
        Assert.Equal(HttpStatusCode.SeeOther, signIn.StatusCode);
        Assert.Equal("/", signIn.Headers.Location!.OriginalString);
        var setup = await kit.Client.SendAsync(Get(kit, "/setup", cookie));
        Assert.Equal(HttpStatusCode.SeeOther, setup.StatusCode);
        Assert.Equal("/sign-in", setup.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_door_speaks_the_language_of_the_browser_and_has_the_same_keys_in_german()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit);

        var de = (await Send(kit, Get(kit, "/sign-in", language: "de-DE,de;q=0.9"))).Html;
        Assert.Contains("lang=\"de\"", de);
        Assert.Contains(">Weiter<", de);
        var en = (await Send(kit, Get(kit, "/sign-in", language: "en-US,en;q=0.9"))).Html;
        Assert.Contains("lang=\"en\"", en);
        Assert.Contains(">Next<", en);
        // the second step has its words in both languages as well
        var step = await BeginStepAsync(kit, "jul", Password);
        var deStep = (await Send(kit, Get(kit, "/sign-in/code", step, "de-DE,de;q=0.9"))).Html;
        Assert.Contains("placeholder=\"Code aus der App (6 Ziffern)\"", deStep);
        Assert.Contains("Stattdessen Wiederherstellungscode", deStep);
        Assert.Contains("placeholder=\"Code from the app (6 digits)\"", (await Send(kit, Get(kit, "/sign-in/code", step, "en-US,en;q=0.9"))).Html);
        // the mark of the app: its icon drawn from the same glyphs as the installed icon
        Assert.Matches("""<span class="btile"><svg class="icon" viewbox="0 0 24 24" aria-hidden="true" focusable="false">(<(path|circle|rect)[^>]*></(path|circle|rect)>)+</svg></span>""", en);
        Assert.Contains("A small list of things to remember.", en);              // the line under the title: the description of the app
        Assert.Contains("Eine kleine Liste von Dingen, die man nicht vergessen will.", de);
    }

    [Fact]
    public void Every_icon_of_the_look_can_be_the_mark_of_an_app_on_the_door()
    {
        var names = Base.Ui.IconSprite.Names.Where(n => !n.EndsWith("-filled", StringComparison.Ordinal) && !n.StartsWith("brand-", StringComparison.Ordinal)).ToArray();
        Assert.True(names.Length > 60, "icons found: " + names.Length);
        foreach (var name in names)
            _ = new Glyph(Base.Web.Pwa.Glyph(name));                                    // throws on a part or an attribute the writer does not know
    }

    // ---- sign-out ----

    [Fact]
    public async Task Sign_out_ends_the_session_on_the_server_clears_the_cookie_and_leads_to_the_sign_in()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var signIn = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        var cookie = StartAppKit.Cookie + "=" + CookieValue(signIn);
        var token = await db.ScalarAsync<string>("select form_token from sessions");

        // the page has the button: a small form with the token of the session
        var (_, home) = await Send(kit, Get(kit, "/settings", cookie));
        Assert.Contains("<form method=\"post\" action=\"/sign-out\"><input type=\"hidden\" name=\"_token\" value=\"" + token + "\">", home);       // the last entry of the settings menu
        Assert.Contains("Sign out</span></button>", home);

        // a get is no sign-out (a link must never do it)
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(Get(kit, "/sign-out", cookie))).StatusCode);
        // without the token, with a wrong one, with a foreign origin, without a session: refused, and the session stays
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, "/sign-out", [], cookie: cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", "wrong")), cookie: cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", token)), origin: "https://evil.example", cookie: cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", token))))).StatusCode);
        Assert.Equal(1L, await Sessions(db));

        var out_ = await Send(kit, Post(kit, "/sign-out", Fields(("_token", token)), cookie: cookie));
        Assert.Equal(HttpStatusCode.SeeOther, out_.Response.StatusCode);
        Assert.Equal("/sign-in", out_.Response.Headers.Location!.OriginalString);
        Assert.Equal(0L, await Sessions(db));
        var (cleared, header) = StartAppKit.SetCookie(out_.Response, StartAppKit.Cookie);
        Assert.Equal("", cleared);                                                // the cookie is cleared ...
        Assert.Contains("max-age=0", header!.ToLowerInvariant());
        Assert.Contains("httponly", header.ToLowerInvariant());
        Assert.Equal("\"cache\", \"storage\"", string.Join(", ", out_.Response.Headers.GetValues("Clear-Site-Data")));    // nothing of the person stays in the browser (decision 615)
        // ... and the old value is worth nothing even if somebody kept it
        var after = await kit.Client.SendAsync(Get(kit, "/", cookie));
        Assert.Equal(HttpStatusCode.SeeOther, after.StatusCode);
        Assert.StartsWith("/sign-in", after.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", token)), cookie: cookie))).StatusCode);
        // the history knows it
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'logout' and user_name = 'jul'"));
    }

    [Fact]
    public async Task The_sign_in_speaks_the_language_cookie_of_the_device_and_the_sign_out_sets_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);

        // the browser asks for English; the cookie of the device says German: German wins, and only de or en are taken
        var (_, german) = await Send(kit, Get(kit, "/sign-in", "startapp_lang=de"));
        Assert.Contains("lang=\"de\"", german);
        var (_, english) = await Send(kit, Get(kit, "/sign-in", "startapp_lang=xx"));
        Assert.Contains("lang=\"en\"", english);
        var (_, plain) = await Send(kit, Get(kit, "/sign-in"));
        Assert.Contains("lang=\"en\"", plain);

        // the sign-out sets it, plain and SameSite=Lax (a return from the hub's sign-out comes from another site)
        var signIn = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        var cookie = StartAppKit.Cookie + "=" + CookieValue(signIn);
        var token = await db.ScalarAsync<string>("select form_token from sessions");
        var out_ = await Send(kit, Post(kit, "/sign-out", Fields(("_token", token)), cookie: cookie));
        var (value, header) = StartAppKit.SetCookie(out_.Response, "startapp_lang");
        Assert.Equal("en", value);
        Assert.Contains("samesite=lax", header!.ToLowerInvariant());
    }

    [Theory]
    [InlineData("de", "de")]
    [InlineData("en", "en")]
    [InlineData("DE", null)]
    [InlineData("de-DE", null)]
    [InlineData("<script>", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_language_cookie_holds_only_de_or_en(string? raw, string? expected) => Assert.Equal(expected, Cookies.LanguageValue(raw));

    // ---- limits and guards ----

    [Theory]
    [InlineData("/sign-in")]
    [InlineData("/setup")]
    public async Task A_body_over_4_KiB_is_refused_with_413_before_anything_is_read(string url)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        await AccountAsync(kit, "jul");

        var big = await kit.Client.SendAsync(Post(kit, url, Fields(("user", new string('a', 5000)), ("password", "x"), ("code", "1"))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        // a body just under the limit is read (and refused for what it says, not for its size)
        var ok = await kit.Client.SendAsync(Post(kit, "/sign-in", Fields(("user", new string('a', 3000)), ("password", "x"), ("code", "1"))));
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, ok.StatusCode);
        // a body of unknown length is cut off while it is read
        var chunked = Post(kit, url, []);
        chunked.Content = new StreamContent(new MemoryStream(System.Text.Encoding.ASCII.GetBytes("user=" + new string('a', 6000))));
        chunked.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        chunked.Headers.TransferEncodingChunked = true;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(chunked)).StatusCode);
    }

    [Theory]
    [InlineData("/sign-in")]
    [InlineData("/setup")]
    public async Task A_foreign_or_missing_origin_on_a_door_post_is_refused_before_anything_runs(string url)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (secret, _) = await AccountAsync(kit);
        var fields = SignInFields("jul", Password, kit.Accounts.Code(secret));

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, url, fields, origin: "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, url, fields, origin: "http://localhost.evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Post(kit, url, fields, origin: null))).StatusCode);
        var crossSite = Post(kit, url, fields);
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(crossSite)).StatusCode);
        Assert.Equal(0L, await Sessions(db));
    }

    [Fact]
    public async Task No_door_page_has_script_an_inline_style_or_a_handler_and_every_one_has_the_security_headers()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var pages = new List<(string Name, HttpResponseMessage Response, string Html)>();
        async Task Add(string name, HttpRequestMessage req) { var (r, h) = await Send(kit, req); pages.Add((name, r, h)); }

        // while the setup is open: the first step, its failures, the second step, its failure
        await Add("setup before step 1", Get(kit, "/setup"));
        await Add("setup step 1", Post(kit, "/setup", Fields(("code", TestKeys.SetupCode))));
        await Add("setup step 2 account", Post(kit, "/setup", Fields(("step", "welcome"), ("code", TestKeys.SetupCode))));
        await Add("setup step 1, wrong code", Post(kit, "/setup", Fields(("step", "account"), ("code", "WRONG"), ("user", "jul"), ("password", Password))));
        await Add("setup step 2", Post(kit, "/setup", Fields(("step", "account"), ("code", TestKeys.SetupCode), ("user", "jul"), ("password", Password))));
        await Add("setup step 2, wrong code", Post(kit, "/setup", Fields(("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", "000000"), ("saved", "1"))));
        // once an account exists: the sign-in, in both modes, and its failure and lockout
        var seeded = await AccountAsync(kit, "ann");
        await Add("sign-in", Get(kit, "/sign-in?next=%2F"));
        await Add("sign-in, recovery", Get(kit, "/sign-in?recovery=1"));
        await Add("sign-in, failed", Post(kit, "/sign-in", SignInFields("ann", "wrong horse battery staple", "000000")));
        for (var i = 0; i < 5; i++) await SignInFull(kit, SignInFields("ann", "wrong horse battery staple", "000000"));
        await Add("sign-in, locked", Post(kit, "/sign-in", SignInFields("ann", Password, kit.Accounts.Code(seeded.Secret))));

        Assert.Equal(10, pages.Count);
        foreach (var (name, response, html) in pages)
        {
            Assert.True(html.Length > 500, name);
            Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/(?:kit|c/[A-Za-z]+)\.js"")", html);      // the door has no script of its own; the kit's one file (the eye and Copy, 1.3.1) is the only one it may link
            Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"\sstyle\s*=", html);
            Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
            Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
            // the look of the base, from this server only
            Assert.Matches("""<link rel="stylesheet" href="/a/[0-9a-f]{16}/tokens\.css">""", html);
            Assert.Matches("""<main class="auth">(<div class="auth-pair">)?<div class="auth-card[ "]""", html);
            Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            var headers = response.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(SecurityHeaders.Csp, headers["Content-Security-Policy"]);
            Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
            Assert.Equal("DENY", headers["X-Frame-Options"]);
            Assert.Equal("no-referrer", headers["Referrer-Policy"]);
            Assert.Equal("same-origin", headers["Cross-Origin-Opener-Policy"]);
            Assert.Contains("camera=()", headers["Permissions-Policy"]);
        }
    }

    // ---- the budgets of the door ----

    [Fact]
    public async Task The_door_pages_keep_their_budgets_by_count()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;

        // while the setup is open the sign-in page asks one read (is the setup open) and leads on
        var open = await kit.Client.SendAsync(Get(kit, "/sign-in"));
        Assert.Equal("calls=1, trips=1, statements=1, wtrips=0, wstatements=0", StartAppKit.Numbers(open));
        var setup = await kit.Client.SendAsync(Get(kit, "/setup"));
        Assert.Equal("calls=1, trips=1, statements=1, wtrips=0, wstatements=0", StartAppKit.Numbers(setup));

        var (secret, _) = await AccountAsync(kit);
        // the sign-in page: no session, one read and the name of the hub (from memory: a call, no trip); a cookie that no row knows costs the one trip of the caller more
        var page = await kit.Client.SendAsync(Get(kit, "/sign-in"));
        Assert.Equal("calls=2, trips=1, statements=1, wtrips=0, wstatements=0", StartAppKit.Numbers(page));
        var stale = await kit.Client.SendAsync(Get(kit, "/sign-in", StartAppKit.Cookie + "=no-such-session"));
        Assert.Equal("calls=2, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(stale));
        // a sign-in is Op.Execute: the hash of the password is exempt from the time budget (PERF-01) and the logic owns its connections, which are counted since 1.0.2 (PERF-02): the person, the recovery code, the session, the audit line and its trimming, the count of the codes
        var ok = await SignInFull(kit, SignInFields("jul", Password, kit.Accounts.Code(secret)));
        Assert.Equal("calls=1, trips=8, statements=8, wtrips=0, wstatements=0", StartAppKit.Numbers(ok));
        // a failed one shows the page again: the page is loaded again for the answer (one read and the hub's name)
        var failed = await SignInFull(kit, SignInFields("jul", "wrong horse battery staple", "000000"));
        Assert.Equal("calls=3, trips=4, statements=4, wtrips=0, wstatements=0", StartAppKit.Numbers(failed));
        // a sign-out: one read for the caller, then the logic's own statements on connections of their own (counted since 1.0.2)
        var cookie = StartAppKit.Cookie + "=" + CookieValue(ok);
        var token = await db.ScalarAsync<string>("select form_token from sessions");
        var signOut = await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", token)), cookie: cookie));
        Assert.Equal("calls=1, trips=4, statements=4, wtrips=0, wstatements=0", StartAppKit.Numbers(signOut));
    }

    // ---- what the log must not hold ----

    [Fact]
    public async Task The_log_never_holds_a_password_a_code_a_secret_or_a_session_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var secrets = new List<string>();

        // the whole setup, a failed and a good sign-in, a recovery code, a sign-out
        var step2 = (await Send(kit, Post(kit, "/setup", Fields(("step", "account"), ("code", TestKeys.SetupCode), ("user", "jul"), ("password", Password))))).Html;
        var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
        var recovery = RecoveryCode().Matches(step2).Select(m => m.Groups[1].Value).ToArray();
        var setupCode = kit.Accounts.Code(secret);
        var done = await kit.Client.SendAsync(Post(kit, "/setup", Fields(("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", setupCode), ("saved", "1"))));
        secrets.AddRange([Password, secret, setupCode, CookieValue(done), .. recovery]);

        kit.Accounts.NextStep();
        const string Wrong = "wrong horse battery staple";
        await SignInFull(kit, SignInFields("jul", Wrong, "654321"));
        secrets.AddRange([Wrong, "654321"]);

        var code = kit.Accounts.Code(secret);
        var ok = await SignInFull(kit, SignInFields("jul", Password, code));
        var cookie = CookieValue(ok);
        var token = await db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(cookie));
        secrets.AddRange([code, cookie, token]);
        var byRecovery = await SignInFull(kit, SignInFields("jul", Password, recovery[3]));
        secrets.Add(CookieValue(byRecovery));
        await kit.Client.SendAsync(Post(kit, "/sign-out", Fields(("_token", token)), cookie: StartAppKit.Cookie + "=" + cookie));

        var log = kit.Logs.All;
        Assert.Contains("Signed in: jul", log);                                   // the log does say that somebody signed in ...
        Assert.Contains("Sign-in failed for jul", log);
        foreach (var secretValue in secrets.Where(s => s.Length > 0).Distinct())
            Assert.DoesNotContain(secretValue, log);                              // ... and none of what only the person may know
    }
}
