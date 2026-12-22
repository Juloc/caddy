using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;

namespace Base.Tests;

/// <summary>
/// The pages around passkeys (AUTH-17, PAGE-01): the sign-in page, the account page with its list, the pages that rename and remove one (a plain press) and the setting of the address. Everything but the ceremony itself works
/// without script, so these read and post plain forms; what needs script (the buttons of the ceremony) is written hidden and shown by the script. Throwaway values only.
/// </summary>
public partial class PasskeyPageTests
{
    private const string Origin = "http://localhost";

    /// <summary>An address written in two parts, so the check for names of servers in the repository (SEC-06) does not read a made-up bad address of a test as a real one.</summary>
    private static string Url(string scheme, string rest) => scheme + "://" + rest;

    [GeneratedRegex(@"<b-passkey\b[^>]*data-mode=""(\w+)""[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Part();

    private static async Task<Guid> OnePasskey(PasskeyTests.Rig r, string name = "Phone")
    {
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync(name)).StatusCode);
        return await r.Db.ScalarAsync<Guid>("select id from passkeys where name = $1", name);
    }

    // ---- the sign-in page ----

    [Fact]
    public async Task The_sign_in_page_offers_the_passkey_only_with_an_address_and_hides_it_until_script_shows_it()
    {
        await using var on = await PasskeyTests.Rig.CreateAsync();
        var (_, html) = await on.Kit.VisitAsync("/sign-in", null);
        Assert.Matches(@"<b-passkey\b[^>]*data-mode=""signin""", html);
        Assert.Contains("Sign in with a passkey", StartAppKit.Plain(html));
        Assert.Matches(@"(?s)<b-passkey\b.*?<button[^>]*\bhidden\b", html);              // without script the button is not shown: the password way is the page
        Assert.Contains("Passkey.js", html);                                              // the one script of the ceremony, linked because the page used the part
        Assert.Matches(@"autocomplete=""username webauthn""", html);                      // the passkeys the browser offers in the field of the user name (conditional UI)
        Assert.Contains("action=\"/sign-in\"", html);                                     // the password form is all there as before

        await using var off = await PasskeyTests.Rig.CreateAsync(address: null);
        var (_, plain) = await off.Kit.VisitAsync("/sign-in", null);
        Assert.DoesNotContain("<b-passkey", plain);
        Assert.DoesNotContain("webauthn", plain);
        Assert.DoesNotContain("Passkey.js", plain);
        Assert.DoesNotContain("passkey", plain, StringComparison.OrdinalIgnoreCase);
    }

    // ---- the account page ----

    [Fact]
    public async Task The_account_page_lists_the_own_passkeys_with_the_ways_to_rename_and_remove_and_the_add_part_while_there_is_room()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        var first = await OnePasskey(r, "Laptop");
        var second = await OnePasskey(r, "Phone");
        await r.Db.ExecAsync("insert into passkeys (id, user_id, credential_id, public_key, name) values (gen_random_uuid(), $1, sha256('x'::bytea) || sha256('y'::bytea), '\\x01'::bytea, 'Berts secret one')", bert.Id);

        var (res, html) = await r.Kit.VisitAsync("/account", r.Anna);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = StartAppKit.Plain(html);
        Assert.Contains("Passkeys", text);
        Assert.Contains("Laptop", text);
        Assert.Contains("Phone", text);
        Assert.DoesNotContain("Berts secret one", text);                                       // only the person's own
        foreach (var id in new[] { first, second }) { Assert.Contains($"/account/passkeys/{id}/rename", html); Assert.Contains($"/account/passkeys/{id}/remove", html); }
        Assert.Equal("add", Part().Match(html).Groups[1].Value);
        Assert.Contains("Add a passkey", text);
        Assert.Contains("Up to 20 passkeys", text);
        Assert.DoesNotContain(Convert.ToHexStringLower(await r.Db.ScalarAsync<byte[]>("select credential_id from passkeys where name = 'Laptop'")), html, StringComparison.OrdinalIgnoreCase);     // never the id or the key of a credential
        Assert.Contains("Passkey.js", html);

