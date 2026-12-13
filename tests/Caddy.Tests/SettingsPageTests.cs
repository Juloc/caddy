using System.Net;
using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using Caddy.Pages;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The proxy's own settings page and the settings page of the person on 1.0 (the 0.x settings page had no test of its own): every setting Caddy declares is on a card or named as being elsewhere, a field never shows a default the rule refuses, a card saves through the base's
/// service and its rules, a wrong value stands at its field with nothing saved, an empty field or the default takes a setting back, and the card that was not posted keeps showing what is stored.
/// </summary>
public sealed class SettingsPageTests
{
    private static readonly string[] Cards = [.. ProxySettingGroups.Cards.Select(c => c.Id)];

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static Task<string?> StoredAsync(AppKit kit, string key) => kit.Data.ScalarAsync<string?>("select value::text from instance_settings where key = $1", default, key);

    [Fact]
    public void Every_setting_Caddy_declares_for_the_installation_is_on_a_card_or_named_as_elsewhere_and_no_card_shows_one_that_is_not_declared()
    {
        var declared = CaddyHost.Options.Settings.Where(r => r.Scope == SettingScope.Instance).Select(r => r.Key).ToHashSet();
        var shown = ProxySettingGroups.Keys.ToList();
        Assert.Equal(shown.Count, shown.Distinct().Count());                                    // on one card each
        Assert.All(shown, k => Assert.Contains(k, declared));                                  // nothing shown that no rule decides
        Assert.Empty(declared.Except(shown).Except(ProxySettingGroups.Elsewhere));              // nothing declared and forgotten
        Assert.All(ProxySettingGroups.Elsewhere, k => Assert.Contains(k, declared));
        Assert.True(shown.Count >= 20, $"{shown.Count} settings on the cards");
        Assert.All(ProxySettingGroups.Cards, c => Assert.DoesNotContain(c.Id, new[] { "limiter", "rate", "errors", "scanner", "scanner-paths", "agent", "lists" }));   // the protection's settings are on its own pages, one place each
    }

    [Fact]
    public void A_field_shows_only_what_its_rule_accepts_the_edges_of_every_number_the_default_of_every_field_and_every_choice()
    {
        var rules = CaddyHost.Options.Settings.Where(r => r.Scope == SettingScope.Instance).ToDictionary(r => r.Key);
        foreach (var field in ProxySettingGroups.Cards.SelectMany(c => c.Fields))
        {
            var rule = rules[field.Key];
            switch (field.Kind)
            {
                case SettingKind.Number:
                    Assert.NotNull(rule.Normalize(Json(field.Default)));                          // what is shown while nothing is stored is valid
                    Assert.NotNull(rule.Normalize(Json(field.Min.ToString())));
                    Assert.NotNull(rule.Normalize(Json(field.Max.ToString())));
                    Assert.Null(rule.Normalize(Json((field.Min - 1).ToString())));                // and the rule is where the field says it is
                    if (field.Max < int.MaxValue) Assert.Null(rule.Normalize(Json((field.Max + 1L).ToString())));
                    break;
                case SettingKind.Switch:
                    Assert.NotNull(rule.Normalize(Json(field.Default)));
                    break;
                case SettingKind.Choice:
                    Assert.Contains(field.Choices, c => c.Value == field.Default);
                    foreach (var choice in field.Choices) Assert.NotNull(rule.Normalize(Json(JsonSerializer.Serialize(choice.Value))));
                    break;
            }
        }
        // the defaults the fields show are the ones the proxy runs with when nothing is stored
        var read = ProxySettingRules.Read(new Dictionary<string, string>());
        Assert.Equal((ProxySettingRules.DefaultWarnDays, ProxySettingRules.DefaultCriticalDays, 443, ProxySettingRules.DefaultCanaryPort), (read.WarnDays, read.CriticalDays, read.PublicPort, read.CanaryPort));
        var guard = ProxySettingGroups.Cards.SelectMany(c => c.Fields).ToDictionary(f => f.Key, f => f.Default);
        Assert.Equal((Caddy.Statistics.StatsSettings.DefaultMegabytes.ToString(), "true"), (guard["stats.maxMegabytes"], guard["stats.enabled"]));
    }

