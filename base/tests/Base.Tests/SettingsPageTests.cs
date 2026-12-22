using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The settings of the base (step 6a, OPS-03, SEC-03): the person's appearance card of every app, the installation's settings for the administrator, and the services under them: unknown keys are refused, a member cannot write the
/// installation's. Saving the installation asks no "Really?", as in 0.x.
/// </summary>
public class SettingsPageTests
{
    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    [Fact]
    public async Task The_installation_settings_are_for_the_administrator_and_a_member_can_neither_read_nor_write_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("mia", "member");

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/settings/installation", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendFormAsync("/settings/installation", member, ("proxies", "192.0.2.10"))).Response.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from instance_settings"));

        var (response, html) = await kit.VisitAsync("/settings/installation", admin.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("calls=1, trips=2, statements=2", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        var text = StartAppKit.Plain(html);
        Assert.Contains("Trusted proxies", text);
        Assert.Contains("Addresses, networks or host names of the reverse proxy in front of this app", text);          // the 0.x explanation
        Assert.Contains("<textarea", html);
    }

    [Fact]
    public async Task The_trusted_proxies_are_checked_line_by_line_saved_applied_at_once_and_taken_back_by_an_empty_list()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var proxies = kit.App.Services.GetRequiredService<ProxyTrust>();
        Assert.True(proxies.Unset);

        // a line that is no address, network or host name stands at the field in words, and nothing is stored
        var bad = await kit.SendFormAsync("/settings/installation", admin.Who, ("proxies", "192.0.2.10\nnot@address"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Response.StatusCode);
        Assert.Contains("Every line must be an address, a network or a host name.", bad.Html);
        Assert.Contains("not@address", bad.Html);                                                         // what was typed stays
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from instance_settings"));

        // no critical step on this page: it saves at once, without "Really?" (as 0.x)
        var saved = await kit.SendFormAsync("/settings/installation", admin.Who, ("proxies", "192.0.2.10\n192.0.2.0/24, 2001:db8::/32"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal("/settings/installation", StartAppKit.Location(saved.Response));
        Assert.Equal(["192.0.2.10", "192.0.2.0/24", "2001:db8::/32"], JsonSerializer.Deserialize<string[]>(await db.ScalarAsync<string>("select value::text from instance_settings where key = 'proxy.trusted'"))!);
        Assert.False(proxies.Unset);                                                                         // effective at once
        Assert.True(proxies.IsTrusted(System.Net.IPAddress.Parse("192.0.2.77")));
        Assert.False(proxies.IsTrusted(System.Net.IPAddress.Parse("198.51.100.9")));
        Assert.Contains("192.0.2.10\n192.0.2.0/24\n2001:db8::/32", (await kit.VisitAsync("/settings/installation", admin.Who)).Html.Replace("\r", ""));

        var emptied = await kit.SendFormAsync("/settings/installation", admin.Who, ("proxies", " \n "));
        Assert.Equal(HttpStatusCode.SeeOther, emptied.Response.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from instance_settings"));
        Assert.True(proxies.Unset);
    }

    [Fact]
    public async Task The_stored_proxies_are_applied_when_the_app_starts()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await kit.SendFormAsync("/settings/installation", admin.Who, ("proxies", "192.0.2.10"));
        await kit.DisposeAsync();

        await using var again = await StartAppKit.StartAsync(db);
        Assert.False(again.App.Services.GetRequiredService<ProxyTrust>().Unset);
        Assert.True(again.App.Services.GetRequiredService<ProxyTrust>().IsTrusted(System.Net.IPAddress.Parse("192.0.2.10")));
    }

    /// <summary>A service of an app that needs the settings: a real read, because the settings can be read over the request's own connection.</summary>
    private sealed class ReadTwoKinds(SettingRules rules) : Service<None, string>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);

        protected override async ValueTask<Result<string>> Run(Call<None> c)
        {
            var batch = c.Sql.Batch();
            var instance = batch.AddInstance();
            var person = batch.AddPerson(c.UserId);
            await batch.RunAsync(c.Ct);
            var own = SettingsRead.Declared(person, rules, SettingScope.Person);
            return string.Join(",", SettingsRead.Declared(instance, rules, SettingScope.Instance).Keys.Order()) + "|" + string.Join(",", own.Keys.Order()) + "|" + (await c.Sql.InstanceAsync(rules, c.Ct)).Count;
        }
    }

    [Fact]
    public async Task A_service_reads_the_settings_over_the_request_connection_as_a_real_read_in_one_trip_with_the_declared_keys_only()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var save = kit.App.Services.GetRequiredService<SaveInstallationSettings>();
        var savePerson = kit.App.Services.GetRequiredService<SaveSettings>();
        var scope = kit.App.Services.CreateScope().ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(admin.Token, ct);
        Assert.True((await scope.Run(save, new SaveSettingsInput([new SettingChange(ProxyTrust.SettingKey, "[\"192.0.2.0/24\"]")]), ct)).Ok);
        Assert.True((await scope.Run(savePerson, new SaveSettingsInput([SettingChange.Text("scheme", "dark")]), ct)).Ok);
        await db.ExecAsync("insert into instance_settings (key, value) values ('old.key', 'true')");
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'old.key', 'true')", admin.Id);

        var read = new ReadTwoKinds(kit.App.Services.GetRequiredService<SettingRules>());
        Assert.Equal(Op.Read, read.Info.Op);
        var reader = kit.App.Services.CreateScope().ServiceProvider.GetRequiredService<RequestScope>();
        await reader.ResolveCallerAsync(admin.Token, ct);
        var before = reader.Sql.Trips;
        var answer = await reader.Run(read, default, ct);
        Assert.Equal("proxy.trusted|lang,scheme|1", answer.Value);                                  // the left-over keys are not shown, on either way to read
        Assert.Equal(2, reader.Sql.Trips - before);                                            // the batch of two reads is one trip, the single read the second
    }

    [Fact]
    public async Task The_services_refuse_unknown_keys_and_values_and_a_member_cannot_run_the_installations_service()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("mia", "member");
        var ct = TestContext.Current.CancellationToken;

        async Task<RequestScope> ScopeOf(string token)
        {
            var scope = kit.App.Services.CreateScope().ServiceProvider.GetRequiredService<RequestScope>();
            await scope.ResolveCallerAsync(token, ct);
            return scope;
        }
        var saveInstallation = kit.App.Services.GetRequiredService<SaveInstallationSettings>();
        var savePerson = kit.App.Services.GetRequiredService<SaveSettings>();
        var readInstallation = kit.App.Services.GetRequiredService<ReadInstallationSettings>();
        var readPerson = kit.App.Services.GetRequiredService<ReadPersonSettings>();

        // the installation's: only the keys of the installation, only values the rule takes; a person's key is no key of the installation
        var scope = await ScopeOf(admin.Token);
        foreach (var change in new[] { new SettingChange("nonsense", "\"x\""), new SettingChange("lang", "\"de\""), new SettingChange(ProxyTrust.SettingKey, "\"not a list\""), new SettingChange(ProxyTrust.SettingKey, "[\"no pe\"]"), new SettingChange(ProxyTrust.SettingKey, "{") })
        {
            var refused = await scope.Run(saveInstallation, new SaveSettingsInput([change]), ct);
            Assert.Equal(ErrorKind.Invalid, refused.Error!.Kind);
        }
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from instance_settings"));
        Assert.True((await scope.Run(saveInstallation, new SaveSettingsInput([new SettingChange(ProxyTrust.SettingKey, "[\"192.0.2.0/24\"]")]), ct)).Ok);
        Assert.Equal(["proxy.trusted"], (await scope.Run(readInstallation, default, ct)).Value.Keys.ToArray());

        // a member holds no permission of the installation: refused before anything is looked at
        var memberScope = await ScopeOf(member.Token);
        Assert.Equal(ErrorKind.Forbidden, (await memberScope.Run(saveInstallation, new SaveSettingsInput([new SettingChange(ProxyTrust.SettingKey, "[\"192.0.2.0/24\"]")]), ct)).Error!.Kind);
        Assert.Equal(ErrorKind.Forbidden, (await memberScope.Run(readInstallation, default, ct)).Error!.Kind);

        // the person's own: an unknown key and a value the rule refuses change nothing; the installation's key is no key of a person
        Assert.Equal(ErrorKind.Invalid, (await memberScope.Run(savePerson, new SaveSettingsInput([new SettingChange("nonsense", "true")]), ct)).Error!.Kind);
        Assert.Equal(ErrorKind.Invalid, (await memberScope.Run(savePerson, new SaveSettingsInput([new SettingChange(ProxyTrust.SettingKey, "[\"192.0.2.1\"]")]), ct)).Error!.Kind);
        Assert.Equal(ErrorKind.Invalid, (await memberScope.Run(savePerson, new SaveSettingsInput([SettingChange.Text("scheme", "purple")]), ct)).Error!.Kind);
        Assert.True((await memberScope.Run(savePerson, new SaveSettingsInput([SettingChange.Text("scheme", "dark")]), ct)).Ok);
        // a leftover key of an old version is stored but not shown
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'old.key', 'true')", member.Id);
        Assert.Equal(["scheme"], (await memberScope.Run(readPerson, default, ct)).Value.Keys.OrderBy(k => k).ToArray());
        // and only their own: the administrator has their language, not the member's colour scheme
        Assert.Equal(["lang"], (await (await ScopeOf(admin.Token)).Run(readPerson, default, ct)).Value.Keys.ToArray());
    }

    [Fact]
    public void The_colour_rule_takes_only_rrggbb_and_stores_it_in_lower_case()
    {
        // 0.x: HttpTests.Settings_accept_only_known_keys_and_checked_values; the rule is the same code behind the appearance card (COLOR-01)
        var rule = SettingRules.OfTheBase.Single(r => r.Key == "accent");
        Assert.Equal(SettingScope.Person, rule.Scope);
        string? Normalize(SettingRule r, string json) { using var doc = JsonDocument.Parse(json); return r.Normalize(doc.RootElement.Clone()); }
        Assert.Equal("\"#00e5ff\"", Normalize(rule, "\"#00E5FF\""));
        foreach (var bad in new[] { "\"red\"", "\"#00e5f\"", "\"#00e5ffaa\"", "\"url(x)\"", "\"#00e5fg\"", "5", "null", "[\"#00e5ff\"]" })
            Assert.Null(Normalize(rule, bad));
        // the same for the language and the light, the other two settings of a person in the base
        Assert.Null(Normalize(SettingRules.OfTheBase.Single(r => r.Key == "lang"), "\"klingon\""));
        Assert.Null(Normalize(SettingRules.OfTheBase.Single(r => r.Key == "scheme"), "5"));
    }

    [Fact]
    public void The_density_rule_takes_only_the_three_densities_and_app()
    {
        var rule = SettingRules.OfTheBase.Single(r => r.Key == "density");
        Assert.Equal(SettingScope.Person, rule.Scope);
        string? Normalize(string json) { using var doc = JsonDocument.Parse(json); return rule.Normalize(doc.RootElement.Clone()); }
        foreach (var good in new[] { "app", "compact", "normal", "airy" }) Assert.Equal($"\"{good}\"", Normalize($"\"{good}\""));
        foreach (var bad in new[] { "\"roomy\"", "\"Airy\"", "\"\"", "5", "null", "[\"airy\"]" }) Assert.Null(Normalize(bad));
    }

    [Fact]
    public async Task The_appearance_card_posts_to_the_base_and_leads_back_only_to_a_path_of_this_server()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("mia", "member");

        // the page of the base shows the card alone, and the app's settings page shows it with its own card
        var alone = await kit.VisitAsync("/settings/appearance", member);
        Assert.Equal(HttpStatusCode.OK, alone.Response.StatusCode);
        Assert.Contains("action=\"/settings/appearance\"", alone.Html);
        Assert.Contains("name=\"scheme\" value=\"dark\"", alone.Html);
        // the app's settings page no longer repeats the card (decision 422): it links to the area, whose card leads back to the area itself
        var inApp = (await kit.VisitAsync("/settings", member)).Html;
        Assert.Contains("class=\"area-item\" href=\"/settings/appearance\"", inApp);
        Assert.Contains("<input type=\"hidden\" name=\"next\" value=\"/settings/appearance\">", alone.Html);
        Assert.Contains("class=\"area-item\" href=\"/settings/list\"", inApp);                    // the list setting is the app's own area
        Assert.Contains("name=\"hideDone\"", (await kit.VisitAsync("/settings/list", member)).Html);

        string[] fields = ["scheme", "dark", "lang", "en", "accent", "", "accent_custom", "#888888", "accent_custom_was", "#888888"];
        (string, string)[] Form(string next) => [.. Enumerable.Range(0, fields.Length / 2).Select(i => (fields[i * 2], fields[i * 2 + 1])), ("next", next)];
        Assert.Equal("/settings", StartAppKit.Location((await kit.SendFormAsync("/settings/appearance", member, Form("/settings"))).Response));
        // an address of another server, a protocol-relative one and nothing at all lead to the base's own page
        foreach (var next in new[] { "https://evil.example/x", "//evil.example", "javascript:alert(1)", "\\evil.example", "" })
            Assert.Equal("/settings/appearance", StartAppKit.Location((await kit.SendFormAsync("/settings/appearance", member, Form(next))).Response));
        // every signed-in person has an appearance, whatever the role
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/settings/appearance", await kit.AddPersonAsync("vic", "viewer"), Form("/settings"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/settings/appearance", null)).Response.StatusCode);
    }
}
