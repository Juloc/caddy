using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using StartApp;
using StartApp.Items;

namespace Base.Tests;

/// <summary>
/// Access tokens (1.3, TOOL-02, SEC-07): the key of one person to the tool door, made by the person or, for another, by an administrator. The tool door itself comes in the next slice; what is proved here is the token (shown once, stored only as its hash),
/// the page and the services (the press of a critical step, a history without the value), the reader that makes a caller of it (expired, revoked, blocked, read only, one person), the count of wrong tokens, and that a session and a token never mix. Throwaway values only.
/// </summary>
public class AccessTokenTests
{
    private static readonly Regex TokenPattern = new("bat_[A-Za-z0-9_-]{43}");

    private static string? TokenOf(string html) => TokenPattern.Match(html) is { Success: true } m ? m.Value : null;

    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db, Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null)
    {
        var kit = await StartAppKit.StartAsync(db, options: options);
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    private static Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions> MembersMayMakeTokens => o => o with
    {
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator")),
            new("member", new Localized("Member"), ["items.read", "items.write", BasePermissions.Settings]),
            new("viewer", new Localized("Viewer"), ["items.read"]),
        ],
    };

    /// <summary>The page's own form: makes a token through the page and returns what came back (a token only when it was made).</summary>
    private static async Task<(HttpResponseMessage Response, string Html, string? Token)> MakeAsync(StartAppKit kit, TestPerson who, string name = "Laptop", string days = "30", bool readOnly = false, Guid? person = null, bool press = true)
    {
        var fields = new List<(string, string)> { ("name", name), ("days", days) };
        if (press) fields.Add((StepUpRule.ButtonField, CreateAccessToken.Purpose));          // the button of the form is the press; without it the step asks "Really?" (AUTH-15)
        if (readOnly) fields.Add(("read_only", "1"));
        if (person is { } p) fields.Add(("person", p.ToString()));
        var (response, html) = await kit.SendFormAsync("/settings/access-tokens/new", who, [.. fields]);
        return (response, html, TokenOf(html));
    }

    /// <summary>The post of the question "Take back this token?": with the press of its button (as the page writes it) or without.</summary>
    private static Task<(HttpResponseMessage Response, string Html)> RevokeAsync(StartAppKit kit, TestPerson who, Guid id, bool press = true)
        => press ? kit.SendFormAsync($"/settings/access-tokens/{id}/revoke", who, (StepUpRule.ButtonField, RevokeAccessToken.Purpose)) : kit.SendFormAsync($"/settings/access-tokens/{id}/revoke", who);

    /// <summary>A token made straight through the store (no page, no press): for the tests of the reader.</summary>
    private static async Task<(string Token, Guid Id)> MakeDirectAsync(TestDb db, Guid person, string name = "tool", int days = 30, bool readOnly = false, Guid? creator = null)
    {
        await using var tx = await SqlTx.BeginAsync(db.Data, TestContext.Current.CancellationToken);
        var made = (await new AccessTokenStore(db.Data).CreateAsync(tx, creator ?? person, person, name, days, readOnly, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))!;
        await tx.CommitAsync(TestContext.Current.CancellationToken);
        return (made.Token, made.Id);
    }

    private static async Task<Caller?> CallerOf(StartAppKit kit, string token, TokenCallerReader? reader = null)
    {
        var data = kit.App.Services.GetRequiredService<DataSources>();
        await using var sql = new SqlScope(data.Read);
        return (await (reader ?? kit.App.Services.GetRequiredService<TokenCallerReader>()).ReadAsync(sql, token, false, TestContext.Current.CancellationToken)).Caller;
    }

    private static async Task<DateTimeOffset?> TimeOf(TestDb db, string sql, params object?[] args) =>
        (await db.Data.QueryAsync(sql, static r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.Time(0), TestContext.Current.CancellationToken, args)).Single();

    private static string Everything(TestDb db) => string.Join('\n', new[]
    {
        "select (t.*)::text from access_tokens t", "select (a.*)::text from account_audit a", "select (s.*)::text from sessions s", "select (u.*)::text from users u",
    }.SelectMany(sql => db.Data.QueryAsync(sql, r => r.GetString(0), TestContext.Current.CancellationToken).GetAwaiter().GetResult()));

    // ---- the token, the page and the services ----

    [Fact]
    public async Task A_new_token_is_shown_once_and_only_its_hash_is_stored()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        var (response, html, token) = await MakeAsync(kit, admin.Who, "Claude on the laptop", "30");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(token);
        var plain = StartAppKit.Plain(html);
        Assert.Contains("It is shown only this once", plain);
        Assert.Contains("Claude on the laptop", plain);
        Assert.Contains("copy-btn", html);                                                    // the button that copies it (the text is selectable without script, PAGE-01)

        // stored: the SHA-256 of the token, never the token; no other table or the log holds either
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        Assert.Equal(hash, await db.ScalarAsync<string>("select hash from access_tokens"));
        Assert.Equal(SessionTokens.Hash(token), hash);
        var everything = Everything(db);
        Assert.DoesNotContain(token, everything);
        Assert.DoesNotContain(token[AccessTokenStore.Prefix.Length..], everything);
        Assert.DoesNotContain(token, kit.Logs.All);
        Assert.DoesNotContain(hash, await db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));
        // 256 random bits behind the prefix
        Assert.Equal(AccessTokenStore.Prefix.Length + 43, token.Length);
        Assert.Equal(30d, (await TimeOf(db, "select expires_at from access_tokens") - await TimeOf(db, "select created_at from access_tokens"))!.Value.TotalDays);

        // never shown again: not by the list, not by the form, not by the person's history
        foreach (var url in new[] { "/settings/access-tokens", "/settings/access-tokens/new", $"/people/{admin.Id}/history" })
        {
            var page = (await kit.VisitAsync(url, admin.Who)).Html;
            Assert.DoesNotContain(token, page);
            Assert.DoesNotContain(hash, page);
        }
        var list = StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", admin.Who)).Html);
        foreach (var part in new[] { "Claude on the laptop", "root", "Read and write", "Not used yet", "Take back" }) Assert.Contains(part, list);

        // another one is another token (a press serves one call, the form brings its own with every post)
        var second = await MakeAsync(kit, admin.Who, "Phone", "90", readOnly: true);
        Assert.NotNull(second.Token);
        Assert.NotEqual(token, second.Token);
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from access_tokens"));
        Assert.True(await db.ScalarAsync<bool>("select read_only from access_tokens where name = 'Phone'"));
        Assert.Contains("Read only", StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", admin.Who)).Html));
    }

    [Fact]
    public async Task The_form_checks_its_input_before_it_asks_really_and_a_token_lives_at_most_365_days()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        // no press: a wrong input must still be told as wrong, not lead to the question "Really?"
        foreach (var (name, days) in new[] { ("", "30"), ("   ", "30"), (new string('x', 61), "30"), ("ok", "0"), ("ok", "366"), ("ok", "-5"), ("ok", "many"), ("ok", "") })
        {
            var (response, _, token) = await MakeAsync(kit, admin.Who, name, days, press: false);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Null(token);
        }
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from access_tokens"));

        // the table says the same, whatever a service does: 366 days is refused by the database
        var tx = await SqlTx.BeginAsync(db.Data, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(async () => await tx.ExecAsync("insert into access_tokens (id, user_id, name, hash, created_at, expires_at) values (gen_random_uuid(), $1, 'x', 'h', now(), now() + interval '366 days')", TestContext.Current.CancellationToken, admin.Id));
        await tx.RollbackAsync();
        Assert.NotNull((await MakeAsync(kit, admin.Who, "year", "365")).Token);
    }

    [Fact]
    public async Task The_buttons_of_the_forms_are_the_confirmation_one_press_makes_and_takes_back_a_token_and_nobody_signs_in_again()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        Assert.Contains("name=\"_confirms\" value=\"token.create\"", (await kit.VisitAsync("/settings/access-tokens/new", admin.Who)).Html);
        var (response, html) = await kit.SendFormAsync("/settings/access-tokens/new", admin.Who, ("name", "Laptop"), ("days", "30"), ("_confirms", "token.create"));
        Assert.NotNull(TokenOf(html));                                                        // made, the token is shown once; no detour
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var id = await db.ScalarAsync<Guid>("select id from access_tokens");
        Assert.Contains("name=\"_confirms\" value=\"token.revoke\"", (await kit.VisitAsync($"/settings/access-tokens/{id}/revoke", admin.Who)).Html);
        var revoked = await kit.SendFormAsync($"/settings/access-tokens/{id}/revoke", admin.Who, ("_confirms", "token.revoke"));
        Assert.Equal("/settings/access-tokens", StartAppKit.Location(revoked.Response));
        Assert.NotNull(await TimeOf(db, "select revoked_at from access_tokens"));
    }

    [Fact]
    public async Task Making_and_taking_back_ask_Really_without_a_press_and_write_the_history_without_the_value()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;

        // without a press: "Really?" stands over the same page (status 200, no redirect) and nothing is made
        var asked = await MakeAsync(kit, admin.Who, "First", press: false);
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Null(asked.Token);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from access_tokens"));

        // the button of the question makes it
        var pressed = await kit.PressReallyAsync(admin.Who, asked.Html);
        var madeToken = TokenOf(pressed.Html);
        Assert.NotNull(madeToken);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from access_tokens"));
        // a press serves one call: the next post without one asks again
        var again = await MakeAsync(kit, admin.Who, "Second", press: false);
        Assert.True(StartAppKit.IsReally(again.Response, again.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from access_tokens"));

        // taking back: the question is a page that changes nothing; the post without a press asks "Really?", its button takes the token back
        var id = await db.ScalarAsync<Guid>("select id from access_tokens");
        var question = await kit.VisitAsync($"/settings/access-tokens/{id}/revoke", admin.Who);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("Take back this token?", StartAppKit.Plain(question.Html));
        Assert.Null(await TimeOf(db, "select revoked_at from access_tokens"));
        var noPress = await RevokeAsync(kit, admin.Who, id, press: false);
        Assert.True(StartAppKit.IsReally(noPress.Response, noPress.Html));
        Assert.Null(await TimeOf(db, "select revoked_at from access_tokens"));
        var revoked = await kit.PressReallyAsync(admin.Who, noPress.Html);
        Assert.Equal("/settings/access-tokens", StartAppKit.Location(revoked.Response));
        Assert.NotNull(await TimeOf(db, "select revoked_at from access_tokens"));
        Assert.Contains("Taken back", StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", admin.Who)).Html));
        // a token that is taken back has no question any more
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/settings/access-tokens/{id}/revoke", admin.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/settings/access-tokens/{Guid.NewGuid()}/revoke", admin.Who)).Response.StatusCode);

        // the history: who, what and the name of the token and its rights; never the token or its hash (AUTH-10)
        var entries = await db.Data.QueryAsync("select event, detail from account_audit where event like 'token.%' order by id", r => (Event: r.GetString(0), Detail: r.GetString(1)), TestContext.Current.CancellationToken);
        Assert.Equal(["token.create", "token.revoke"], entries.Select(e => e.Event));
        Assert.Equal("First (read and write, 30 days)", entries[0].Detail);
        Assert.Equal("First", entries[1].Detail);
        var shown = StartAppKit.Plain((await kit.VisitAsync($"/people/{admin.Id}/history", admin.Who)).Html);
        Assert.Contains("Access token made", shown);
        Assert.Contains("Access token taken back", shown);
        Assert.DoesNotContain(madeToken!, Everything(db));
    }

    [Fact]
    public async Task The_services_are_never_tools_and_a_token_cannot_make_or_take_back_a_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        foreach (var t in new[] { typeof(ListAccessTokens), typeof(CreateAccessToken), typeof(RevokeAccessToken) })
            Assert.NotNull(t.GetCustomAttributes(typeof(NoToolAttribute), false).SingleOrDefault());
        Assert.Equal(Danger.Critical, kit.App.Services.GetRequiredService<CreateAccessToken>().Info.Danger);
        Assert.Equal(Danger.Critical, kit.App.Services.GetRequiredService<RevokeAccessToken>().Info.Danger);
        Assert.Equal(CreateAccessToken.Purpose, kit.App.Services.GetRequiredService<CreateAccessToken>().Info.StepUp);
        Assert.Equal(RevokeAccessToken.Purpose, kit.App.Services.GetRequiredService<RevokeAccessToken>().Info.StepUp);

        // a token has no button to press, so a caller of a token is always refused by the step, even when a press is claimed for it
        var (token, _) = await MakeDirectAsync(db, admin.Id);
        var data = kit.App.Services.GetRequiredService<DataSources>();
        await using var scope = new RequestScope(data, kit.App.Services.GetRequiredService<TokenCallerReader>(), kit.App.Services.GetRequiredService<ISessionGate>(), kit.App.Services.GetRequiredService<Permissions>());
        await scope.ResolveCallerAsync(token, TestContext.Current.CancellationToken);
        Assert.Equal(Via.Token, scope.Caller!.Via);
        scope.ConfirmByButton(CreateAccessToken.Purpose);
        var refused = await scope.Run(kit.App.Services.GetRequiredService<CreateAccessToken>(), new NewAccessToken("by token", 30, false), TestContext.Current.CancellationToken);
        Assert.Equal(StepUpRule.NeededCode, refused.Error!.Code);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from access_tokens"));
    }

    [Fact]
    public async Task An_administrator_makes_a_token_for_another_person_and_anyone_else_only_for_themself()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db, MembersMayMakeTokens);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var vic = await kit.AddPersonAsync("vic", "viewer");
        var anna = await kit.AddPersonAsync("anna", "member");

        // the viewer holds no permission of the settings: making a token is not for them (no page, no post); their own tokens are (decision 352, see L5)
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/settings/access-tokens/new", vic)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/settings/access-tokens", vic)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/settings/access-tokens/{Guid.NewGuid()}/revoke", vic)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MakeAsync(kit, vic, person: vic.Id)).Response.StatusCode);
        Assert.Contains("href=\"/settings/ai-tools\"", (await kit.VisitAsync("/settings", vic)).Html);          // an area of the settings menu for every signed-in person
        Assert.Contains("href=\"/settings/ai-tools\"", (await kit.VisitAsync("/settings", mia)).Html);

        // the administrator makes one for mia: it is mia's (she is the person it acts as), and both histories say who made it
        var forMia = await MakeAsync(kit, admin.Who, "for mia", "30", person: mia.Id);
        Assert.NotNull(forMia.Token);
        Assert.Equal(mia.Id, await db.ScalarAsync<Guid>("select user_id from access_tokens where name = 'for mia'"));
        Assert.Equal(admin.Id, await db.ScalarAsync<Guid>("select created_by from access_tokens where name = 'for mia'"));
        Assert.Contains("for mia (read and write, 30 days) for mia", await db.ScalarAsync<string>("select detail from account_audit where event = 'token.create' and user_name = 'root'"));
        Assert.Contains("by root", await db.ScalarAsync<string>("select detail from account_audit where event = 'token.create.by' and user_name = 'mia'"));
        Assert.Contains("Access token made for you by an administrator", StartAppKit.Plain((await kit.VisitAsync($"/people/{mia.Id}/history", admin.Who)).Html));

        // mia (not an administrator) makes her own and sees only hers; the form offers no other person
        Assert.DoesNotContain("name=\"person\"", (await kit.VisitAsync("/settings/access-tokens/new", mia)).Html);
        var own = await MakeAsync(kit, mia, "mine");
        Assert.NotNull(own.Token);
        var miasList = StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", mia)).Html);
        Assert.Contains("mine", miasList);
        Assert.Contains("for mia", miasList);                                                  // it is hers, whoever made it
        // ... but not for another person: refused, nothing made
        var other = await MakeAsync(kit, mia, "for anna", person: anna.Id);
        Assert.NotEqual(HttpStatusCode.OK, other.Response.StatusCode);
        Assert.Null(other.Token);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from access_tokens where name = 'for anna'"));
        // a person who cannot have a token (blocked, or no such person) gets none, from the administrator too
        await db.ExecAsync("update users set state = 'blocked' where id = $1", anna.Id);
        Assert.Null((await MakeAsync(kit, admin.Who, "for blocked", person: anna.Id)).Token);
        Assert.Null((await MakeAsync(kit, admin.Who, "for nobody", person: Guid.NewGuid())).Token);
        await db.ExecAsync("update users set state = 'active' where id = $1", anna.Id);

        // the administrator sees everybody's, and may take back anybody's; mia cannot even ask about a token of somebody else
        var adminsToken = (await MakeAsync(kit, admin.Who, "admins key")).Token;
        Assert.NotNull(adminsToken);
        var adminsList = StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", admin.Who)).Html);
        foreach (var part in new[] { "for mia", "mine", "admins key" }) Assert.Contains(part, adminsList);
        var adminsId = await db.ScalarAsync<Guid>("select id from access_tokens where name = 'admins key'");
        Assert.DoesNotContain("admins key", StartAppKit.Plain((await kit.VisitAsync("/settings/access-tokens", mia)).Html));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/settings/access-tokens/{adminsId}/revoke", mia)).Response.StatusCode);
        await RevokeAsync(kit, mia, adminsId);
        Assert.Null(await TimeOf(db, "select revoked_at from access_tokens where name = 'admins key'"));
        var miasId = await db.ScalarAsync<Guid>("select id from access_tokens where name = 'for mia'");
        Assert.Equal("/settings/access-tokens", StartAppKit.Location((await RevokeAsync(kit, admin.Who, miasId)).Response));
        Assert.NotNull(await TimeOf(db, "select revoked_at from access_tokens where name = 'for mia'"));
        Assert.Contains("of mia", await db.ScalarAsync<string>("select detail from account_audit where event = 'token.revoke' and user_name = 'root'"));
        Assert.Contains("by root", await db.ScalarAsync<string>("select detail from account_audit where event = 'token.revoke.by' and user_name = 'mia'"));
    }

    [Fact]
    public async Task L5_a_person_always_sees_and_takes_back_their_own_tokens_also_without_the_permission_of_the_settings_but_makes_none_and_never_sees_others()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db, MembersMayMakeTokens);
        await using var _ = kit;
        var vic = await kit.AddPersonAsync("vic", "viewer");          // a viewer holds no permission of the settings
        var mia = await kit.AddPersonAsync("mia", "member");

        // a token of vic's, made for them by the administrator, and one of mia's
        var forVic = await MakeAsync(kit, admin.Who, "vics key", "30", person: vic.Id);
        Assert.NotNull(forVic.Token);
        Assert.NotNull((await MakeAsync(kit, mia, "mias key")).Token);
        var vicsId = await db.ScalarAsync<Guid>("select id from access_tokens where name = 'vics key'");
        var miasId = await db.ScalarAsync<Guid>("select id from access_tokens where name = 'mias key'");

        // vic sees their own and only theirs, with the link to take it back, and no button to make one; the form to make one is closed to them
        var page = await kit.VisitAsync("/settings/access-tokens", vic);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        var text = StartAppKit.Plain(page.Html);
        Assert.Contains("vics key", text);
        Assert.DoesNotContain("mias key", text);
        Assert.Contains($"/settings/access-tokens/{vicsId}/revoke", page.Html);
        Assert.DoesNotContain("/settings/access-tokens/new", page.Html);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/settings/access-tokens/new", vic)).Response.StatusCode);
        // somebody else's token is not found for them by the question, and the post changes nothing of it
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/settings/access-tokens/{miasId}/revoke", vic)).Response.StatusCode);
        await RevokeAsync(kit, vic, miasId);                                                    // pressed or not, it changes nothing of somebody else's (the next line)
        Assert.Null(await TimeOf(db, "select revoked_at from access_tokens where id = $1", miasId));

        // taking back their own is a press of the button, then the token stops
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync($"/settings/access-tokens/{vicsId}/revoke", vic)).Response.StatusCode);
        var done = await RevokeAsync(kit, vic, vicsId);
        Assert.Equal("/settings/access-tokens", StartAppKit.Location(done.Response));
        Assert.NotNull(await TimeOf(db, "select revoked_at from access_tokens where id = $1", vicsId));
        var again = await RevokeAsync(kit, vic, vicsId);
        Assert.NotEqual(HttpStatusCode.OK, again.Response.StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'token.revoke' and user_name = 'vic'"));
        // the services say the same: the person's own list for any signed-in person, the administrator's for the administrator only
        Assert.Equal(Permissions.Session, kit.App.Services.GetRequiredService<ListAccessTokens>().Info.Permission);
        Assert.Equal(Permissions.Session, kit.App.Services.GetRequiredService<RevokeAccessToken>().Info.Permission);
        Assert.Equal(BasePermissions.Settings, kit.App.Services.GetRequiredService<CreateAccessToken>().Info.Permission);
    }

    [Fact]
    public async Task The_page_speaks_german_and_the_token_of_a_person_goes_with_the_person()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (token, _) = await MakeDirectAsync(db, mia.Id, "tool", creator: admin.Id);
        await db.ExecAsync("update user_settings set value = '\"de\"'::jsonb where user_id = $1 and key = 'lang'", admin.Id);
        var (response, html) = await kit.VisitAsync("/settings/access-tokens", admin.Who, acceptLanguage: "de");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plain = StartAppKit.Plain(html);
        foreach (var part in new[] { "Zugangs-Token", "Neues Token", "Noch nie benutzt", "Zurücknehmen" }) Assert.Contains(part, plain);
        Assert.NotNull(await CallerOf(kit, token));

        // deleting the person deletes their tokens; deleting the administrator who made one keeps the token (created_by becomes empty)
        var (second, _) = await MakeDirectAsync(db, mia.Id, "by someone", creator: (await kit.AddPersonAsync("sam", "admin")).Id);
        await db.ExecAsync("delete from users where name = 'sam'");
        Assert.NotNull(await CallerOf(kit, second));
        await db.ExecAsync("delete from users where id = $1", mia.Id);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from access_tokens"));
        Assert.Null(await CallerOf(kit, token));
    }

    // ---- the reader ----

    [Fact]
    public async Task A_token_makes_the_caller_of_exactly_one_person_with_how_it_came_and_what_it_may()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member", language: "de");
        var (token, id) = await MakeDirectAsync(db, mia.Id, "the laptop", creator: admin.Id);        // made by the administrator, for mia
        var (viewing, _) = await MakeDirectAsync(db, mia.Id, "the viewer", readOnly: true);

        var caller = (await CallerOf(kit, token))!;
        Assert.Equal(mia.Id, caller.UserId);                    // the person the token is for, not the administrator who made it
        Assert.Equal("member", caller.Role);
        Assert.Equal("mia", caller.Name);
        Assert.Equal(Via.Token, caller.Via);
        Assert.Equal("the laptop", caller.Client);
        Assert.False(caller.Approved);
        Assert.False(caller.ReadOnly);
        Assert.Equal(id, caller.SessionId);                     // the id of the token (the gate looks in the table of tokens)
        Assert.Equal("", caller.FormToken);
        Assert.Null(caller.ConfirmedAt);                        // a token never confirms who a person is
        Assert.False(caller.ViaHub);
        Assert.Equal("de", caller.Language);

        Assert.True((await CallerOf(kit, viewing))!.ReadOnly);                      // read only is carried for the framework to see
        Assert.False((await CallerOf(kit, viewing))!.Approved);

        // a session caller is always the way of a browser, whatever else
        var sessions = kit.App.Services.GetRequiredService<ICallerReader>();
        Assert.IsType<SessionAccess>(sessions);                 // the reader of the tokens is not the reader of the app
        await using var sql = new SqlScope(kit.App.Services.GetRequiredService<DataSources>().Read);
        var browser = (await sessions.ReadAsync(sql, mia.Token, false, TestContext.Current.CancellationToken)).Caller!;
        Assert.Equal(Via.Browser, browser.Via);
        Assert.Null(browser.Client);
        Assert.False(browser.Approved);
        Assert.False(browser.ReadOnly);
        Assert.Equal(Via.Browser, new Caller(Guid.Empty, "", "", "", "", null, Guid.Empty, "", false).Via);          // the default

        // the role is the person's own and follows a change at once
        await db.ExecAsync("update users set roles = array['viewer'] where id = $1", mia.Id);
        Assert.Equal("viewer", (await CallerOf(kit, token))!.Role);
    }

    [Fact]
    public async Task An_expired_revoked_or_blocked_persons_token_is_refused_and_so_is_one_that_cannot_be_a_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (token, id) = await MakeDirectAsync(db, mia.Id);
        Assert.NotNull(await CallerOf(kit, token));

        // past its end date
        await db.ExecAsync("update access_tokens set expires_at = now() - interval '1 second' where id = $1", id);
        Assert.Null(await CallerOf(kit, token));
        await db.ExecAsync("update access_tokens set expires_at = now() + interval '1 day' where id = $1", id);
        Assert.NotNull(await CallerOf(kit, token));

        // taken back
        await db.ExecAsync("update access_tokens set revoked_at = now() where id = $1", id);
        Assert.Null(await CallerOf(kit, token));
        await db.ExecAsync("update access_tokens set revoked_at = null where id = $1", id);
        Assert.NotNull(await CallerOf(kit, token));

        // the person is blocked (and allowed in again), or has not finished the setup
        await db.ExecAsync("update users set state = 'blocked' where id = $1", mia.Id);
        Assert.Null(await CallerOf(kit, token));
        await db.ExecAsync("update users set state = 'active' where id = $1", mia.Id);
        Assert.NotNull(await CallerOf(kit, token));
        await db.ExecAsync("update users set state = 'invited', totp_confirmed = false where id = $1", mia.Id);
        Assert.Null(await CallerOf(kit, token));
        await db.ExecAsync("update users set state = 'active', totp_confirmed = true where id = $1", mia.Id);

        // not a token of ours: nothing, whatever is made of it (no trip needed for the shapes that cannot be one)
        foreach (var wrong in new[] { "", " ", "bat_", token + "x", token[..^1], token.ToUpperInvariant(), "Bearer " + token, mia.Token, new string('a', 500), "bat_" + new string('a', 500), AccessTokenStore.Prefix + SessionTokens.New() })
            Assert.Null(await CallerOf(kit, wrong));
        Assert.NotNull(await CallerOf(kit, token));
        // a deleted person's token is gone (cascade)
        await db.ExecAsync("delete from users where id = $1", mia.Id);
        Assert.Null(await CallerOf(kit, token));
    }

    [Fact]
    public async Task The_last_use_is_written_at_most_once_a_minute()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (token, id) = await MakeDirectAsync(db, mia.Id);
        Assert.Null(await TimeOf(db, "select last_used_at from access_tokens where id = $1", id));

        await CallerOf(kit, token);
        var first = await TimeOf(db, "select last_used_at from access_tokens where id = $1", id);
        Assert.NotNull(first);
        await Task.Delay(50);
        await CallerOf(kit, token);
        await CallerOf(kit, token);
        Assert.Equal(first, await TimeOf(db, "select last_used_at from access_tokens where id = $1", id));         // within the minute: not written again

        await db.ExecAsync("update access_tokens set last_used_at = now() - interval '2 minutes' where id = $1", id);
        await CallerOf(kit, token);
        Assert.True(await TimeOf(db, "select last_used_at from access_tokens where id = $1", id) > DateTimeOffset.UtcNow.AddSeconds(-30));
        // a refused token leaves no trace on a live one
        await db.ExecAsync("update access_tokens set last_used_at = null where id = $1", id);
        await CallerOf(kit, token + "x");
        Assert.Null(await TimeOf(db, "select last_used_at from access_tokens where id = $1", id));
    }

    [Fact]
    public async Task Wrong_tokens_are_counted_per_address_and_only_ever_lock_wrong_ones_never_a_right_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (token, _) = await MakeDirectAsync(db, mia.Id);
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var reader = new TokenCallerReader(db.Data, new LoginLimiter(clock));
        await using var sql = new SqlScope(kit.App.Services.GetRequiredService<DataSources>().Read);
        var ct = TestContext.Current.CancellationToken;
        Task<BearerRead> Ask(string? header, string address = "192.0.2.10") => reader.ReadBearerAsync(sql, header, address, ct).AsTask();

        // no header or another scheme is no attempt: nothing is counted, however often
        for (var i = 0; i < 40; i++) { Assert.Equal(BearerOutcome.NoCredentials, (await Ask(null)).Outcome); Assert.Equal(BearerOutcome.NoCredentials, (await Ask("Basic dXNlcjpwdw==")).Outcome); }
        // a right token is accepted, as often as it comes, and counts for nothing
        for (var i = 0; i < 40; i++) Assert.Equal(BearerOutcome.Accepted, (await Ask("Bearer " + token)).Outcome);
        Assert.Equal(mia.Id, (await Ask("bearer " + token)).Caller!.UserId);                   // the scheme's case does not matter

        // nine wrong tokens are refused; the tenth locks the address for a minute and says how long
        for (var i = 1; i <= 9; i++) Assert.Equal(BearerOutcome.Refused, (await Ask($"Bearer bat_wrong{i}")).Outcome);
        var locked = await Ask("Bearer bat_wrong10");
        Assert.Equal(BearerOutcome.Locked, locked.Outcome);
        Assert.True(locked.WaitSeconds >= 60);
        Assert.Null(locked.Caller);
        Assert.Equal(BearerOutcome.Locked, (await Ask("Bearer " + token + "x")).Outcome);
        Assert.Equal(BearerOutcome.Locked, (await Ask("Bearer ")).Outcome);

        // the RIGHT token still gets in from the locked address, and an address that failed nothing is not affected
        var right = await Ask("Bearer " + token);
        Assert.Equal(BearerOutcome.Accepted, right.Outcome);
        Assert.Equal(mia.Id, right.Caller!.UserId);
        Assert.Equal(BearerOutcome.Refused, (await Ask("Bearer bat_wrong", "192.0.2.99")).Outcome);
        // the count is its own: a lockout of sign-ins from the same address does not touch tokens, and the reverse
        var limiter = new LoginLimiter(clock);
        var other = new TokenCallerReader(db.Data, limiter);
        for (var i = 0; i < 12; i++) limiter.Fail("ip:192.0.2.10");
        Assert.Equal(BearerOutcome.Refused, (await other.ReadBearerAsync(sql, "Bearer bat_x", "192.0.2.10", ct)).Outcome);
        Assert.Equal(0, limiter.WaitSeconds("ip:192.0.2.77"));
        // after the wait (and the hour) the address is free again
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(BearerOutcome.Refused, (await Ask("Bearer bat_wrong")).Outcome);
    }

    // ---- SEC-07: the session and the token never mix ----

    [Fact]
    public async Task A_session_never_accepts_a_bearer_token_and_a_bearer_token_never_opens_a_session()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (adminsToken, _) = await MakeDirectAsync(db, admin.Id, "admin");
        var (miasToken, _) = await MakeDirectAsync(db, mia.Id, "mia");

        HttpRequestMessage Bearer(string url, string token, string? cookie = null)
        {
            var req = kit.Get(url, cookie);
            req.Headers.Add("Authorization", "Bearer " + token);
            return req;
        }
        // a token alone opens no page: the page sends the visitor to the sign-in, as for nobody
        foreach (var url in new[] { "/", "/account", "/people", "/settings/access-tokens", "/settings/access-tokens/new", "/items/new" })
        {
            var answer = await kit.Client.SendAsync(Bearer(url, adminsToken), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
            Assert.StartsWith("/sign-in", StartAppKit.Location(answer));
        }
        // a token in the place of the cookie's value is no session either
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Get("/account", adminsToken), TestContext.Current.CancellationToken)).StatusCode);
        // and a post with a token and the right origin and a made-up form token changes nothing
        var post = kit.Post("/settings/access-tokens/new", null, admin.Who.FormToken, [new("name", "evil"), new("days", "30")]);
        post.Headers.Add("Authorization", "Bearer " + adminsToken);
        Assert.NotEqual(HttpStatusCode.OK, (await kit.Client.SendAsync(post, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from access_tokens"));

        // a session next to a bearer header is the session's person, whatever the header says (mia with the administrator's token stays mia)
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Bearer("/people", adminsToken, mia.Token), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(Bearer("/account", "junk", mia.Token), TestContext.Current.CancellationToken)).StatusCode);

        // the reverse: a session's cookie value is no token, and no token is a session (the tables are apart)
        Assert.Null(await CallerOf(kit, mia.Token));
        Assert.Null(await CallerOf(kit, admin.Token));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sessions where hash = $1", SessionTokens.Hash(adminsToken)));
        var sessions = kit.App.Services.GetRequiredService<ICallerReader>();
        await using var sql = new SqlScope(kit.App.Services.GetRequiredService<DataSources>().Read);
        Assert.Null((await sessions.ReadAsync(sql, miasToken, false, TestContext.Current.CancellationToken)).Caller);
        Assert.Null((await sessions.ReadAsync(sql, adminsToken, false, TestContext.Current.CancellationToken)).Caller);
    }

    [Fact]
    public async Task The_check_inside_a_write_looks_in_the_table_of_tokens_for_a_token_and_never_in_the_sessions()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var (token, id) = await MakeDirectAsync(db, mia.Id);
        var gate = kit.App.Services.GetRequiredService<ISessionGate>();
        var caller = (await CallerOf(kit, token))!;
        var ct = TestContext.Current.CancellationToken;
        async Task<bool> Holds(Caller c) { await using var tx = await SqlTx.BeginAsync(db.Data, ct); try { return await gate.HoldsAsync(tx, c, ct); } finally { await tx.RollbackAsync(); } }

        Assert.True(await Holds(caller));
        Assert.False(await Holds(caller with { Role = "admin" }));                        // the person's role changed under the call (AUTH-12)
        Assert.False(await Holds(caller with { UserId = admin.Id }));                     // the token is exactly one person's
        Assert.False(await Holds(caller with { Via = Via.Browser }));                     // as a session it is no session
        Assert.False(await Holds(caller with { Via = Via.Hub }));                         // a way in that is not built holds for nothing
        // a session caller made out of a token's id (or the reverse) holds for nothing either
        var session = (await kit.App.Services.GetRequiredService<ICallerReader>().ReadAsync(new SqlScope(kit.App.Services.GetRequiredService<DataSources>().Read), mia.Token, false, ct)).Caller!;
        Assert.True(await Holds(session));
        Assert.False(await Holds(session with { Via = Via.Token }));
        Assert.False(await Holds(session with { SessionId = id }));
        await db.ExecAsync("update access_tokens set revoked_at = now() where id = $1", id);
        Assert.False(await Holds(caller));
        await db.ExecAsync("update access_tokens set revoked_at = null where id = $1", id);
        await db.ExecAsync("update users set state = 'blocked' where id = $1", mia.Id);
        Assert.False(await Holds(caller));
    }

    // ---- TOOL-02: exactly one person ----

    [Fact]
    public async Task Person_B_never_gets_person_As_rows_through_a_token_and_a_token_never_has_more_rights_than_its_person()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var a = await kit.AddPersonAsync("alice", "member");
        var b = await kit.AddPersonAsync("bob", "member");
        await kit.SeedItemsAsync(a.Id, 5);
        await kit.SeedItemsAsync(b.Id, 2);
        var idsOf = async (Guid who) => (await db.Data.QueryAsync("select id from sk_items where user_id = $1", r => r.GetGuid(0), TestContext.Current.CancellationToken, who)).ToHashSet();
        var aItems = await idsOf(a.Id);
        var bItems = await idsOf(b.Id);
        var (aToken, _) = await MakeDirectAsync(db, a.Id, "alice's");
        var (bToken, _) = await MakeDirectAsync(db, b.Id, "bob's", creator: admin.Id);          // made by the administrator, still bob's

        var data = kit.App.Services.GetRequiredService<DataSources>();
        var ct = TestContext.Current.CancellationToken;
        async Task<RequestScope> As(string token)
        {
            var scope = new RequestScope(data, kit.App.Services.GetRequiredService<TokenCallerReader>(), kit.App.Services.GetRequiredService<ISessionGate>(), kit.App.Services.GetRequiredService<Permissions>());
            Assert.NotNull(await scope.ResolveCallerAsync(token, ct));
            return scope;
        }

        // the list and the numbers: bob's token reads bob's two, alice's reads alice's five, and nothing of the other
        await using var asB = await As(bToken);
        var listB = (await asB.Run(kit.App.Services.GetRequiredService<ReadItems>(), new ItemsQuery(null, 50), ct)).Value!;
        Assert.Equal(bItems, listB.Items.Items.Select(i => i.Id).ToHashSet());
        Assert.Empty(listB.Items.Items.Select(i => i.Id).Intersect(aItems));
        Assert.Equal(2, (await asB.Run(kit.App.Services.GetRequiredService<CountItems>(), default, ct)).Value.All);
        await using var asA = await As(aToken);
        Assert.Equal(aItems, (await asA.Run(kit.App.Services.GetRequiredService<ReadItems>(), new ItemsQuery(null, 50), ct)).Value!.Items.Items.Select(i => i.Id).ToHashSet());

        // one item of the other: "not found", the same as an item that does not exist; a write on it changes nothing
        var theirs = aItems.First();
        Assert.Equal(ErrorKind.NotFound, (await asB.Run(kit.App.Services.GetRequiredService<ReadItem>(), theirs, ct)).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await asB.Run(kit.App.Services.GetRequiredService<ReadItem>(), Guid.NewGuid(), ct)).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await asB.Run(kit.App.Services.GetRequiredService<DeleteItem>(), theirs, ct)).Error!.Kind);
        Assert.Equal(aItems, await idsOf(a.Id));
        // its own: the write runs through the gate of the token and works
        var mine = bItems.First();
        Assert.True((await asB.Run(kit.App.Services.GetRequiredService<DeleteItem>(), mine, ct)).Ok);
        Assert.Single(await idsOf(b.Id));

        // the token that the administrator made for bob has bob's role, not the administrator's: an administrator's service is refused
        Assert.Equal(admin.Id, await db.ScalarAsync<Guid>("select created_by from access_tokens where name = 'bob''s'"));
        Assert.Equal(b.Id, asB.Caller!.UserId);
        Assert.Equal("member", asB.Caller.Role);
        Assert.Equal(ErrorKind.Forbidden, (await asB.Run(kit.App.Services.GetRequiredService<ListPeople>(), new PeopleQuery(null, 10), ct)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await asB.Run(kit.App.Services.GetRequiredService<CreateAccessToken>(), new NewAccessToken("more", 30, false), ct)).Error!.Kind);
        // bob may see his own tokens (decision 352) and only his own: the administrator's list is not his
        var bobsList = (await asB.Run(kit.App.Services.GetRequiredService<ListAccessTokens>(), default, ct)).Value;
        Assert.False(bobsList.MayChoosePerson);
        Assert.All(bobsList.Tokens, t => Assert.Equal("bob", t.PersonName));
        // and when bob is blocked at the moment of a write, the write changes nothing (AUTH-12)
        await using var late = await As(bToken);
        await db.ExecAsync("update users set state = 'blocked' where id = $1", b.Id);
        Assert.Equal(ErrorKind.Unauthorized, (await late.Run(kit.App.Services.GetRequiredService<DeleteItem>(), bItems.Last(), ct)).Error!.Kind);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", b.Id));
    }
}