    [Fact]
    public async Task The_page_shows_every_card_and_every_setting_as_a_field_of_its_own_form_and_works_without_script()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/settings/proxy", admin);
        PageKit.Dump("settings-proxy", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1 class=\"page-title\">Proxy settings</h1>", html);
        // one form for the whole page (UI-26) and its one save in the action pill, which names the form: no button of its own in a card
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<form [^>]*action=\"/settings/proxy\""));
        Assert.Contains("id=\"settings-form\"", html);
        Assert.Contains("form=\"settings-form\"", html);
        Assert.Contains("form-actions", html);                                  // the save is a row at the end of the page (user test U11)
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "form=\"settings-form\""));
        foreach (var key in ProxySettingGroups.Keys) Assert.Contains($"name=\"{key}\"", html);
    }

    [Fact]
    public async Task Every_setting_of_the_page_is_in_its_one_form_open_or_in_a_closed_fold_exactly_once_and_the_one_form_saves_them_all()
    {
        // every field of the cards is in one block, the blocks hold nothing else
        var inBlocks = ProxySettingGroups.Blocks.SelectMany(b => b.Keys).ToList();
        Assert.Equal(ProxySettingGroups.Keys.Order(), inBlocks.Order());
        Assert.Equal(inBlocks.Count, inBlocks.Distinct().Count());
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (_, html) = await kit.VisitAsync("/settings/proxy", admin);
        var closed = System.Text.RegularExpressions.Regex.Matches(html, "<details class=\"[^\"]*fold-card[^\"]*\"[^>]*>");
        Assert.Equal(ProxySettingGroups.Blocks.Count(b => b.Fold), closed.Count);
        Assert.DoesNotContain(" open", string.Concat(closed.Select(m => m.Value)));         // folds are closed
        foreach (var block in ProxySettingGroups.Blocks)
            foreach (var key in block.Keys) Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, $"name=\"{System.Text.RegularExpressions.Regex.Escape(key)}\""));
        // a field inside a fold saves with the one form
        var (saved, _) = await kit.PostAsync("/settings/proxy", admin, ("_form", "settings-form"), ("acme.issuer", "acme"), ("acme.staging", "1"), ("cert.warnDays", "21"), ("gate.publicPort", "8443"), ("stats.enabled", "1"), ("stats.maxMegabytes", "700"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("true", await StoredAsync(kit, "acme.staging"));
        Assert.Equal("21", await StoredAsync(kit, "cert.warnDays"));
        Assert.Equal("8443", await StoredAsync(kit, "gate.publicPort"));
        Assert.Equal("700", await StoredAsync(kit, "stats.maxMegabytes"));
    }

    [Fact]
    public async Task A_card_is_saved_through_the_service_a_value_that_is_the_default_or_empty_takes_the_setting_back_and_what_is_stored_comes_back_in_the_field()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (saved, _) = await kit.PostAsync("/settings/proxy?g=certs", admin, ("acme.issuer", "acme"), ("acme.email", "ops@example.com"), ("acme.staging", "1"), ("acme.directory", ""), ("cert.warnDays", "30"), ("cert.criticalDays", "7"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("/settings/proxy", PageKit.Location(saved));
        Assert.Equal("\"ops@example.com\"", await StoredAsync(kit, "acme.email"));
        Assert.Equal("true", await StoredAsync(kit, "acme.staging"));
        Assert.Equal("30", await StoredAsync(kit, "cert.warnDays"));
        Assert.Null(await StoredAsync(kit, "acme.issuer"));                                    // the default is not pinned
        Assert.Null(await StoredAsync(kit, "cert.criticalDays"));
        Assert.Null(await StoredAsync(kit, "acme.directory"));
        var (_, html) = await kit.VisitAsync("/settings/proxy", admin);
        Assert.Contains("value=\"ops@example.com\"", html);
        Assert.Contains("value=\"30\"", html);
        // the proxy reads what was saved
        var settings = await kit.App.Services.GetRequiredService<IProxySettingsSource>().ReadAsync(default);
        Assert.Equal((30, "ops@example.com", true), (settings.WarnDays, settings.AcmeEmail, settings.AcmeStaging));
        // the switch that is not sent is off, a field that is emptied is the default
        var (_, _) = await kit.PostAsync("/settings/proxy?g=certs", admin, ("acme.issuer", "acme"), ("acme.email", ""), ("cert.warnDays", ""), ("cert.criticalDays", ""));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key like 'acme.%' or key like 'cert.%'", default));
    }

    [Fact]
    public async Task A_wrong_value_stands_at_its_field_with_what_was_typed_nothing_of_the_card_is_saved_and_the_other_cards_still_show_what_is_stored()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.PostAsync("/settings/proxy?g=stats", admin, ("stats.enabled", "1"), ("stats.maxMegabytes", "5000"));
        await kit.PostAsync("/settings/proxy?g=gate", admin, ("gate.appUrl", "https://caddy.example.com/"), ("gate.publicPort", "8443"));
        var (bad, html) = await kit.PostAsync("/settings/proxy", admin, ("_form", "settings-form"), ("stats.enabled", "1"), ("stats.maxMegabytes", "5000"), ("gate.appUrl", "https://caddy.example.com/"), ("gate.publicPort", "8443"), ("acme.issuer", "acme"), ("acme.email", "not an address"), ("acme.directory", "javascript:x"), ("cert.warnDays", "1"), ("cert.criticalDays", "many"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        foreach (var field in new[] { "acme.email", "acme.directory", "cert.warnDays", "cert.criticalDays" }) Assert.Contains($"id=\"f-{field}-error\"", html);
        Assert.Contains("value=\"not an address\"", html);                                     // what was typed stays
        Assert.Contains("value=\"many\"", html);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key like 'acme.%' or key like 'cert.%'", default));
        // the cards of the same form that were right show what the form held, which is what is stored
        Assert.Contains("value=\"5000\"", html);
        Assert.Contains("value=\"https://caddy.example.com/\"", html);                         // the form holds what was typed (the rule writes it without the slash when it is saved)
        Assert.Contains("value=\"8443\"", html);
        // a number outside its range is refused by the rule of the setting, not by the page
        var (range, rangeHtml) = await kit.PostAsync("/settings/proxy?g=stats", admin, ("_form", "settings-form"), ("stats.enabled", "1"), ("stats.maxMegabytes", "0"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, range.StatusCode);
        Assert.Contains("id=\"f-stats.maxMegabytes-error\"", rangeHtml);
        // a choice that is none, and a card that does not exist (the limiter is no card of this page: its form is on the protection's)
        var (choice, _) = await kit.PostAsync("/settings/proxy?g=certs", admin, ("acme.issuer", "other"), ("acme.email", ""), ("acme.directory", ""), ("cert.warnDays", "30"), ("cert.criticalDays", "7"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, choice.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync("/settings/proxy?g=limiter", admin, ("guard.enabled", "1"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync("/settings/proxy?g=nothing", admin, ("a", "b"))).Response.StatusCode);
        // the whole form (no group) saves every card by the same rules: a switch it leaves out is off, a number it leaves out takes the default back
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy", admin, ("acme.issuer", "acme"), ("stats.maxMegabytes", "300"))).Response.StatusCode);
    }

    /// <summary>Every setting of the installation as stored, by key (the whole table: a card must leave every key of every other card as it was).</summary>
    private static async Task<Dictionary<string, string>> AllStoredAsync(AppKit kit) =>
        (await kit.Data.QueryAsync("select key, value::text from instance_settings", r => (Key: r.GetString(0), Value: r.GetString(1)), default)).ToDictionary(x => x.Key, x => x.Value);

    [Fact]
    public async Task Saving_one_card_never_changes_a_setting_of_another_and_a_switch_is_read_as_a_browser_posts_it_an_unticked_box_is_absent()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        // every card holds something that is not its default, so a card that touched another's keys would show
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=certs", admin, ("acme.issuer", "internal"), ("acme.email", "ops@example.com"), ("acme.staging", "1"), ("acme.directory", ""), ("cert.warnDays", "30"), ("cert.criticalDays", "7"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=gate", admin, ("gate.appUrl", "https://caddy.example.com"), ("gate.appUpstream", ""), ("gate.publicPort", "8443"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=proxy", admin, ("proxy.probeAddress", ""), ("proxy.adminSocket", ""), ("proxy.secretDirectory", ""), ("proxy.canaryHost", "canary.example.com"), ("proxy.canaryPort", "18444"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=stats", admin, ("stats.maxMegabytes", "300"))).Response.StatusCode);   // the box left out: off, and off is not the default
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=apps", admin, ("apps.reserved", "shop\nblog"))).Response.StatusCode);
        var before = await AllStoredAsync(kit);
        Assert.Equal("true", before["acme.staging"]); Assert.Equal("false", before["stats.enabled"]);

        // a card posted on its own: the keys of every other card stay as they are, byte for byte, also when the form carries the other cards' names (a hand-made form)
        string[] OfCard(string id) => [.. ProxySettingGroups.Cards.First(c => c.Id == id).Fields.Select(f => f.Key)];
        foreach (var card in new[] { "certs", "gate", "proxy", "stats", "apps" })
        {
            var own = OfCard(card);
            var foreign = new (string, string)[] { ("acme.email", "evil@example.com"), ("stats.maxMegabytes", "999"), ("gate.publicPort", "9"), ("apps.reserved", "evil"), ("proxy.canaryHost", "evil.example.com") };
            var fields = foreign.Where(f => !own.Contains(f.Item1)).Concat(Same(before, own)).ToArray();
            Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/settings/proxy?g=" + card, admin, fields)).Response.StatusCode);
            var after = await AllStoredAsync(kit);
            Assert.Equal(before.Where(kv => !own.Contains(kv.Key)).OrderBy(kv => kv.Key), after.Where(kv => !own.Contains(kv.Key)).OrderBy(kv => kv.Key));
        }

        // the switch of a card: a box that is not ticked is not in the post at all, and that is off (acme.staging defaults to off, so the setting goes back to its default; stats.enabled defaults to on, so off is stored)
        var (_, _) = await kit.PostAsync("/settings/proxy?g=certs", admin, ("acme.issuer", "internal"), ("acme.email", "ops@example.com"), ("acme.directory", ""), ("cert.warnDays", "30"), ("cert.criticalDays", "7"));
        Assert.Null(await StoredAsync(kit, "acme.staging"));
        var (_, _) = await kit.PostAsync("/settings/proxy?g=stats", admin, ("stats.enabled", "1"), ("stats.maxMegabytes", "300"));
        Assert.Null(await StoredAsync(kit, "stats.enabled"));                                   // ticked: on, the default
        var (_, _) = await kit.PostAsync("/settings/proxy?g=stats", admin, ("stats.maxMegabytes", "300"));
        Assert.Equal("false", await StoredAsync(kit, "stats.enabled"));
        // and a switch that is sent (the browser's "1") is on again; the cards beside them did not move in either post
        var (_, _) = await kit.PostAsync("/settings/proxy?g=stats", admin, ("stats.enabled", "1"), ("stats.maxMegabytes", "300"));
        Assert.Null(await StoredAsync(kit, "stats.enabled"));                                   // on is its default
        var now = await AllStoredAsync(kit);
        Assert.Equal("\"ops@example.com\"", now["acme.email"]); Assert.Equal("300", now["stats.maxMegabytes"]); Assert.Equal("8443", now["gate.publicPort"]);
        Assert.Equal("[\"shop\",\"blog\"]", now["apps.reserved"].Replace(" ", ""));
        // the page after a post of one card: the others show what is stored (the switch of the stats card is the one that was left out above and is on again)
        var (_, html) = await kit.VisitAsync("/settings/proxy", admin);
        Assert.Contains("value=\"ops@example.com\"", html); Assert.Contains("value=\"8443\"", html); Assert.Contains("value=\"18444\"", html);
    }

    /// <summary>The fields of a card with what is stored for them, as the form of the card would post them (a key that is not stored is left out: the browser sends the field's default; switches only when on).</summary>
    private static IEnumerable<(string, string)> Same(Dictionary<string, string> stored, string[] keys)
    {
        foreach (var k in keys)
        {
            if (!stored.TryGetValue(k, out var json)) { if (k == "stats.enabled") yield return (k, "1"); continue; }      // a switch that is on by default and not stored is ticked in the form
            if (json == "true") yield return (k, "1");
            else if (json == "false") continue;                                               // an unticked box is absent
            else if (json.StartsWith('[')) yield return (k, string.Join('\n', JsonSerializer.Deserialize<string[]>(json)!));
            else if (json.StartsWith('"')) yield return (k, JsonSerializer.Deserialize<string>(json)!);
            else yield return (k, json);
        }
    }

    [Fact]
    public async Task A_card_of_lists_saves_one_item_to_a_line_the_rule_refuses_a_wrong_item_and_an_empty_list_is_the_default()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (saved, _) = await kit.PostAsync("/settings/proxy?g=apps", admin, ("apps.reserved", "shop\nblog\nadmin"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("[\"shop\",\"blog\",\"admin\"]", (await StoredAsync(kit, "apps.reserved"))!.Replace(" ", ""));
        var (_, html) = await kit.VisitAsync("/settings/proxy", admin);
        Assert.Contains("shop\nblog\nadmin", html);                                            // one to a line again
        var (wrong, wrongHtml) = await kit.PostAsync("/settings/proxy?g=apps", admin, ("apps.reserved", "Shop\nok"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains("id=\"f-apps.reserved-error\"", wrongHtml);
        Assert.Contains("Shop", wrongHtml);                                                    // what was typed
        Assert.Equal(3, JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "apps.reserved"))!)!.Length);   // nothing changed
        // an address service that is not https is refused; https goes in
        var (insecure, _) = await kit.PostAsync("/settings/proxy?g=ddns", admin, ("ddns.servicesV4", "ftp://192.0.2.1/ip"), ("ddns.servicesV6", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, insecure.StatusCode);
        var (ok, _) = await kit.PostAsync("/settings/proxy?g=ddns", admin, ("ddns.servicesV4", "https://ip.example.com/"), ("ddns.servicesV6", ""));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Contains("ip.example.com", (await StoredAsync(kit, "ddns.servicesV4"))!);
        Assert.Null(await StoredAsync(kit, "ddns.servicesV6"));
        await kit.PostAsync("/settings/proxy?g=apps", admin, ("apps.reserved", ""));
        Assert.Null(await StoredAsync(kit, "apps.reserved"));
        // the base's own settings (the trusted proxies) are not changed through this page whatever it is sent
        await kit.PostAsync("/settings/proxy?g=gate", admin, ("gate.publicPort", "443"), (Base.Web.ProxyTrust.SettingKey, "192.0.2.1"), ("hub.url", "https://evil.example"));
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key in ($1, 'hub.url')", default, Base.Web.ProxyTrust.SettingKey));
    }

    [Fact]
    public async Task The_settings_page_of_the_person_carries_the_appearance_card_and_the_ways_to_the_other_settings_for_those_who_may()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/settings", admin);
        PageKit.Dump("settings", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("action=\"/settings/appearance\"", html);                              // the card of the base, which the walkthrough's colour step needs here
        Assert.Contains("name=\"scheme\"", html); Assert.Contains("name=\"lang\"", html);
        foreach (var way in new[] { "/account", "/settings/proxy", "/people", "/settings/connections", "/settings/installation" }) Assert.Contains($"href=\"{way}\"", html);
        // every way leads to a page that answers
        foreach (var way in new[] { "/account", "/settings/proxy", "/people", "/settings/connections", "/settings/installation" }) Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync(way, admin)).Response.StatusCode);
        // the menu's place at the foot is this page
        Assert.Contains("href=\"/settings\"", html);
    }
}
