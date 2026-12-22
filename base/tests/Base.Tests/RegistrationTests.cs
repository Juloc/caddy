using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// How people come into an app whose accounts are local (decision 401, AUTH-11): the registration mode is a setting of the installation with four words (an administrator invites, members may invite too, anybody may ask and an administrator approves,
/// anybody may register), the public page <c>/register</c> in two steps like the setup, the person who waits for approval, and the hook the app registers that runs INSIDE the transaction of the invitation, the registration and the approval. Throwaway values only.
/// </summary>
public partial class RegistrationTests
{
    private const string Password = TestAccounts.Password;

    [GeneratedRegex("""<code class="secret grow">([^<]*)</code>""")]
    private static partial Regex SecretText();

    /// <summary>The hook of an app: it records what it was told, can refuse or fail, and writes a row of its own through the transaction it is given.</summary>
    private sealed class Hook : IRegistrationHook
    {
        public List<PersonJoined> Joined { get; } = [];
        public List<string?> Asked { get; } = [];
        public Error? DenyRegistration;
        public Error? RefuseJoin;
        public bool Throw;

        public ValueTask<Error?> CanRegisterAsync(string? hint, CancellationToken ct)
        {
            Asked.Add(hint);
            return ValueTask.FromResult(DenyRegistration);
        }

        public async ValueTask<Error?> JoinedAsync(SqlTx tx, PersonJoined joined, CancellationToken ct)
        {
            Joined.Add(joined);
            // the app's own row, in the transaction of the change: it commits or rolls back with the person
            await tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'hooked', to_jsonb($2::text)) on conflict (user_id, key) do update set value = excluded.value", ct, joined.UserId, joined.Kind.ToString());
            if (Throw) throw new InvalidOperationException("the app's rows could not be written");
            return RefuseJoin;
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required Hook Hook;
        public required RealPerson Admin;

        public static async Task<World> StartAsync(string? mode, bool registration = true, string role = "member")
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var hook = new Hook();
            var kit = await StartAppKit.StartAsync(db,
                options: o => registration ? o with { Registration = new RegistrationOptions { Role = role } } : o,
                configure: b => b.Services.AddSingleton<IRegistrationHook>(hook));
            var w = new World { Db = db, Kit = kit, Hook = hook, Admin = await kit.AddRealPersonAsync("root", "admin") };
            if (mode is not null) await w.SetModeAsync(mode);
            return w;
        }

        /// <summary>What the administrator's page does: the setting of the installation, through the rule of the setting, and the memory told.</summary>
        public async Task SetModeAsync(string mode)
        {
            await Db.ExecAsync("insert into instance_settings (key, value) values ('people.registration', to_jsonb($1::text)) on conflict (key) do update set value = excluded.value", mode);
            Kit.App.Services.GetRequiredService<RegistrationPolicy>().Apply(System.Text.Json.JsonSerializer.Serialize(mode));
        }

        public Task<(HttpResponseMessage Response, string Html)> VisitAsync(string url, TestPerson? who = null) => Kit.VisitAsync(url, who);

        public Task<(HttpResponseMessage Response, string Html)> FormAsync(string url, TestPerson? who, params (string, string)[] fields) => Kit.SendFormAsync(url, who, fields);

        /// <summary>The two steps as a stranger does them; null when the person is not to finish (step 1 only).</summary>
        public async Task<(HttpResponseMessage First, string Step2, string Secret, HttpResponseMessage? Done, string DoneHtml)> RegisterAsync(string name, string? hint = null, bool finish = true, string password = Password)
        {
            var fields = new List<(string, string)> { ("user", name), ("password", password) };
            if (hint is not null) fields.Add(("for", hint));
            var (first, step2) = await FormAsync("/register", null, [.. fields]);
            var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
            if (!finish || first.StatusCode != HttpStatusCode.OK) return (first, step2, secret, null, "");
            var second = new List<(string, string)> { ("step", "2"), ("user", name), ("totp", Kit.Accounts.Code(secret)), ("saved", "1") };
            if (hint is not null) second.Add(("for", hint));
            var (done, html) = await FormAsync("/register", null, [.. second]);
            return (first, step2, secret, done, html);
        }

        public Task<string> StateOf(string name) => Db.ScalarAsync<string>("select state from users where lower(name) = lower($1)", name);

