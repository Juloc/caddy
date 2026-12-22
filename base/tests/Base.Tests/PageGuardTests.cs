using System.Net;
using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using StartApp.Items;

namespace Base.Tests;

/// <summary>
/// The guard of a page (SEC-03, SEC-04, AUTH-02, AUTH-04, AUTH-12): a session, a permission, and for a form the origin and the session's token. In every
/// refused case "nothing runs": the tests look at the table, not only at the status.
/// </summary>
public class PageGuardTests
{
    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Viewer, TestDb Db)> StartAsync(TestDb db, bool https = false)
    {
        var kit = await StartAppKit.StartAsync(db, https);
        return (kit, await kit.AddPersonAsync("Test Person", "member"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"), db);
    }

    private static Task<long> Rows(TestDb db) => db.ScalarAsync<long>("select count(*) from sk_items");

    // ---- a restart ----

    [Fact]
    public async Task A_restart_of_the_server_signs_nobody_out()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        string token;
        await using (var first = await StartAppKit.StartAsync(db))
        {
            var jul = await first.AddPersonAsync("jul", "member");
            token = jul.Token;
            Assert.Equal(HttpStatusCode.OK, (await first.Client.SendAsync(first.Get("/", token))).StatusCode);
        }
        // a new process on the same database: nothing of the session lives in memory or hangs on a key made at start
        await using var second = await StartAppKit.StartAsync(db);
        Assert.Equal(HttpStatusCode.OK, (await second.Client.SendAsync(second.Get("/", token))).StatusCode);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sessions"));
    }

    // ---- no session ----

    [Fact]
    public async Task No_session_on_a_get_goes_to_sign_in_with_the_page_to_come_back_to()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _, _) = await StartAsync(db);
        await using var _ = kit;

        var bare = await kit.Client.SendAsync(kit.Get("/"));
        Assert.Equal(HttpStatusCode.SeeOther, bare.StatusCode);
        Assert.Equal("/sign-in?next=%2F", bare.Headers.Location!.OriginalString);
        Assert.Equal("no-store", bare.Headers.CacheControl?.ToString());

        var withQuery = await kit.Client.SendAsync(kit.Get("/?after=abc&x=1"));
        Assert.Equal("/sign-in?next=%2F%3Fafter%3Dabc%26x%3D1", withQuery.Headers.Location!.OriginalString);
        // a session value that no row knows is no session
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Get("/", "no-such-session"))).StatusCode);
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/items?after=x&y=%20", true)]
    [InlineData("/a b", true)]                       // where it leads is what counts; the guard encodes the value it passes on
    [InlineData("https://evil.example/", false)]
    [InlineData("//evil.example/", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("/ok\r\nSet-Cookie: x=1", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("evil", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_path_of_this_server_may_be_the_next_stop(string? path, bool local)
    {
        Assert.Equal(local, RequestChecks.IsLocalPath(path));
        Assert.Equal(RequestChecks.IsLocalPath(path) ? path : null, RequestChecks.LocalOrNull(path));
    }

    [Fact]
    public void A_redirect_to_another_host_is_a_mistake_of_the_code()
    {
        Assert.Throws<ArgumentException>(() => Base.Ui.PageResult.Redirect("https://evil.example/"));
        Assert.Throws<ArgumentException>(() => Base.Ui.PageResult.Redirect("//evil.example"));
        Assert.Throws<ArgumentException>(() => Base.Ui.PageResult.Redirect("/\\evil.example"));
        _ = Base.Ui.PageResult.Redirect("/items?after=x");
    }

    [Fact]
    public async Task No_session_on_a_post_is_401_and_nothing_is_written()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var noCookie = await kit.Client.SendAsync(kit.Post("/items/new", null, member.FormToken, StartAppKit.Item("x")));
        Assert.Equal(HttpStatusCode.Unauthorized, noCookie.StatusCode);
        var unknown = await kit.Client.SendAsync(kit.Post("/items/new", new TestPerson(Guid.NewGuid(), "no-such-session", ""), member.FormToken, StartAppKit.Item("x")));
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(0L, await Rows(db));
    }

    // ---- SEC-04 ----

    [Fact]
    public async Task A_post_without_the_token_or_with_a_wrong_one_or_with_another_sessions_token_is_refused()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer, _) = await StartAsync(db);
        await using var _ = kit;
        var second = await kit.AddPersonAsync("Other Member", "member");

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, null, StartAppKit.Item("x")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, "wrong-token", StartAppKit.Item("x")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, "", StartAppKit.Item("x")))).StatusCode);
        // another person's valid token (a form copied from a page of somebody else)
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, second.FormToken, StartAppKit.Item("x")))).StatusCode);
        // the token is not the cookie value
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.Token, StartAppKit.Item("x")))).StatusCode);
        Assert.Equal(0L, await Rows(db));
    }

    [Fact]
    public async Task A_foreign_or_missing_origin_and_a_cross_site_fetch_are_refused_even_with_the_right_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: "http://localhost.evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), extra: ("Sec-Fetch-Site", "cross-site")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), extra: ("Sec-Fetch-Site", "same-site")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), extra: ("Sec-Fetch-Site", "none")))).StatusCode);
        Assert.Equal(0L, await Rows(db));

        // the same request from the own page is fine, with and without Sec-Fetch-Site (an old browser does not send it)
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("one"), extra: ("Sec-Fetch-Site", "same-origin")))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("two")))).StatusCode);
        Assert.Equal(2L, await Rows(db));
    }

    [Fact]
    public async Task A_form_of_the_own_page_sends_Origin_null_under_no_referrer_and_is_accepted_only_with_Sec_Fetch_Site_same_origin()
    {
        // found by the walkthrough in a real Chromium: with "Referrer-Policy: no-referrer" (SEC-01) a browser sends "Origin: null" with the form of the page's own address
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: "null"))).StatusCode);                              // no Sec-Fetch-Site
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: "null", extra: ("Sec-Fetch-Site", "cross-site")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), origin: "null", extra: ("Sec-Fetch-Site", "same-site")))).StatusCode);
        Assert.Equal(0L, await Rows(db));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("one"), origin: "null", extra: ("Sec-Fetch-Site", "same-origin")))).StatusCode);
        Assert.Equal(1L, await Rows(db));
        // the token is still needed
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, "wrong", StartAppKit.Item("x"), origin: "null", extra: ("Sec-Fetch-Site", "same-origin")))).StatusCode);
    }

    [Fact]
    public async Task A_valid_post_redirects_writes_the_row_for_the_person_and_leaves_a_hint_that_is_shown_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var post = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("  Buy milk  ", "two <litres>")));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        Assert.Equal("/", post.Headers.Location!.OriginalString);
        Assert.Equal("no-store", post.Headers.CacheControl?.ToString());
        Assert.Equal(1L, await Rows(db));
        Assert.Equal(member.Id, await db.ScalarAsync<Guid>("select user_id from sk_items where title = 'Buy milk' and note = 'two <litres>'"));

        // the hint travels as a cookie that holds only a text key
        var (key, header) = StartAppKit.SetCookie(post, "startapp_hint");
        Assert.Equal("hint.saved", key);
        Assert.Contains("httponly", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=30", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", header, StringComparison.OrdinalIgnoreCase);                  // plain http on localhost

        // the next page shows it once, in words, with the role status, and clears the cookie
        var next = await kit.Client.SendAsync(kit.Get("/", member.Token, extraCookie: "startapp_hint=" + key));
        var html = await StartAppKit.Html(next);
        Assert.Contains("role=\"status\"", html);
        Assert.Contains("Eintrag hinzugefügt.", html);
        Assert.Contains("Buy milk", html);
        var (cleared, clearHeader) = StartAppKit.SetCookie(next, "startapp_hint");
        Assert.Equal("", cleared);
        Assert.Matches("(?i)max-age=0|expires=", clearHeader!);

        // without the cookie (the next visit) there is no hint
        var again = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", member.Token)));
        Assert.DoesNotContain("role=\"status\"", again);
        Assert.DoesNotContain("Eintrag hinzugefügt.", again);
    }

    [Fact]
    public async Task A_hint_that_is_not_a_known_text_is_ignored_and_cleared()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        foreach (var junk in new[] { "not.a.text", "<script>x</script>", new string('a', 500) })
        {
            var r = await kit.Client.SendAsync(kit.Get("/", member.Token, extraCookie: "startapp_hint=" + Uri.EscapeDataString(junk)));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var html = await StartAppKit.Html(r);
            Assert.DoesNotContain("role=\"status\"", html);
            Assert.DoesNotContain("<script>x", html);
            Assert.Equal("", StartAppKit.SetCookie(r, "startapp_hint").Value);
        }
    }

    [Fact]
    public async Task The_header_of_a_script_takes_the_place_of_the_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var post = await kit.Client.SendAsync(kit.Post("/items/new", member, null, StartAppKit.Item("by script"), extra: ("X-Base", "1")));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        Assert.Equal(1L, await Rows(db));
        // not any value of the header
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, null, StartAppKit.Item("x"), extra: ("X-Base", "0")))).StatusCode);
        // the header does not replace the origin check
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/items/new", member, null, StartAppKit.Item("x"), origin: "https://evil.example", extra: ("X-Base", "1")))).StatusCode);
        Assert.Equal(1L, await Rows(db));
    }

    [Fact]
    public async Task The_form_carries_the_token_of_its_own_session_and_nothing_else_secret()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer, _) = await StartAsync(db);
        await using var _ = kit;

        var html = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/items/new", member.Token)));        // the form of a new entry is a dialog page of its own
        Assert.Contains($"name=\"_token\" value=\"{member.FormToken}\"", html);
        Assert.Contains("method=\"post\"", html);
        Assert.DoesNotContain(member.Token, html);                                  // the cookie value never reaches the page
        // the label stands ABOVE its control (FORM-01): label, then the control
        Assert.Matches("(?s)<label for=\"f-title\">[^<]*</label><input[^>]*id=\"f-title\"", html);
        Assert.Matches("(?s)<label for=\"f-note\">[^<]*</label><textarea[^>]*id=\"f-note\"", html);
        Assert.DoesNotContain(viewer.FormToken, html);
    }

    [Fact]
    public async Task A_viewer_may_read_but_a_post_is_403_and_writes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, viewer, _) = await StartAsync(db);
        await using var _ = kit;

        var post = await kit.Client.SendAsync(kit.Post("/items/new", viewer, viewer.FormToken, StartAppKit.Item("sneaky")));
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal(0L, await Rows(db));
        var page = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", viewer.Token)));
        Assert.Contains("lang=\"en\"", page);
        Assert.DoesNotContain("/items/new", page);      // no form and no link of a new entry (the forms left are the sign-out and the preferences of the person menu, and the search, which asks)
    }

    [Fact]
    public async Task A_person_blocked_after_signing_in_is_out_at_once_on_a_get_and_on_a_post()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", member.Token))).StatusCode);

        await db.ExecAsync("update users set state = 'blocked' where id = $1", member.Id);
        var get = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal(HttpStatusCode.SeeOther, get.StatusCode);
        Assert.StartsWith("/sign-in", get.Headers.Location!.OriginalString);
        var post = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x")));
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.Equal(0L, await Rows(db));

        // a person whose session was ended elsewhere is out as well
        await db.ExecAsync("update users set state = 'active' where id = $1", member.Id);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", member.Token))).StatusCode);
        await db.ExecAsync("delete from sessions where user_id = $1", member.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Get("/", member.Token))).StatusCode);
    }

    // ---- the body ----

    [Fact]
    public async Task A_body_over_64_KiB_is_413_declared_or_not_and_nothing_is_written()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        // declared: the length is known before a byte is read
        var big = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x", new string('n', 70 * 1024))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);

        // not declared (chunked): cut off while it is read
        var chunked = kit.Post("/items/new", member, null, []);
        chunked.Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("title=x&note=" + new string('n', 70 * 1024) + "&_token=" + member.FormToken)));
        chunked.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        chunked.Headers.TransferEncodingChunked = true;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await kit.Client.SendAsync(chunked)).StatusCode);

        Assert.Equal(0L, await Rows(db));
        // a body just under the limit is taken (and refused as too long by its field)
        var under = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x", new string('n', 60 * 1024))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, under.StatusCode);
    }

    // ---- FORM-02 ----

    [Fact]
    public async Task Wrong_input_shows_the_page_again_with_each_error_at_its_field_and_the_entered_values_kept()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var r = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("  ", new string('n', 4001))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        var html = await StartAppKit.Html(r);
        // both errors at once, in the person's language, each under its own field
        Assert.Matches("(?s)id=\"f-title\".*?<p class=\"field-error\" id=\"f-title-error\"><svg [^>]*>.*?</svg><span>Bitte ausfüllen\\.</span></p>", html);
        Assert.Matches("(?s)id=\"f-note\".*?<p class=\"field-error\" id=\"f-note-error\"><svg [^>]*>.*?</svg><span>Zu lang\\.</span></p>", html);
        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "field invalid").Count);
        // the entered values are kept (the note is cut at the limit only in the service, the form shows what was typed)
        Assert.Contains(new string('n', 4001), html);
        Assert.Contains("name=\"_token\"", html);                                   // the form can be sent again at once
        Assert.Equal(0L, await Rows(db));

        // the title is kept and encoded when only the other field is wrong
        var kept = await StartAppKit.Html(await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("A \"title\" <b>", new string('n', 4001)))));
        Assert.Contains("value=\"A &quot;title&quot; &lt;b&gt;\"", kept);
        Assert.DoesNotContain("\"title\" <b>", kept);
        Assert.DoesNotContain("id=\"f-title-error\"", kept);
    }

    // ---- headers ----

    [Fact]
    public async Task The_security_headers_are_on_a_page_an_error_and_a_file_and_only_files_are_cached()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var page = await kit.Client.SendAsync(kit.Get("/", member.Token));
        var css = System.Text.RegularExpressions.Regex.Match(await StartAppKit.Html(page), "href=\"(/a/[0-9a-f]{16}/tokens\\.css)\"").Groups[1].Value;
        var file = await kit.Client.GetAsync(css);
        var denied = await kit.Client.SendAsync(kit.Post("/items/new", member, "wrong", StartAppKit.Item("x")));
        var redirect = await kit.Client.SendAsync(kit.Get("/"));
        var missing = await kit.Client.GetAsync("/a/0000000000000000/tokens.css");

        foreach (var r in new[] { page, file, denied, redirect, missing })
        {
            Assert.Equal(SecurityHeaders.Csp, r.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("DENY", r.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("same-origin", r.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        }
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.Equal("no-store", denied.Headers.CacheControl?.ToString());
        Assert.Contains("immutable", file.Headers.CacheControl!.ToString());
        Assert.False(page.Headers.Contains("Strict-Transport-Security"));            // plain http
    }

    [Fact]
    public async Task Under_https_the_cookies_carry_the_host_prefix_and_secure_and_the_plain_name_is_not_a_session()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db, https: true);
        await using var _ = kit;

        var page = await kit.Client.SendAsync(kit.Get("/", member.Token, StartAppKit.SecureCookie));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(page.Headers.Contains("Strict-Transport-Security"));
        // the cookie without the prefix is not accepted over https (another service of the host could have set it)
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Get("/", member.Token))).StatusCode);

        var post = await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("x"), cookieName: StartAppKit.SecureCookie));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        var (hint, hintHeader) = StartAppKit.SetCookie(post, "__Host-startapp_hint");
        Assert.Equal("hint.saved", hint);
        Assert.Contains("secure", hintHeader!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", hintHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", hintHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", hintHeader, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", hintHeader, StringComparison.OrdinalIgnoreCase);       // __Host- allows none

        // a renewed session cookie has the prefix and Secure, too
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours' where user_id = $1", member.Id);
        var rotated = await kit.Client.SendAsync(kit.Get("/", member.Token, StartAppKit.SecureCookie));
        var (fresh, header) = StartAppKit.SetCookie(rotated, StartAppKit.SecureCookie);
        Assert.NotNull(fresh);
        Assert.Contains("secure", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", header, StringComparison.OrdinalIgnoreCase);
    }

    // ---- the session behind a page ----

    [Fact]
    public async Task A_session_due_for_renewal_answers_200_sets_a_new_cookie_and_the_old_value_works_inside_its_grace_time()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours'");

        var first = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var (fresh, header) = StartAppKit.SetCookie(first, "startapp_sid");
        Assert.False(string.IsNullOrEmpty(fresh));
        Assert.NotEqual(member.Token, fresh);
        Assert.Contains("httponly", header!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SessionTokens.Hash(fresh), await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));
        // the form token belongs to the session, not to the cookie value: a page loaded before the renewal can still be sent
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Post("/items/new", member, member.FormToken, StartAppKit.Item("late form")))).StatusCode);

        // the old value still works inside the grace time and sets no cookie; the new one works
        var viaOld = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal(HttpStatusCode.OK, viaOld.StatusCode);
        Assert.Null(StartAppKit.SetCookie(viaOld, "startapp_sid").Value);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", fresh))).StatusCode);

        // after the grace the old value is no session
        await db.ExecAsync("update sessions set prev_until = now() - interval '1 minute'");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(kit.Get("/", member.Token))).StatusCode);
    }

    private static HttpRequestMessage WithFetch(HttpRequestMessage req, string? mode, string? dest)
    {
        if (mode is not null) req.Headers.Add("Sec-Fetch-Mode", mode);
        if (dest is not null) req.Headers.Add("Sec-Fetch-Dest", dest);
        return req;
    }

    [Theory]
    [InlineData("navigate", "document", true)]       // a top-level page load renews
    [InlineData(null, null, true)]                   // a browser that sends no Sec-Fetch headers, as before
    [InlineData("navigate", "iframe", false)]        // a frame
    [InlineData("cors", "empty", false)]             // a fetch
    [InlineData("same-origin", "empty", false)]      // a fetch of the own origin
    [InlineData("no-cors", "image", false)]
    public async Task Only_a_top_level_page_load_renews_the_session_cookie(string? mode, string? dest, bool renews)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours'");
        var hash = SessionTokens.Hash(member.Token);

        var page = await kit.Client.SendAsync(WithFetch(kit.Get("/", member.Token), mode, dest), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var (fresh, _) = StartAppKit.SetCookie(page, "startapp_sid");
        if (renews)
        {
            Assert.False(string.IsNullOrEmpty(fresh));
            Assert.Equal(SessionTokens.Hash(fresh), await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));
            // the old cookie still works inside the grace time
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", member.Token), TestContext.Current.CancellationToken)).StatusCode);
        }
        else
        {
            Assert.Null(fresh);
            Assert.Equal(hash, await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));      // the lost answer cannot cost the session
        }
    }

    [Fact]
    public async Task A_request_that_may_not_renew_keeps_the_hash_gives_no_new_token_and_still_moves_last_seen()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var hash = SessionTokens.Hash(member.Token);
        var access = kit.App.Services.GetRequiredService<SessionAccess>();
        var data = kit.App.Services.GetRequiredService<DataSources>();

        // due for renewal and stale: the way of a stream (renew false) touches last_seen only
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours', last_seen = now() - interval '2 days'");
        await using (var sql = new SqlScope(data.Read))
        {
            var read = await access.ReadAsync(sql, member.Token, renew: false, ct);
            Assert.NotNull(read.Caller);
            Assert.Null(read.NewToken);
        }
        Assert.Equal(hash, await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));
        Assert.True(await db.ScalarAsync<bool>("select last_seen > now() - interval '1 minute' from sessions where user_id = $1", member.Id));

        // the same through the request scope, which does not renew unless it is told to
        await using (var scope = kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            request.Enter();
            Assert.NotNull(await request.ResolveCallerAsync(member.Token, ct));
            Assert.Null(request.NewSessionToken);
        }
        Assert.Equal(hash, await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));

        // told to renew, it renews
        await using (var scope = kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            request.Enter();
            Assert.NotNull(await request.ResolveCallerAsync(member.Token, ct, renew: true));
            Assert.NotNull(request.NewSessionToken);
        }
    }

    [Fact]
    public async Task The_live_notification_stream_never_renews_a_session_that_is_due()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("update sessions set rotated_at = now() - interval '13 hours'");
        var hash = SessionTokens.Hash(member.Token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        using (var stream = await kit.Client.SendAsync(WithFetch(kit.Get("/api/live/notifications", member.Token), "same-origin", "empty"), HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
            Assert.Null(StartAppKit.SetCookie(stream, "startapp_sid").Value);
        }
        Assert.Equal(hash, await db.ScalarAsync<string>("select hash from sessions where user_id = $1", member.Id));
    }

    [Fact]
    public async Task A_stale_last_seen_is_renewed_and_the_page_is_not_slower_in_trips()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("update sessions set last_seen = now() - interval '11 minutes'");

        var r = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        // the renewal runs on its own connection of the write source: it is counted since 1.0.2 (it was invisible before), but apart (rtrips), never against the page's budget (PERF-02)
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(r));
        Assert.Matches(@", fconns=0, rtrips=2$", StartAppKit.Counts(r));          // it shows its 2 trips apart, and no foreign connection
        Assert.Null(StartAppKit.ForeignWork(r));                                          // the renewal is no work of an Execute service of the page, so the page needs no declared budget
        Assert.Contains("calls=3, trips=3", r.Headers.GetValues("X-Base-Budget").Single());       // the page keeps its default budget, which the counts without the renewal are within
        Assert.True(await db.ScalarAsync<bool>("select last_seen > now() - interval '1 minute' from sessions where user_id = $1", member.Id));
        Assert.Null(StartAppKit.SetCookie(r, "startapp_sid").Value);                    // no new cookie: only last_seen changed
    }

    [Fact]
    public async Task A_public_page_is_open_without_a_session_and_knows_a_person_who_has_one_and_takes_no_post()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var anonymous = await kit.Client.SendAsync(kit.Get("/about"));
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.DoesNotContain("Test Person", await StartAppKit.Html(anonymous));
        Assert.Equal("calls=0, trips=0, statements=0, wtrips=0, wstatements=0", StartAppKit.Numbers(anonymous));                  // no cookie, no trip
        Assert.Contains("Test Person", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/about", member.Token))));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(kit.Post("/about", member, member.FormToken, []))).StatusCode);
    }

    // ---- the caller statement ----

    [Fact]
    public async Task The_caller_comes_in_one_statement_with_the_settings_and_the_validity_of_the_0x_store()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'scheme', '\"dark\"'), ($1, 'accent', '\"#aa5500\"')", member.Id);
        var access = kit.App.Services.GetRequiredService<SessionAccess>();
        var data = kit.App.Services.GetRequiredService<DataSources>();
        var ct = TestContext.Current.CancellationToken;

        await using (var sql = new SqlScope(data.Read))
        {
            var read = await access.ReadAsync(sql, member.Token, false, ct);
            Assert.Equal(1, sql.Trips);
            Assert.Equal(1, sql.Statements);
            Assert.Null(read.NewToken);
            var caller = read.Caller!;
            Assert.Equal(member.Id, caller.UserId);
            Assert.Equal("member", caller.Role);
            Assert.Equal("Test Person", caller.Name);
            Assert.Equal("system", caller.Language);          // nothing chosen: the defaults
            Assert.Equal("dark", caller.Theme);
            Assert.Equal("#aa5500", caller.Accent);
            Assert.Equal(member.FormToken, caller.FormToken);
            Assert.False(caller.ViaHub);
            Assert.Equal(await db.ScalarAsync<Guid>("select id from sessions where user_id = $1", member.Id), caller.SessionId);
        }

        // the same conditions as SessionStore.Valid: every way a session can be invalid gives no caller, and the 0.x store agrees
        async Task<(bool Page, bool Store)> Both()
        {
            await using var sql = new SqlScope(data.Read);
            var viaPage = (await access.ReadAsync(sql, member.Token, false, ct)).Caller is not null;
            return (viaPage, await kit.Accounts.Sessions.ResolveAsync(member.Token, rotate: false, ct) is not null);
        }
        Assert.Equal((true, true), await Both());
        foreach (var breakIt in new[]
        {
            "update sessions set last_seen = now() - interval '31 days'",
            "update sessions set created_at = now() - interval '181 days'",
        })
        {
            await db.ExecAsync(breakIt);
            Assert.Equal((false, false), await Both());
            await db.ExecAsync("update sessions set last_seen = now(), created_at = now()");
            Assert.Equal((true, true), await Both());
        }
        await db.ExecAsync("update users set state = 'blocked'");
        Assert.Equal((false, false), await Both());
        await db.ExecAsync("update users set state = 'active', totp_confirmed = false");
        Assert.Equal((false, false), await Both());                                 // a person who has not finished the setup has no session
        await db.ExecAsync("update users set totp_confirmed = true");
        Assert.Equal((true, true), await Both());
    }

    // ---- AUTH-12 ----

    [Fact]
    public async Task A_write_whose_session_ended_after_the_pages_read_writes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var create = kit.App.Services.GetRequiredService<CreateItem>();

        // the person is known to the request, then the session ends (a sign-out on another device, a block): the write must not go through
        await using (var scope = kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            Assert.NotNull(await request.ResolveCallerAsync(member.Token, ct));
            await db.ExecAsync("delete from sessions where user_id = $1", member.Id);
            var result = await request.Run(create, new NewItem("too late", ""), ct);
            Assert.False(result.Ok);
            Assert.Equal(ErrorKind.Unauthorized, result.Error!.Kind);
            Assert.Equal(1, request.ServiceCalls);
            Assert.Equal(2, request.WriteTrips);              // the check (BEGIN travels with it), ROLLBACK
            Assert.Equal(1, request.WriteStatements);
        }
        Assert.Equal(0L, await Rows(db));

        // the same for a role that changed since: the person is a viewer now
        var other = await kit.AddPersonAsync("Demoted", "member");
        await using (var scope = kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            Assert.NotNull(await request.ResolveCallerAsync(other.Token, ct));
            await db.ExecAsync("update users set roles = '{viewer}' where id = $1", other.Id);
            var result = await request.Run(create, new NewItem("too late", ""), ct);
            Assert.Equal(ErrorKind.Unauthorized, result.Error!.Kind);
        }
        Assert.Equal(0L, await Rows(db));
    }

    [Fact]
    public async Task A_write_that_fails_or_throws_is_rolled_back_and_a_read_service_has_no_way_to_write()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;

        await using (var scope = kit.App.Services.CreateAsyncScope())
        {
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            var caller = (await request.ResolveCallerAsync(member.Token, ct))!;

            // an error result rolls back what the service wrote before it
            var failing = new FailingWrite(throws: false);
            Assert.False((await request.Run(failing, 0, ct)).Ok);
            Assert.Equal(0L, await Rows(db));
            // an exception rolls back and goes on
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await request.Run(new FailingWrite(throws: true), 0, ct));
            Assert.Equal(0L, await Rows(db));
            // a success commits
            Assert.True((await request.Run(new FailingWrite(throws: false, fail: false), 0, ct)).Ok);
            Assert.Equal(1L, await Rows(db));

            // the handles: a read call has Sql and no Tx; a write call has Tx and no Sql
            var read = new Call<int>(0, caller, request.Sql, ct);
            Assert.NotNull(read.Sql);
            Assert.Throws<InvalidOperationException>(() => read.Tx);
        }
        await using var tx = await SqlTx.BeginAsync(((DataSources)kit.App.Services.GetService(typeof(DataSources))!).Write, TestContext.Current.CancellationToken);
        var write = new Call<int>(0, new Caller(Guid.NewGuid(), "x", "x", "de", "auto", null, Guid.NewGuid(), "t", false), tx, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => write.Sql);
    }

    /// <summary>A write that inserts and then fails, or throws, or (fail: false) succeeds.</summary>
    private sealed class FailingWrite(bool throws, bool fail = true) : Service<int, int>
    {
        public override ServiceInfo Info => new(Op.Write, "items.write");

        protected override async ValueTask<Result<int>> Run(Call<int> c)
        {
            await c.Tx.ExecAsync("insert into sk_items (id, user_id, title) values ($1, $2, 'written')", c.Ct, Ids.New(), c.UserId);
            if (throws) throw new InvalidOperationException("boom");
            return fail ? Error.Conflict("nope", "No.") : 1;
        }
    }

    // ---- the migration ----

    [Fact]
    public async Task The_form_token_migration_gives_every_existing_session_its_own_random_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var all = AccountsModule.Migrations;
        var before = all with { Scripts = [.. all.Scripts.Where(s => !s.Id.EndsWith("005_form_token", StringComparison.Ordinal))] };
        Assert.True(before.Scripts.Count < all.Scripts.Count);
        await new Migrator(db.Data, [before]).RunAsync(TestContext.Current.CancellationToken);

        var user = Guid.NewGuid();
        await db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values ($1, 'old', '!', 'x', true, '{member}')", user);
        await db.ExecAsync("insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at) select gen_random_uuid(), 'hash' || g, $1, now(), now(), now() from generate_series(1, 3) g", user);

        await new Migrator(db.Data, [all]).RunAsync(TestContext.Current.CancellationToken);
        var tokens = await db.Data.QueryAsync("select form_token from sessions", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Equal(3, tokens.Distinct().Count());
        Assert.All(tokens, t => Assert.Equal(64, t.Length));
        await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => db.ExecAsync("insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at) values (gen_random_uuid(), 'x', $1, now(), now(), now())", user));   // not null from now on
    }
}
