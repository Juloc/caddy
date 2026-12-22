using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;

namespace Base.Tests;

/// <summary>A person with a real password and a real authenticator secret, for the tests that sign in, confirm or change them through the pages.</summary>
internal sealed record RealPerson(TestPerson Who, string Secret, string[] Recovery)
{
    public Guid Id => Who.Id;
    public string Token => Who.Token;
}

/// <summary>What the page tests of step 6a share: people with real passwords, forms as the pages' own forms send them, and the few things read out of a page.</summary>
internal sealed partial class StartAppKit
{
    /// <summary>A person with the throwaway password of the tests, a real authenticator secret and recovery codes, and a session that was confirmed just now (as a sign-in is).</summary>
    public async Task<RealPerson> AddRealPersonAsync(string name, string role, string? language = "en")
    {
        var ct = TestContext.Current.CancellationToken;
        var secret = Totp.NewSecret();
        var (plain, hashes) = RecoveryCodes.Generate();
        var user = await Accounts.Users.CreateAsync(name, await Accounts.HashAsync(TestAccounts.Password), secret, confirmed: true, hashes, [role], replacePending: false, ct);
        var token = await Accounts.Sessions.CreateAsync(user.Id, TestAccounts.Ip, "Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0", ct, confirmedAt: Accounts.Clock.GetUtcNow());
        if (language is not null) await Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', $2::jsonb)", user.Id, "\"" + language + "\"");
        return new RealPerson(new TestPerson(user.Id, token, await Db.ScalarAsync<string>("select form_token from sessions where user_id = $1 order by created_at desc limit 1", user.Id)), secret, plain);
    }

    /// <summary>One more device of the same person: a second session, with its own cookie and form token.</summary>
    public async Task<TestPerson> AddDeviceAsync(Guid user, string agent = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148 Safari/604.1")
    {
        var ct = TestContext.Current.CancellationToken;
        var token = await Accounts.Sessions.CreateAsync(user, "192.0.2.55", agent, ct);
        return new TestPerson(user, token, await Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(token)));
    }

    /// <summary>A visit as a browser makes it, in English; <paramref name="who"/> null is nobody signed in.</summary>
    public async Task<(HttpResponseMessage Response, string Html)> VisitAsync(string url, TestPerson? who, string? acceptLanguage = "en")
    {
        var req = Get(url, who?.Token);
        if (acceptLanguage is not null) req.Headers.Add("Accept-Language", acceptLanguage);
        var response = await Client.SendAsync(req, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A form sent as the page's own form sends it: the origin of this server and the person's token (none for a public page).</summary>
    public async Task<(HttpResponseMessage Response, string Html)> SendFormAsync(string url, TestPerson? who, params (string Name, string Value)[] fields)
    {
        var req = Post(url, who, who?.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), extra: ("Accept-Language", "en"));
        var response = await Client.SendAsync(req, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A person who signs in through the pages, in two steps (decision 417): name and password, then the code with the cookie of the pending step. The answer is the second step's (or the first's when the password was refused).</summary>
    public async Task<(HttpResponseMessage Response, string Html)> SignInAsync(string user, string password, string code)
    {
        var first = await SendFormAsync("/sign-in", null, ("user", user), ("password", password));
        var name = StartAppKit.SetCookie(first.Response, StartAppKit.StepCookie).Value is not null ? StartAppKit.StepCookie : StartAppKit.SecureStepCookie;
        if (first.Response.StatusCode != HttpStatusCode.SeeOther || StartAppKit.SetCookie(first.Response, name).Value is not { Length: > 0 } step) return first;
        var req = Post("/sign-in/code", null, null, [new KeyValuePair<string, string>("code", code)], extra: ("Cookie", name + "=" + step));
        var response = await Client.SendAsync(req, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The words of the text shown at a field or in a notice, decoded.</summary>
    public static string Plain(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));

    [GeneratedRegex("""<div class="codes">(.*?)</div>""", RegexOptions.Singleline)]
    private static partial Regex CodesBlock();

    [GeneratedRegex("""<span>([A-Z0-9]{4}(?:-[A-Z0-9]{4}){3})</span>""")]
    private static partial Regex OneCode();

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")]
    private static partial Regex Secret();

    [GeneratedRegex("""/invite/([A-Za-z0-9_-]+)""")]
    private static partial Regex InviteLink();

    /// <summary>The recovery codes a page shows (none when it shows none).</summary>
    public static string[] CodesOf(string html) => [.. OneCode().Matches(CodesBlock().Match(html).Value).Select(m => m.Groups[1].Value)];

    /// <summary>The key of the authenticator a page shows, without its spaces (null when it shows none).</summary>
    public static string? SecretOf(string html) => Secret().Match(html) is { Success: true } m ? m.Groups[1].Value.Replace(" ", "") : null;

    /// <summary>The token of the invitation link a page shows (null when it shows none).</summary>
    public static string? InviteTokenOf(string html) => InviteLink().Match(html) is { Success: true } m ? m.Groups[1].Value : null;

    public static string Location(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    /// <summary>Whether an answer is the "Really?" of a critical step (AUTH-15, decision 762): the same page with status 200 and the form of the question, no redirect.</summary>
    public static bool IsReally(HttpResponseMessage response, string html) => response.StatusCode == HttpStatusCode.OK && html.Contains("id=\"really-form\"", StringComparison.Ordinal);

    /// <summary>
    /// The press of the button of "Really?": the form of the question is posted as the browser posts it (its own action, its hidden fields, the person's form token), so the step runs at once. Fails the test when the answer holds no question.
    /// </summary>
    public async Task<(HttpResponseMessage Response, string Html)> PressReallyAsync(TestPerson who, string html)
    {
        var form = Regex.Match(html, "<form[^>]*id=\"really-form\"[^>]*>(.*?)</form>", RegexOptions.Singleline);
        Assert.True(form.Success, "the answer holds no question (no form with id really-form)");
        var action = WebUtility.HtmlDecode(Regex.Match(form.Value, "action=\"([^\"]*)\"").Groups[1].Value);
        var fields = Regex.Matches(form.Groups[1].Value, "<input[^>]*>")
            .Select(m => (Name: AttributeOf(m.Value, "name"), Value: AttributeOf(m.Value, "value")))
            .Where(f => f.Name != "_token")
            .ToArray();
        return await SendFormAsync(action, who, fields);
    }

    private static string AttributeOf(string tag, string name) => WebUtility.HtmlDecode(Regex.Match(tag, " " + name + "=\"([^\"]*)\"").Groups[1].Value);
}