        public async Task<string> HistoryAsync() => string.Join('\n', await Db.Data.QueryAsync("select event || ' ' || user_name || ' ' || coalesce(detail, '') from account_audit order by id", r => r.GetString(0), TestContext.Current.CancellationToken));

        public async ValueTask DisposeAsync()
        {
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- the setting ----

    [Fact]
    public async Task The_mode_is_a_setting_of_the_installation_with_four_words_and_the_default_is_the_invitation_by_an_administrator()
    {
        await using var w = await World.StartAsync(null);
        var rules = w.Kit.App.Services.GetRequiredService<SettingRules>();
        var rule = rules.Find(SettingScope.Instance, "people.registration")!;
        Assert.NotNull(rule);
        foreach (var word in new[] { "invite", "members", "approval", "open" })
            Assert.NotNull(rule.Normalize(System.Text.Json.JsonDocument.Parse($"\"{word}\"").RootElement));
        foreach (var bad in new[] { "\"public\"", "\"\"", "1", "true", "null", "\"OPEN \"" })
            Assert.Null(rule.Normalize(System.Text.Json.JsonDocument.Parse(bad).RootElement));
        Assert.Equal(RegistrationMode.Invite, w.Kit.App.Services.GetRequiredService<RegistrationPolicy>().Mode);      // nothing stored: mode 1
        Assert.Null(rules.Find(SettingScope.Person, "people.registration"));

        // an app that does not take people in by itself has no such setting (an app with a hub keeps the hub's flow)
        await using var plain = await World.StartAsync(null, registration: false);
        Assert.Null(plain.Kit.App.Services.GetRequiredService<SettingRules>().Find(SettingScope.Instance, "people.registration"));
    }

    [Fact]
    public async Task The_administrator_chooses_the_mode_on_the_installation_page_and_the_choice_is_kept_and_told()
    {
        await using var w = await World.StartAsync(null);

        var page = await w.VisitAsync("/settings/installation", w.Admin.Who);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        Assert.Contains("name=\"people.registration\"", page.Html);
        foreach (var word in new[] { "invite", "members", "approval", "open" }) Assert.Contains($"value=\"{word}\"", page.Html);

        var saved = await w.FormAsync("/settings/installation", w.Admin.Who, ("proxies", ""), ("site", ""), ("zone", ""), ("people.registration", "approval"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal("\"approval\"", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'people.registration'"));
        Assert.Equal(RegistrationMode.Approval, w.Kit.App.Services.GetRequiredService<RegistrationPolicy>().Mode);
        Assert.Contains("value=\"approval\" checked", (await w.VisitAsync("/settings/installation", w.Admin.Who)).Html.Replace("\n", " "));

        // a word that is none of the four stands at the field and changes nothing
        var bad = await w.FormAsync("/settings/installation", w.Admin.Who, ("proxies", ""), ("site", ""), ("zone", ""), ("people.registration", "public"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Response.StatusCode);
        Assert.Equal(RegistrationMode.Approval, w.Kit.App.Services.GetRequiredService<RegistrationPolicy>().Mode);

        // an app without the option does not show the field at all
        await using var plain = await World.StartAsync(null, registration: false);
        Assert.DoesNotContain("people.registration", (await plain.VisitAsync("/settings/installation", plain.Admin.Who)).Html);
    }

    // ---- mode 1 and an app without the option: nothing is there ----

    [Fact]
    public async Task By_default_and_in_an_app_without_the_option_there_is_no_register_page_and_no_invitation_by_a_member_and_a_post_makes_nobody()
    {
        foreach (var (mode, registration) in new (string?, bool)[] { (null, true), ("invite", true), ("open", false), ("members", false) })
        {
            await using var w = await World.StartAsync(mode, registration);
            var mia = await w.Kit.AddRealPersonAsync("mia", "member");
            Assert.Equal(HttpStatusCode.NotFound, (await w.VisitAsync("/register")).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await w.FormAsync("/register", null, ("user", "eve"), ("password", Password))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await w.VisitAsync("/people/invite", mia.Who)).Response.StatusCode);
            // a page that is not mapped answers a post of a signed-in person as any unknown address does (405 here); a page that is mapped but closed says 404
            Assert.Contains((await w.FormAsync("/people/invite", mia.Who, ("name", "eve"))).Response.StatusCode, registration ? new[] { HttpStatusCode.NotFound } : new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
            Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where lower(name) = 'eve'"));
            Assert.DoesNotContain("href=\"/register\"", (await w.VisitAsync("/sign-in")).Html);                // no link to it either
            Assert.Empty(w.Hook.Asked);
        }
    }

    [Fact]
    public async Task The_register_page_is_closed_while_the_first_setup_is_not_done_whatever_the_mode()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Registration = new RegistrationOptions() });
        kit.App.Services.GetRequiredService<RegistrationPolicy>().Apply("\"open\"");       // an installation with nobody in it: the setup comes first (AUTH-09)
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/register", null)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/register", null, ("user", "eve"), ("password", Password))).Response.StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from users"));
    }

