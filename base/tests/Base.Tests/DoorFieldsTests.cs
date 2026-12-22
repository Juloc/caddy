using System.Net;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// 1.3.1: the three things the owner missed on his first accounts. A password has an eye (a plain button that script turns on); a six-digit code is ONE input with the attributes of a one-time code (autofill and paste work);
/// the recovery codes, shown once, have a download link whose file the SERVER wrote. The file holds the app's name, the date and the codes, nothing else, and it exists only on the answer that shows the codes (AUTH-07).
/// </summary>
public partial class DoorFieldsTests
{
    private const string Password = TestAccounts.Password;

    [GeneratedRegex("""<a class="btn ghost rc-download" download="([^"]*)" href="data:text/plain;charset=utf-8,([^"]*)">""")]
    private static partial Regex Download();

    private static string[] FileLines(string html)
    {
        var m = Download().Match(html);
        Assert.True(m.Success, "the page has no download link");
        Assert.Equal("recovery-codes.txt", m.Groups[1].Value);
        return Uri.UnescapeDataString(m.Groups[2].Value).Split('\n');
    }

    private static HttpRequestMessage Post(StartAppKit kit, string url, params (string, string)[] fields)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        req.Headers.Add("Origin", kit.Origin);
        req.Headers.Add("Accept-Language", "en");
        return req;
    }

    [Fact]
    public async Task The_setup_gives_the_password_an_eye_and_the_code_one_input_and_the_codes_a_file_of_exactly_the_codes_on_the_answer_that_shows_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);

        // the account step: the password has the eye, a real button, and the password manager still knows the field
        var step1 = await (await kit.Client.SendAsync(Post(kit, "/setup", ("step", "welcome"), ("code", TestKeys.SetupCode)), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("<div class=\"input-group pw\">", step1);
        Assert.Matches("""<button class="btn ghost field-h icon-only pw-eye" type="button" aria-pressed="false" aria-controls="f-password" aria-label="[^"]+" title="[^"]+">""", step1);
        Assert.Contains("autocomplete=\"new-password\"", step1);
        Assert.DoesNotContain("download=", step1);                                // the codes do not exist yet

        // step 2: one input for the six digits, with every attribute of a one-time code; the recovery code of the sign-in is not this field
        var first = await kit.Client.SendAsync(Post(kit, "/setup", ("step", "account"), ("code", TestKeys.SetupCode), ("user", "jul"), ("password", Password)), TestContext.Current.CancellationToken);
        var step2 = await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());          // the answer that carries the file is never kept
        Assert.Matches("""<input class="input code" id="f-totp"[^>]*type="text"[^>]*>""", step2);
        var input = Regex.Match(step2, """<input class="input code" id="f-totp"[^>]*>""").Value;
        foreach (var part in new[] { "autocomplete=\"one-time-code\"", "inputmode=\"numeric\"", "maxlength=\"6\"", "pattern=\"[0-9]{6}\"" }) Assert.Contains(part, input);
        Assert.Single(Regex.Matches(step2, "name=\"totp\""));                      // ONE input, not six

        // the file: the name of the app, the date, an empty line, one code per line. Exactly the codes, no key, no password, no setup code.
        var shown = StartAppKit.CodesOf(step2);
        Assert.Equal(Base.Accounts.RecoveryCodes.Count, shown.Length);
        var lines = FileLines(step2);
        Assert.Equal("Start App", lines[0]);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", lines[1]);
        Assert.Equal("", lines[2]);
        Assert.Equal(shown, lines[3..^1]);
        Assert.Equal("", lines[^1]);
        var secret = StartAppKit.SecretOf(step2)!;
        var all = string.Join('\n', lines);
        foreach (var secretValue in new[] { secret, Password, TestKeys.SetupCode }) Assert.DoesNotContain(secretValue, all);
        // the copy button is there for the script to turn on; it is hidden by the style until then
        Assert.Contains("rc-copy", step2);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/(?:kit|c/[A-Za-z]+)\.js"")", step2);      // the one file of the kit, no script of its own

        // a wrong first code shows step 2 again WITHOUT the codes (they were shown once): no list, no file, no link
        var wrong = await kit.Client.SendAsync(Post(kit, "/setup", ("step", "totp"), ("code", TestKeys.SetupCode), ("user", "jul"), ("totp", "000000"), ("saved", "1")), TestContext.Current.CancellationToken);
        var again = await wrong.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.DoesNotContain("rc-download", again);
        Assert.DoesNotContain("data:text/plain", again);
        Assert.Empty(StartAppKit.CodesOf(again));
        Assert.Contains("autocomplete=\"one-time-code\"", again);

        // and a reload of the page (a plain get) is step 1 again: no codes, no file
        var reload = await (await kit.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/setup"), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("data:text/plain", reload);
    }

    [Fact]
    public async Task The_sign_in_has_the_eye_and_a_code_input_but_a_recovery_code_stays_a_plain_text_field()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        await kit.Accounts.SetUpAsync("jul");

        async Task<string> Page(string url) => await (await kit.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var first = await Page("/sign-in");
        Assert.Matches("""<button class="btn ghost field-h icon-only pw-eye" type="button" aria-pressed="false" aria-controls="f-password"[^>]*>""", first);
        Assert.Contains("autocomplete=\"current-password\"", first);
        Assert.DoesNotContain("name=\"code\"", first);                                    // the code is asked in the second step (decision 417)

        // the second step: the person has given the password, the cookie of the pending step comes with the visit
        var begun = await kit.Client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/sign-in") { Content = new FormUrlEncodedContent([new("user", "jul"), new("password", TestAccounts.Password)]), Headers = { { "Origin", kit.Origin } } }, TestContext.Current.CancellationToken);
        var step = StartAppKit.StepCookie + "=" + StartAppKit.SetCookie(begun, StartAppKit.StepCookie).Value;
        async Task<string> StepPage(string url) { var req = new HttpRequestMessage(HttpMethod.Get, url); req.Headers.Add("Cookie", step); return await (await kit.Client.SendAsync(req, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken); }
        var normal = await StepPage("/sign-in/code");
        Assert.DoesNotMatch(@"id=""f-password""", normal);                                  // no password on this page
        var code = Regex.Match(normal, """<input class="input code" id="f-code"[^>]*>""").Value;
        foreach (var part in new[] { "autocomplete=\"one-time-code\"", "inputmode=\"numeric\"", "maxlength=\"6\"", "pattern=\"[0-9]{6}\"" }) Assert.Contains(part, code);

        var recovery = Regex.Match(await StepPage("/sign-in/code?recovery=1"), """<input class="input code" id="f-code"[^>]*>""").Value;
        Assert.DoesNotContain("pattern=", recovery);
        Assert.DoesNotContain("maxlength=\"6\"", recovery);
        Assert.DoesNotContain("data:text/plain", normal);
    }

    [Fact]
    public async Task A_new_authenticator_and_an_invitation_show_the_same_download_once_and_the_account_pages_have_the_eye()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var jul = await kit.AddRealPersonAsync("jul", "member");

        var password = (await kit.VisitAsync("/account/password", jul.Who)).Html;
        Assert.Equal(2, Regex.Matches(password, "pw-eye").Count);                  // the current and the new password
        Assert.Contains("autocomplete=\"new-password\"", password);

        var started = await kit.SendFormAsync("/account/authenticator", jul.Who, ("current", Password));
        Assert.Contains("pw-eye", (await kit.VisitAsync("/account/authenticator", jul.Who)).Html);
        Assert.DoesNotContain("data:text/plain", started.Html);                    // no codes yet, so no file
        Assert.Contains("pattern=\"[0-9]{6}\"", started.Html);

        kit.Accounts.NextStep();
        var done = await kit.SendFormAsync("/account/authenticator", jul.Who, ("step", "2"), ("code", kit.Accounts.Code(StartAppKit.SecretOf(started.Html)!)));
        Assert.Equal("no-store", done.Response.Headers.CacheControl?.ToString());
        var codes = StartAppKit.CodesOf(done.Html);
        Assert.Equal(codes, FileLines(done.Html)[3..^1]);
        // a reload of the account pages shows neither the codes nor the file
        foreach (var url in new[] { "/account", "/account/authenticator" }) Assert.DoesNotContain("data:text/plain", (await kit.VisitAsync(url, jul.Who)).Html);

        // the invitation: the password has the eye, and its step 2 gives the same file
        var admin = await kit.AddRealPersonAsync("boss", "admin");
        var link = await kit.SendFormAsync("/people/new", admin.Who, ("name", "invited"), ("role", "member"));
        var token = StartAppKit.InviteTokenOf(link.Html)!;
        var invite = await kit.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/invite/" + token), TestContext.Current.CancellationToken);
        var step1 = await invite.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("pw-eye", step1);
        var next = await kit.Client.SendAsync(Post(kit, "/invite/" + token, ("password", Password)), TestContext.Current.CancellationToken);
        var step2 = await next.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("no-store", next.Headers.CacheControl?.ToString());
        Assert.Equal(StartAppKit.CodesOf(step2), FileLines(step2)[3..^1]);
        Assert.Contains("pattern=\"[0-9]{6}\"", step2);
    }

    [Fact]
    public void The_writer_makes_a_text_file_address_that_cannot_leave_its_attribute_and_every_other_data_address_stays_refused()
    {
        var html = HtmlWriterTests.Render((ref Html h) => { h.Open(Tag.A); h.Set(Attr.Download, "x.txt"); h.SetTextFile(Attr.Href, "a b\"><script>alert(1)</script>\n€'"); h.Close(Tag.A); });
        Assert.Matches("""^<a download="x\.txt" href="data:text/plain;charset=utf-8,[A-Za-z0-9%._~-]*"></a>$""", html);
        Assert.Equal("a b\"><script>alert(1)</script>\n€'", Uri.UnescapeDataString(Regex.Match(html, "utf-8,([^\"]*)\"").Groups[1].Value));
        Assert.Throws<ArgumentException>(() => HtmlWriterTests.Render((ref Html h) => { h.Open(Tag.A); h.Set(Attr.Href, "data:text/plain;charset=utf-8,x"); }));
        Assert.Throws<ArgumentException>(() => HtmlWriterTests.Render((ref Html h) => { h.Open(Tag.A); h.SetTextFile(Attr.Title, "x"); }));
    }
}