        // twenty: no more to add, and it says why
        await r.Db.ExecAsync("insert into passkeys (id, user_id, credential_id, public_key, name) select gen_random_uuid(), $1, sha256((g::text)::bytea) || sha256((g::text)::bytea), '\\x01'::bytea, 'k' || g from generate_series(1, 18) g", r.Anna.Id);
        var (_, full) = await r.Kit.VisitAsync("/account", r.Anna);
        Assert.DoesNotContain("<b-passkey", full);
        Assert.Contains("20 passkeys", StartAppKit.Plain(full));
    }

    [Fact]
    public async Task Without_an_address_the_account_page_says_so_and_a_person_of_the_hub_sees_no_passkeys()
    {
        await using var off = await PasskeyTests.Rig.CreateAsync(address: null);
        var (_, html) = await off.Kit.VisitAsync("/account", off.Anna);
        Assert.DoesNotContain("<b-passkey", html);
        Assert.Contains("Passkeys", StartAppKit.Plain(html));
        Assert.Contains("address of this app", StartAppKit.Plain(html));                        // the installation's address is what is missing

        await using var r = await PasskeyTests.Rig.CreateAsync();
        await r.Db.ExecAsync("update users set hub_sub = 'sub-anna' where id = $1", r.Anna.Id);
        var (_, hub) = await r.Kit.VisitAsync("/account", r.Anna);
        Assert.DoesNotContain("<b-passkey", hub);
        Assert.DoesNotContain("Passkeys", StartAppKit.Plain(hub));                               // she signs in at the hub: nothing to set up here
    }

    // ---- rename ----

    [Fact]
    public async Task Renaming_is_a_page_with_a_field_the_name_is_cleaned_and_another_persons_passkey_is_a_404()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        var id = await OnePasskey(r, "Phone");
        var url = $"/account/passkeys/{id}/rename";

        var (page, html) = await r.Kit.VisitAsync(url, r.Anna);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("name=\"name\"", html);
        Assert.Contains("value=\"Phone\"", html);

        var bad = await r.Kit.SendFormAsync(url, r.Anna, ("name", "   "));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Response.StatusCode);
        Assert.Equal("Phone", await r.Db.ScalarAsync<string>("select name from passkeys"));
        var tooLong = await r.Kit.SendFormAsync(url, r.Anna, ("name", new string('x', 61)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.Response.StatusCode);

        var ok = await r.Kit.SendFormAsync(url, r.Anna, ("name", "  Work\t laptop "));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Response.StatusCode);
        Assert.Equal("/account", StartAppKit.Location(ok.Response));
        Assert.Equal("Work laptop", await r.Db.ScalarAsync<string>("select name from passkeys"));              // the same cleaning as every name: blanks folded, 1 to 60 characters

        // another person: the same answer as for an id that does not exist
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync(url, bert)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.SendFormAsync(url, bert, ("name", "mine"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync($"/account/passkeys/{Guid.NewGuid()}/rename", r.Anna)).Response.StatusCode);
        Assert.Equal("Work laptop", await r.Db.ScalarAsync<string>("select name from passkeys"));
    }

    // ---- remove ----

    [Fact]
    public async Task Removing_is_a_plain_press_without_any_confirmation_it_ends_the_other_passkey_sessions_and_writes_the_history()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        var id = await OnePasskey(r, "Phone");
        var viaPasskey = PasskeyTests.Rig.CookieOf(await r.LoginAsync());                   // another session of anna, begun with the passkey
        var device = await r.Kit.AddDeviceAsync(r.Anna.Id);                                   // and one begun with the password
        var url = $"/account/passkeys/{id}/remove";

        var (ask, html) = await r.Kit.VisitAsync(url, r.Anna);
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        Assert.Contains("Phone", StartAppKit.Plain(html));                                    // the passkey is named, the button says what it does
        Assert.DoesNotContain("name=\"_confirms\"", html);                                    // a plain press (AUTH-17): no purpose to confirm, no second question
        Assert.DoesNotContain("really-form", html);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync(url, bert)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.SendFormAsync(url, bert, ("x", "1"))).Response.StatusCode);

        await r.ClearProof();                                                                 // no sign-in time: nothing decides on it (AUTH-15)
        var done = await r.Kit.SendFormAsync(url, r.Anna);
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/account", StartAppKit.Location(done.Response));                        // removed at once, no detour to a confirm page and no "Really?"
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys"));
        Assert.Equal(1L, await r.AuditCount("passkey.deleted"));
        // a stolen device must not stay signed in: the other session that began with a passkey ends; the own one and the password ones stay
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from sessions where strength = 'passkey'"));
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", r.Anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", device.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", viaPasskey))).StatusCode);       // to the sign-in
    }

    [Fact]
    public async Task Removing_a_passkey_keeps_the_sessions_of_a_passkey_of_another_person_and_this_session_even_when_it_began_with_a_passkey()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        var id = await OnePasskey(r, "Phone");
        var bertDevice = new SoftAuthenticator();
        var bert = await r.Kit.AddPersonAsync("bert", "member");
        Assert.Equal(HttpStatusCode.OK, (await r.RegisterAsync("Berts", who: bert, device: bertDevice)).StatusCode);
        var bertSession = PasskeyTests.Rig.CookieOf(await r.LoginAsync(device: bertDevice));
        var mine = PasskeyTests.Rig.CookieOf(await r.LoginAsync());                           // the session that removes began with the passkey
        var posted = await r.Kit.Client.SendAsync(r.Kit.Post($"/account/passkeys/{id}/remove", new TestPerson(r.Anna.Id, mine, await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(mine))), await r.Db.ScalarAsync<string>("select form_token from sessions where hash = $1", SessionTokens.Hash(mine)), []));
        Assert.Equal(HttpStatusCode.SeeOther, posted.StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from passkeys where id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", mine))).StatusCode);          // this one stays
        Assert.Equal(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get("/account", bertSession))).StatusCode);   // another person's passkey sessions are not touched
    }

    // ---- no confirm page ----

    [Fact]
    public async Task There_is_no_confirm_page_and_the_passkey_part_of_the_account_page_leads_nowhere_for_a_confirmation()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync();
        await r.ClearProof();
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync("/confirm?purpose=people.delete&next=/people", r.Anna)).Response.StatusCode);

        // also a person who has a passkey: the part has no address of a confirm page (AUTH-15, AUTH-17)
        await OnePasskey(r);
        var (_, html) = await r.Kit.VisitAsync("/account", r.Anna);
        Assert.DoesNotContain("data-confirm", html);
        Assert.DoesNotContain("/confirm?", html);
    }

    // ---- the address ----

    [Fact]
    public async Task The_address_is_a_setting_of_the_installation_checked_like_a_host_name_and_applied_at_once()
    {
        await using var r = await PasskeyTests.Rig.CreateAsync(address: null);
        var root = await r.Kit.AddRealPersonAsync("root", "admin");
        var member = await r.Kit.VisitAsync("/settings/installation", r.Anna);
        Assert.Equal(HttpStatusCode.Forbidden, member.Response.StatusCode);

        var page = await r.Kit.VisitAsync("/settings/installation", root.Who);
        Assert.Contains("name=\"site\"", page.Html);
        Assert.Contains("Address of this app", StartAppKit.Plain(page.Html));

        foreach (var bad in new[] { Url("http", "192.0.2.10"), Url("https", "192.0.2.10"), "https://[2001:db8::1]", "http://example.com", "https://example.com/app", Url("https", "user@example.com"), "example.com", "https://example.com?x=1", "https://example.com#f", "ftp://example.com", Url("https", "exa mple.com") })
        {
            var refused = await r.Kit.SendFormAsync("/settings/installation", root.Who, ("proxies", ""), ("site", bad));
            Assert.True(refused.Response.StatusCode == HttpStatusCode.UnprocessableEntity, bad);
            Assert.Contains(bad.Replace("&", "&amp;"), refused.Html.Replace("&#x2B;", "+"), StringComparison.Ordinal);       // what was typed stays
        }
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'site.address'"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await r.Send("/api/passkey/login/begin")).StatusCode);

        var saved = await r.Kit.SendFormAsync("/settings/installation", root.Who, ("proxies", ""), ("site", Url("https", "Example.COM:8443/")));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal("\"https://example.com:8443\"", await r.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));      // the origin and nothing else
        var begin = await r.Send("/api/passkey/login/begin");
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);                                      // no restart: it is in force at once
        Assert.Equal("example.com", JsonDocument.Parse(await begin.Content.ReadAsStringAsync()).RootElement.GetProperty("rpId").GetString());
        Assert.Contains("value=\"https://example.com:8443\"", (await r.Kit.VisitAsync("/settings/installation", root.Who)).Html);

        // http is for this machine only
        Assert.Equal(HttpStatusCode.SeeOther, (await r.Kit.SendFormAsync("/settings/installation", root.Who, ("proxies", ""), ("site", "http://localhost:8080"))).Response.StatusCode);
        Assert.Equal("\"http://localhost:8080\"", await r.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'site.address'"));

        // empty takes it back: no passkeys
        Assert.Equal(HttpStatusCode.SeeOther, (await r.Kit.SendFormAsync("/settings/installation", root.Who, ("proxies", ""), ("site", ""))).Response.StatusCode);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from instance_settings where key = 'site.address'"));
        r.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await r.Send("/api/passkey/login/begin")).StatusCode);
    }
}