    // ---- mode 2: members may invite ----

    [Fact]
    public async Task In_mode_members_a_signed_in_person_invites_with_the_role_of_the_app_and_only_that_and_the_finish_tells_the_hook_who_invited()
    {
        await using var w = await World.StartAsync("members");
        var mia = await w.Kit.AddRealPersonAsync("mia", "member");

        var form = await w.VisitAsync("/people/invite", mia.Who);
        Assert.Equal(HttpStatusCode.OK, form.Response.StatusCode);
        Assert.DoesNotContain("name=\"role\"", form.Html);                                          // a member chooses no role
        Assert.NotEqual(HttpStatusCode.OK, (await w.VisitAsync("/people/invite")).Response.StatusCode);                    // nobody signed in: to the sign-in

        // a role in the form is not read: the person is made with the role of the app, never an administrator
        var made = await w.FormAsync("/people/invite", mia.Who, ("name", "Anna"), ("role", "admin"));
        Assert.Equal(HttpStatusCode.OK, made.Response.StatusCode);
        var token = Regex.Match(made.Html, "/invite/([A-Za-z0-9_-]+)").Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.Equal(["member"], (await w.Kit.Accounts.Users.FindByNameAsync("anna", TestContext.Current.CancellationToken))!.Roles);
        Assert.Contains("person.created anna by mia", await w.HistoryAsync());                       // the history says who invited

        // the link works as every invitation (AUTH-11), and the hook hears of it in the transaction of the finish
        var step1 = await w.FormAsync("/invite/" + token, null, ("password", Password));
        Assert.Equal(HttpStatusCode.OK, step1.Response.StatusCode);
        var secret = SecretText().Match(step1.Html).Groups[1].Value.Replace(" ", "");
        Assert.Empty(w.Hook.Joined);
        var done = await w.FormAsync("/invite/" + token, null, ("step", "2"), ("totp", w.Kit.Accounts.Code(secret)), ("saved", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        var joined = Assert.Single(w.Hook.Joined);
        Assert.Equal((JoinKind.InviteFinished, "anna", "member", "mia", false), (joined.Kind, joined.Name, joined.Role, joined.InvitedBy, joined.Pending));
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'hooked'", joined.UserId));
    }

    [Fact]
    public async Task A_member_has_a_few_open_invitations_at_a_time_and_an_administrator_has_no_such_limit()
    {
        await using var w = await World.StartAsync("members");
        var mia = await w.Kit.AddRealPersonAsync("mia", "member");
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/people/invite", mia.Who, ("name", "guest" + i))).Response.StatusCode);
        var over = await w.FormAsync("/people/invite", mia.Who, ("name", "guest5"));
        Assert.Equal(HttpStatusCode.TooManyRequests, over.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'guest5'"));
        for (var i = 0; i < 7; i++) Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/people/new", w.Admin.Who, ("name", "inv" + i), ("role", "member"))).Response.StatusCode);
    }

    [Fact]
    public async Task In_mode_invite_a_member_cannot_invite_and_the_names_rules_of_the_administrator_hold_for_a_member_too()
    {
        await using var w = await World.StartAsync("invite");
        var mia = await w.Kit.AddRealPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.NotFound, (await w.FormAsync("/people/invite", mia.Who, ("name", "anna"))).Response.StatusCode);
        await w.SetModeAsync("members");
        Assert.Contains("This name is taken.", (await w.FormAsync("/people/invite", mia.Who, ("name", "Mia"))).Html);
        Assert.Contains("1 to 32 characters", (await w.FormAsync("/people/invite", mia.Who, ("name", "Not Valid!"))).Html);
        // the page of the administrators' people is still theirs
        Assert.Equal(HttpStatusCode.Forbidden, (await w.VisitAsync("/people/new", mia.Who)).Response.StatusCode);
    }

    // ---- mode 4: anybody may register ----

    [Fact]
    public async Task In_mode_open_a_stranger_registers_in_two_steps_and_is_signed_in_and_the_hook_hears_of_it_inside_the_transaction()
    {
        await using var w = await World.StartAsync("open");

        var form = await w.VisitAsync("/register");
        Assert.Equal(HttpStatusCode.OK, form.Response.StatusCode);
        Assert.Contains("action=\"/register\"", form.Html);
        Assert.Contains("name=\"user\"", form.Html);
        Assert.Contains("name=\"password\"", form.Html);
        Assert.DoesNotContain("name=\"code\"", form.Html);                                          // no code of a log: the page is for strangers
        Assert.Contains("href=\"/register\"", (await w.VisitAsync("/sign-in")).Html);               // the sign-in page leads to it

        var (first, step2, secret, _, _) = await w.RegisterAsync("Eve", hint: "calendar", finish: false);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Contains("aria-label=\"Step 2 of 2\"", step2);
        Assert.Equal(RecoveryCodes.Count, Regex.Matches(step2, """<span>[A-Z0-9]{4}(?:-[A-Z0-9]{4}){3}</span>""").Count);
        Assert.DoesNotContain(Password, step2);
        Assert.Equal("registering", await w.StateOf("eve"));                                        // begun: nobody can sign in with it yet, and the people list does not show it
        Assert.DoesNotContain(">eve<", (await w.VisitAsync("/people", w.Admin.Who)).Html);
        Assert.Empty(w.Hook.Joined);

        var (done, _) = await w.FormAsync("/register", null, ("step", "2"), ("user", "Eve"), ("totp", w.Kit.Accounts.Code(secret)), ("saved", "1"), ("for", "calendar"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        var cookie = StartAppKit.SetCookie(done, StartAppKit.Cookie).Value;
        Assert.NotEmpty(cookie!);
        Assert.Equal("active", await w.StateOf("eve"));
        var eve = (await w.Kit.Accounts.Users.FindByNameAsync("eve", TestContext.Current.CancellationToken))!;
        Assert.Equal(["member"], eve.Roles);
        Assert.Null(eve.HubSub);
        Assert.True(eve.TotpConfirmed);
        var joined = Assert.Single(w.Hook.Joined);
        Assert.Equal((JoinKind.Registered, "eve", "member", "calendar", false, null), (joined.Kind, joined.Name, joined.Role, joined.Hint, joined.Pending, joined.InvitedBy));
        Assert.Equal(["calendar"], w.Hook.Asked.Distinct().ToArray());
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.Client.SendAsync(w.Kit.Get("/", cookie), TestContext.Current.CancellationToken)).StatusCode);     // signed in

        // the history: asked and done, from where, never a secret
        var history = await w.HistoryAsync();
        Assert.Contains("register.asked eve", history);
        Assert.Contains("register.done eve", history);
        Assert.DoesNotContain(Password, history);
        Assert.DoesNotContain(secret, history);
        // and the person signs in the ordinary way
        w.Kit.Accounts.NextStep();
        var login = await w.Kit.Accounts.Service.LoginAsync("eve", Password, w.Kit.Accounts.Code(secret), TestAccounts.Ip, "test agent");
        Assert.True(login.Ok, login.Error?.Code);
    }

    [Fact]
    public async Task A_name_that_is_taken_or_a_weak_password_stands_at_its_field_and_a_try_that_was_not_finished_holds_the_name_for_an_hour_only()
    {
        await using var w = await World.StartAsync("open");
        var taken = await w.FormAsync("/register", null, ("user", "ROOT"), ("password", Password));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.Response.StatusCode);
        Assert.Contains("This name is taken.", taken.Html);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync("/register", null, ("user", "eve"), ("password", "short"))).Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where lower(name) = 'eve'"));

        Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/register", null, ("user", "eve"), ("password", Password))).Response.StatusCode);
        // a second stranger cannot take the name of a begun try, and cannot take over its person either
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync("/register", null, ("user", "Eve"), ("password", Password))).Response.StatusCode);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users where lower(name) = 'eve'"));
        // after an hour the begun try is gone and the name is free again
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/register", null, ("user", "eve"), ("password", Password))).Response.StatusCode);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users where lower(name) = 'eve'"));
    }

    [Fact]
    public async Task A_wrong_first_code_is_counted_and_makes_nobody_and_the_second_step_of_somebody_else_finishes_nothing()
    {
        await using var w = await World.StartAsync("open");
        await w.RegisterAsync("eve", finish: false);
        var wrong = await w.FormAsync("/register", null, ("step", "2"), ("user", "eve"), ("totp", "000000"), ("saved", "1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        Assert.Equal("registering", await w.StateOf("eve"));
        Assert.Empty(w.Hook.Joined);
        // step 2 for a name nobody began and for a person who exists: the same answer, and no state changes
        foreach (var name in new[] { "nobody", "root" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync("/register", null, ("step", "2"), ("user", name), ("totp", "123456"), ("saved", "1"))).Response.StatusCode);
        Assert.Equal("registering", await w.StateOf("eve"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from sessions where user_id = (select id from users where name = 'eve')"));
    }

    [Fact]
    public async Task Each_begin_and_each_wrong_code_counts_against_the_address_and_the_address_is_locked_after_five()
    {
        await using var w = await World.StartAsync("open");
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/register", null, ("user", "guest" + i), ("password", Password))).Response.StatusCode);
        var locked = await w.FormAsync("/register", null, ("user", "guest5"), ("password", Password));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'guest5'"));
        // after the wait it works again
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, (await w.FormAsync("/register", null, ("user", "guest5"), ("password", Password))).Response.StatusCode);
    }

    [Fact]
    public async Task Too_many_begun_tries_at_all_make_the_page_say_to_wait_and_nothing_is_made()
    {
        await using var w = await World.StartAsync("open");
        for (var i = 0; i < 200; i++)
            await w.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values (gen_random_uuid(), 'try' || $1, '', '', false, array['member'], 'registering')", i);
        var busy = await w.FormAsync("/register", null, ("user", "eve"), ("password", Password));
        Assert.Equal(HttpStatusCode.TooManyRequests, busy.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'eve'"));
    }

    // ---- mode 3: an administrator approves ----

    [Fact]
    public async Task In_mode_approval_the_person_waits_cannot_sign_in_and_the_administrator_approves_on_the_people_page()
    {
        await using var w = await World.StartAsync("approval");
        var (first, _, secret, done, doneHtml) = await w.RegisterAsync("Eve", hint: "calendar");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, done!.StatusCode);                                          // no session: the card says to wait
        Assert.Null(StartAppKit.SetCookie(done, StartAppKit.Cookie).Value);
        Assert.Contains("Waiting for approval", doneHtml);
        Assert.Equal("pending", await w.StateOf("eve"));
        var joined = Assert.Single(w.Hook.Joined);
        Assert.Equal((JoinKind.Registered, true, "calendar"), (joined.Kind, joined.Pending, joined.Hint));

        // nobody can sign in with it, with the right password and code: the general answer of a failed sign-in (AUTH-08)
        w.Kit.Accounts.NextStep();
        var login = await w.Kit.Accounts.Service.LoginAsync("eve", Password, w.Kit.Accounts.Code(secret), TestAccounts.Ip, "test agent");
        Assert.False(login.Ok);
        Assert.Equal("auth.failed", login.Error!.Code);

        // the list shows the person with the word "Waiting", and the page of the person offers approve and refuse
        var eveId = await w.Db.ScalarAsync<Guid>("select id from users where name = 'eve'");
        var list = (await w.VisitAsync("/people", w.Admin.Who)).Html;
        Assert.Contains("eve", list);
        Assert.Contains("Waiting", StartAppKit.Plain(list));
        var person = (await w.VisitAsync($"/people/{eveId}", w.Admin.Who)).Html;
        Assert.Contains($"href=\"/people/{eveId}/approve\"", person);
        Assert.Contains($"href=\"/people/{eveId}/refuse\"", person);
        Assert.DoesNotContain($"/people/{eveId}/block", person);                                    // a person who waits is neither blocked nor unblocked: they are approved or refused

        // nobody but the permission of the people approves: a member gets 403 on each page and post, and nothing changes
        var mia = await w.Kit.AddRealPersonAsync("mia", "member");
        foreach (var url in new[] { $"/people/{eveId}/approve", $"/people/{eveId}/refuse" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await w.VisitAsync(url, mia.Who)).Response.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.FormAsync(url, mia.Who)).Response.StatusCode);
        }
        Assert.Equal("pending", await w.StateOf("eve"));

        // the question comes first (a visit changes nothing); the post approves, in the transaction of the hook
        Assert.Equal(HttpStatusCode.OK, (await w.VisitAsync($"/people/{eveId}/approve", w.Admin.Who)).Response.StatusCode);
        Assert.Equal("pending", await w.StateOf("eve"));
        var approved = await w.FormAsync($"/people/{eveId}/approve", w.Admin.Who);
        Assert.Equal(HttpStatusCode.SeeOther, approved.Response.StatusCode);
        Assert.Equal("active", await w.StateOf("eve"));
        Assert.Equal([JoinKind.Registered, JoinKind.Approved], w.Hook.Joined.Select(j => j.Kind).ToArray());
        Assert.Equal(("eve", false), (w.Hook.Joined[1].Name, w.Hook.Joined[1].Pending));
        Assert.Equal("\"Approved\"", await w.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'hooked'", eveId));      // the row of the approval, in its own transaction
        var history = await w.HistoryAsync();
        Assert.Contains("register.approved eve by root", history);
        Assert.Contains("register.done eve", history);

        // now they sign in
        w.Kit.Accounts.NextStep();
        var after = await w.Kit.Accounts.Service.LoginAsync("eve", Password, w.Kit.Accounts.Code(secret), TestAccounts.Ip, "test agent");
        Assert.True(after.Ok, after.Error?.Code);
        // a second approval of the same person is a conflict and tells the hook nothing
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync($"/people/{eveId}/approve", w.Admin.Who)).Response.StatusCode);
        Assert.Equal(2, w.Hook.Joined.Count);
    }

    [Fact]
    public async Task Refusing_deletes_the_person_and_writes_the_history_and_only_a_person_who_waits_can_be_refused_or_approved()
    {
        await using var w = await World.StartAsync("approval");
        await w.RegisterAsync("eve");
        var eveId = await w.Db.ScalarAsync<Guid>("select id from users where name = 'eve'");
        var refused = await w.FormAsync($"/people/{eveId}/refuse", w.Admin.Who);
        Assert.Equal(HttpStatusCode.SeeOther, refused.Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'eve'"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'hooked'"));
        Assert.Contains("register.refused eve by root", await w.HistoryAsync());
        Assert.Equal([JoinKind.Registered], w.Hook.Joined.Select(j => j.Kind).ToArray());            // a refusal is not a joining
        // a person who has joined is neither approved nor refused again (that would delete them); an unknown id is 404
        var mia = await w.Kit.AddRealPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync($"/people/{mia.Id}/refuse", w.Admin.Who)).Response.StatusCode);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'mia'"));
        Assert.Equal(HttpStatusCode.NotFound, (await w.FormAsync($"/people/{Guid.NewGuid()}/approve", w.Admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task A_person_who_waits_cannot_be_blocked_or_unblocked_into_the_app_and_is_no_administrator()
    {
        await using var w = await World.StartAsync("approval");
        await w.RegisterAsync("eve");
        var eveId = await w.Db.ScalarAsync<Guid>("select id from users where name = 'eve'");
        foreach (var url in new[] { $"/people/{eveId}/block", $"/people/{eveId}/unblock" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.FormAsync(url, w.Admin.Who, ("blocked", "1"))).Response.StatusCode);
        Assert.Equal("pending", await w.StateOf("eve"));
        Assert.Equal(1L, await w.Kit.Accounts.Users.CountActiveAdminsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_role_of_a_registered_person_is_the_one_the_app_names_and_an_app_cannot_name_the_administrator()
    {
        await using var w = await World.StartAsync("open", role: "viewer");
        await w.RegisterAsync("eve");
        Assert.Equal(["viewer"], (await w.Kit.Accounts.Users.FindByNameAsync("eve", TestContext.Current.CancellationToken))!.Roles);

        var options = new BaseAppOptions("seam", "Seam", typeof(RegistrationTests).Assembly);
        Assert.Throws<InvalidOperationException>(() => (options with { Registration = new RegistrationOptions { Role = "admin" } }).Registration!.Check(options.Roles));
        Assert.Throws<InvalidOperationException>(() => (options with { Registration = new RegistrationOptions { Role = "nobody" } }).Registration!.Check(options.Roles));
        new RegistrationOptions().Check(options.Roles);
    }

    // ---- the hook ----

    [Fact]
    public async Task A_hook_that_fails_rolls_back_the_invitation_the_registration_and_the_approval_with_the_rows_it_wrote()
    {
        await using var w = await World.StartAsync("approval");
        var anna = (await w.Kit.Accounts.People.CreateAsync(await w.Kit.Accounts.WhoAsync(w.Admin.Token), "anna", "member", TestAccounts.Ip)).Value;
        var step1 = await w.FormAsync("/invite/" + anna.Invite.Token, null, ("password", Password));
        var secret = SecretText().Match(step1.Html).Groups[1].Value.Replace(" ", "");

        w.Hook.Throw = true;
        await Assert.ThrowsAnyAsync<Exception>(async () => await w.Kit.App.Services.GetRequiredService<PeopleService>().FinishInviteAsync(anna.Invite.Token, w.Kit.Accounts.Code(secret), TestAccounts.Ip, "test agent"));
        Assert.Equal("invited", await w.StateOf("anna"));                                              // not active, the link not used
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from invites where used_at is not null"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'hooked'"));      // the row the hook wrote is gone with it

        // the registration: the second step fails as one, the person stays begun, no session, no history of "done"
        var (_, _, secret2, done, _) = await w.RegisterAsync("eve");
        Assert.Equal(HttpStatusCode.InternalServerError, done!.StatusCode);
        Assert.Equal("registering", await w.StateOf("eve"));
        Assert.DoesNotContain("register.done", await w.HistoryAsync());
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'hooked'"));

        // the approval of a person who waits
        w.Hook.Throw = false;
        w.Kit.Accounts.NextStep();
        var second = await w.FormAsync("/register", null, ("step", "2"), ("user", "eve"), ("totp", w.Kit.Accounts.Code(secret2)), ("saved", "1"));
        Assert.Equal(HttpStatusCode.OK, second.Response.StatusCode);
        var eveId = await w.Db.ScalarAsync<Guid>("select id from users where name = 'eve'");
        w.Hook.Throw = true;
        Assert.Equal(HttpStatusCode.InternalServerError, (await w.FormAsync($"/people/{eveId}/approve", w.Admin.Who)).Response.StatusCode);
        Assert.Equal("pending", await w.StateOf("eve"));
        Assert.DoesNotContain("register.approved", await w.HistoryAsync());
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'hooked' and value = to_jsonb('Registered'::text)"));    // only the earlier, committed one
    }

    [Fact]
    public async Task A_hook_may_refuse_with_an_error_and_everything_is_undone_and_the_person_sees_its_words()
    {
        await using var w = await World.StartAsync("open");
        // before a registration begins: the app says no (a switch of its own) and nothing is made
        w.Hook.DenyRegistration = Error.Forbidden("register.not_here", "Registration is not open for this.");
        var denied = await w.FormAsync("/register", null, ("user", "eve"), ("password", Password), ("for", "calendar"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.Response.StatusCode);
        Assert.Contains("Registration is not open for this.", denied.Html);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from users where name = 'eve'"));
        Assert.Equal(["calendar"], w.Hook.Asked.ToArray());
        w.Hook.DenyRegistration = null;

        // at the joining: an error result rolls back like a throw, without a 500
        var (_, _, _, done, _) = await w.RegisterAsync("eve");
        Assert.Equal(HttpStatusCode.SeeOther, done!.StatusCode);
        w.Hook.RefuseJoin = Error.Conflict("register.full", "No place left.");
        var (_, _, _, refused, html) = await w.RegisterAsync("zoe");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused!.StatusCode);
        Assert.Equal("registering", await w.StateOf("zoe"));
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from user_settings where key = 'hooked'"));
        Assert.Contains("No place left.", html);
    }

    [Fact]
    public async Task Without_a_hook_every_way_still_works()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Registration = new RegistrationOptions() });
        kit.App.Services.GetRequiredService<RegistrationPolicy>().Apply("\"open\"");
        await kit.AddRealPersonAsync("root", "admin");
        var (first, step2) = await kit.SendFormAsync("/register", null, ("user", "eve"), ("password", Password));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var secret = SecretText().Match(step2).Groups[1].Value.Replace(" ", "");
        var (done, _) = await kit.SendFormAsync("/register", null, ("step", "2"), ("user", "eve"), ("totp", kit.Accounts.Code(secret)), ("saved", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
    }
}
