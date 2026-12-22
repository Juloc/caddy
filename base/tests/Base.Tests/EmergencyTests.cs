using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;

namespace Base.Tests;

/// <summary>
/// The emergency access (decision 384, AUTH-16): when nobody can administer the app, somebody with access to the server opens it by an empty file <c>emergency</c> in the data folder and a restart.
/// The start deletes the file, writes a one-time code to the log and opens <c>/emergency</c> for 30 minutes; the page makes a NEW LOCAL administrator, never linked to the hub. Throwaway values only.
/// </summary>
public partial class EmergencyTests
{
    private const string Password = TestAccounts.Password;

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")]
    private static partial Regex SecretText();

    [GeneratedRegex("EMERGENCY ACCESS[^\n]*?([A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4})")]
    private static partial Regex LoggedCode();

    /// <summary>An app that starts with or without the file in its data folder, with one person who is no administrator (the hub took the role, or the administrator is gone).</summary>
    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required string Dir;

        public string FilePath => Path.Combine(Dir, "emergency");

        public static async Task<World> StartAsync(bool withFile)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var dir = Path.Combine(AppContext.BaseDirectory, "emergency-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var kit = await StartAppKit.StartAsync(db, configure: b =>
            {
                b.Configuration["BASE_DATA"] = dir;
                if (withFile) File.WriteAllText(Path.Combine(dir, "emergency"), "");        // what the owner of the server does before the restart
            });
            await kit.AddPersonAsync("anna", "member");
            return new World { Db = db, Kit = kit, Dir = dir };
        }

        /// <summary>The code of the log line, the only place it ever stands.</summary>
        public string Code => LoggedCode().Match(Kit.Logs.All).Groups[1].Value;

        public async Task<(HttpResponseMessage Response, string Html)> SendAsync(HttpRequestMessage req)
        {
            var response = await Kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
            return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        public Task<(HttpResponseMessage Response, string Html)> GetAsync() => SendAsync(WithLanguage(Kit.Get("/emergency")));

        public Task<(HttpResponseMessage Response, string Html)> PostAsync(params (string, string)[] fields)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/emergency") { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            req.Headers.Add("Origin", Kit.Origin);
            return SendAsync(WithLanguage(req));
        }

        private static HttpRequestMessage WithLanguage(HttpRequestMessage req) { req.Headers.Add("Accept-Language", "en"); return req; }

        /// <summary>Step 1 and step 2 as the person does them: the code, a name and a password, then the first code of the authenticator.</summary>
        public async Task<(HttpResponseMessage Done, string Secret)> MakeAdminAsync(string user = "rescue")
        {
            var (first, step2) = await PostAsync(("code", Code), ("user", user), ("password", Password));
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
            var (done, _) = await PostAsync(("step", "2"), ("code", Code), ("user", user), ("totp", Kit.Accounts.Code(secret)), ("saved", "1"));
            return (done, secret);
        }

        public async ValueTask DisposeAsync()
        {
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
            try { Directory.Delete(Dir, true); } catch (IOException) { /* a leftover of a test folder in the build output */ }
        }
    }

    [Fact]
    public async Task Without_the_file_the_page_is_not_there_for_a_visit_and_for_a_post()
    {
        await using var w = await World.StartAsync(withFile: false);

        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync()).Response.StatusCode);
        var post = await w.PostAsync(("code", "AAAA-BBBB-CCCC"), ("user", "rescue"), ("password", Password));
        Assert.Equal(HttpStatusCode.NotFound, post.Response.StatusCode);
        Assert.DoesNotContain("EMERGENCY", w.Kit.Logs.All);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from account_audit where event like 'emergency.%'"));
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users"));
    }

    [Fact]
    public async Task The_file_opens_it_once_at_the_start_it_is_deleted_at_once_and_the_code_is_only_in_the_log()
    {
        await using var w = await World.StartAsync(withFile: true);

        Assert.False(File.Exists(w.FilePath));                                                 // deleted, so a restart does not open it again
        Assert.Matches("^[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}$", w.Code);                       // the one place the code stands: a line of the log with a warning
        var (page, html) = await w.GetAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Emergency access", html);
        Assert.Contains("action=\"/emergency\"", html);
        Assert.DoesNotContain(w.Code, html);

        // the history says it was opened, without a person and without the code
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'emergency.opened'"));
        var all = string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || user_name || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(w.Code, all);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where roles @> array['admin']"));
    }

    [Fact]
    public async Task A_wrong_code_is_refused_and_counted_and_the_address_is_locked_after_five()
    {
        await using var w = await World.StartAsync(withFile: true);

        var wrong = await w.PostAsync(("code", "AAAA-BBBB-CCCC"), ("user", "rescue"), ("password", Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);       // at the code's own field, as the setup shows it
        Assert.Contains("The emergency code is not right.", wrong.Html);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users"));          // nothing was made

        for (var i = 0; i < 4; i++) await w.PostAsync(("code", "AAAA-BBBB-CC" + i + i), ("user", "rescue"), ("password", Password));
        var locked = await w.PostAsync(("code", w.Code), ("user", "rescue"), ("password", Password));      // even the right one waits now
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users"));
    }

    [Fact]
    public async Task The_right_code_makes_a_new_local_administrator_who_signs_in_with_password_and_authenticator_and_the_code_works_once()
    {
        await using var w = await World.StartAsync(withFile: true);
        var code = w.Code;

        var (first, step2) = await w.PostAsync(("code", code), ("user", "rescue"), ("password", Password));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Contains("aria-label=\"Step 2 of 2\"", step2);
        Assert.Equal(RecoveryCodes.Count, Regex.Matches(step2, """<span>[A-Z0-9]{4}(?:-[A-Z0-9]{4}){3}</span>""").Count);   // shown once
        Assert.DoesNotContain(Password, step2);
        var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
        Assert.Equal(2L, await w.Db.ScalarAsync<long>("select count(*) from users"));         // begun, not confirmed: nobody can sign in with it yet
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed"));

        // a wrong first code shows the step again; without the tick of the saved codes nothing is confirmed
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.PostAsync(("step", "2"), ("code", code), ("user", "rescue"), ("totp", "000000"), ("saved", "1"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.PostAsync(("step", "2"), ("code", code), ("user", "rescue"), ("totp", w.Kit.Accounts.Code(secret)))).Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from sessions where user_id = (select id from users where name = 'rescue')"));

        var (done, _) = await w.PostAsync(("step", "2"), ("code", code), ("user", "rescue"), ("totp", w.Kit.Accounts.Code(secret)), ("saved", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        var cookie = StartAppKit.SetCookie(done, StartAppKit.Cookie).Value;
        Assert.NotEmpty(cookie!);

        // a local account with the role admin, never linked to the hub
        var person = (await w.Kit.Accounts.Users.FindByNameAsync("rescue", TestContext.Current.CancellationToken))!;
        Assert.Equal(["admin"], person.Roles);
        Assert.Null(person.HubSub);
        Assert.True(person.TotpConfirmed);
        Assert.Equal(1L, await w.Kit.Accounts.Users.CountActiveAdminsAsync(TestContext.Current.CancellationToken));
        var people = await w.SendAsync(w.Kit.Get("/people", cookie));
        Assert.Equal(HttpStatusCode.OK, people.Response.StatusCode);                          // signed in, and the administrator's pages open

        // the history: who opened it, who was made and from where, never the code
        var line = await w.Db.Data.QueryAsync("select user_name, ip from account_audit where event = 'emergency.admin'", r => (r.GetString(0), r.GetString(1)), TestContext.Current.CancellationToken);
        Assert.Equal([("rescue", TestAccounts.Ip)], line);
        var all = string.Join(' ', await w.Db.Data.QueryAsync("select event || ' ' || user_name || ' ' || coalesce(detail, '') from account_audit", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(code, all);

        // the new account signs in the ordinary way
        await w.Db.ExecAsync("delete from sessions where user_id = (select id from users where name = 'rescue')");
        w.Kit.Accounts.NextStep();
        var signIn = await w.Kit.Accounts.Service.LoginAsync("rescue", Password, w.Kit.Accounts.Code(secret), TestAccounts.Ip, "test agent");
        Assert.True(signIn.Ok, signIn.Error?.Code);
        Assert.Equal(["admin"], signIn.Value.Roles);

        // the code is dead and the window is closed: the page is gone, a post with the same code makes nobody
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync()).Response.StatusCode);
        var again = await w.PostAsync(("code", code), ("user", "second"), ("password", Password));
        Assert.Equal(HttpStatusCode.NotFound, again.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where lower(name) = 'second'"));
    }

    [Fact]
    public async Task A_name_that_is_taken_is_refused_at_its_field_and_the_code_is_not_used_up()
    {
        await using var w = await World.StartAsync(withFile: true);

        var taken = await w.PostAsync(("code", w.Code), ("user", "Anna"), ("password", Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.Response.StatusCode);
        Assert.Contains("This name is taken.", taken.Html);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users"));
        Assert.Equal(["member"], (await w.Kit.Accounts.Users.FindByNameAsync("anna", TestContext.Current.CancellationToken))!.Roles);        // the person who has the name is not touched

        var (done, _) = await w.MakeAdminAsync("rescue");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
    }

    [Fact]
    public async Task The_page_is_open_for_thirty_minutes_from_the_start_and_then_gone_also_for_the_right_code()
    {
        await using var w = await World.StartAsync(withFile: true);
        var code = w.Code;

        w.Kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync()).Response.StatusCode);
        var (first, _) = await w.PostAsync(("code", code), ("user", "rescue"), ("password", Password));      // begun in time ...
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        w.Kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync()).Response.StatusCode);
        var late = await w.PostAsync(("step", "2"), ("code", code), ("user", "rescue"), ("totp", "000000"), ("saved", "1"));    // ... but not finished after the end
        Assert.Equal(HttpStatusCode.NotFound, late.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where totp_confirmed and lower(name) = 'rescue'"));
    }

    [Fact]
    public async Task A_central_sign_in_never_changes_the_emergency_administrator_and_makes_another_person_of_the_same_name()
    {
        await using var w = await World.StartAsync(withFile: true);
        var (done, _) = await w.MakeAdminAsync("rescue");
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        var ct = TestContext.Current.CancellationToken;

        // the hub says "member" for a person who is called the same: a new person, found by the hub's sub, never joined by name
        var central = await w.Kit.Accounts.Hub.SignInAsync(new HubIdentity("sub-rescue", "sid-1", "rescue", "member"), TestAccounts.Ip, "test agent", ct);
        Assert.True(central.Ok, central.Error?.Code);
        var local = (await w.Kit.Accounts.Users.FindByNameAsync("rescue", ct))!;
        Assert.Equal(["admin"], local.Roles);
        Assert.Null(local.HubSub);
        var linked = (await w.Kit.Accounts.Users.FindByHubSubAsync("sub-rescue", ct))!;
        Assert.NotEqual(local.Id, linked.Id);
        Assert.Equal(["member"], linked.Roles);
    }
}
