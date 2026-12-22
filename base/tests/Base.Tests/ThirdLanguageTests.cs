using Base.Core;
using Base.Ui;

namespace Base.Tests;

/// <summary>A third interface language (decision 561): de and en stay complete, a further language falls back to English per key, and a listed language without a file stops the start.</summary>
public class ThirdLanguageTests
{
    private static readonly string[] Three = ["de", "en", "id"];

    private static (string, Func<string, TextReader?>) Module(string name, string de, string en, string? id) =>
        (name, l => l switch { "de" => new StringReader(de), "en" => new StringReader(en), "id" => id is null ? null : new StringReader(id), _ => null });

    private static string Text(TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));

    [Fact]
    public void A_key_the_third_language_lacks_reads_as_english()
    {
        var all = Texts.LoadModules(Three, [Module("Base.Ui", "save = Speichern\nopen = Offnen", "save = Save\nopen = Open", null), Module("App", "settings = Einstellungen\nsave2 = Sichern", "settings = Settings\nsave2 = Keep", "settings = Pengaturan")]);
        Assert.Equal("Pengaturan", Text(all["id"], "settings"));
        Assert.Equal("Keep", Text(all["id"], "save2"));
        Assert.Equal("Save", Text(all["id"], "save"));
        Assert.Equal("id", all["id"].Language);
        Assert.Equal(Three, all["de"].Offered);
    }

    [Fact]
    public void German_and_english_must_still_match()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(Three, [Module("App", "a = 1\nb = 2", "a = 1", "a = x")]));
        Assert.Contains("'b' only in de", e.Message);
    }

    [Fact]
    public void A_listed_language_without_a_file_in_the_app_stops_the_start_but_not_in_the_base()
    {
        Texts.LoadModules(Three, [Module("Base.Ui", "a = 1", "a = 1", null), Module("App", "b = 1", "b = 1", "b = x")]);
        var e = Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(Three, [Module("Base.Ui", "a = 1", "a = 1", null), Module("App", "b = 1", "b = 1", null)]));
        Assert.Contains("App has no texts/id.txt", e.Message);
        Assert.Contains("BaseAppOptions.Languages", e.Message);
    }

    [Fact]
    public void A_line_the_third_language_has_without_an_english_line_is_refused()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(Three, [Module("App", "a = 1", "a = 1", "a = x\nzzz = y")]));
        Assert.Contains("'zzz'", e.Message);
    }

    [Fact]
    public void The_override_mark_is_checked_between_every_pair_that_has_the_key()
    {
        var baseModule = Module("Base.Ui", "save = a", "save = a", "save = a");
        // marked in de and en but not in id: refused
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(Three, [baseModule, Module("App", "#! override\nsave = b", "#! override\nsave = b", "save = b")]));
        // marked in id only: refused
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(Three, [baseModule, Module("App", "save = b", "save = b", "#! override\nsave = b")]));
        // id has no line for the key: fine
        var all = Texts.LoadModules(Three, [baseModule, Module("App", "#! override\nsave = b\nx = 1", "#! override\nsave = c\nx = 1", "x = 2")]);
        Assert.Equal("c", Text(all["id"], "save"));
    }

    [Fact]
    public void The_languages_of_an_app_start_with_de_and_en_and_are_codes()
    {
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(["en", "de"], [Module("App", "a = 1", "a = 1", null)]));
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(["de", "en", "ID"], [Module("App", "a = 1", "a = 1", "a = 1")]));
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules(["de", "en", "id", "id"], [Module("App", "a = 1", "a = 1", "a = 1")]));
    }

    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(Three, typeof(Page).Assembly);

    [Fact]
    public void A_page_in_indonesian_has_lang_id_and_dates_and_numbers_of_id_ID()
    {
        var id = Real["id"];
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        PageDocument.WriteHead(new Html(buffer, id), null, "Test", "App", id, null, new Assets([typeof(Page).Assembly], new Dictionary<string, byte[]>()), new PageUses());
        Assert.Contains("<html lang=\"id\"", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));

        var ctx = new FormatContext(TimeZoneInfo.Utc, new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        string Show(Wr w) { var b = new System.Buffers.ArrayBufferWriter<byte>(); var h = new Html(b, id, format: ctx); w(ref h); return System.Text.Encoding.UTF8.GetString(b.WrittenSpan); }
        Assert.Contains(">13/12/2026 12:00<", Show((ref Html h) => h.At(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero))));
        Assert.Equal("1.234,5", Show((ref Html h) => h.Num(1234.5, 1)));
        Assert.Equal("Min", id.Format.Weekdays[6]);                       // the 13th of December 2026 is a Sunday
        Assert.Equal("Agu", id.Format.Months[7]);
        Assert.Contains(">5 menit lalu<", Show((ref Html h) => h.Ago(new DateTimeOffset(2026, 12, 13, 11, 55, 0, TimeSpan.Zero))));
        // a base text without an Indonesian line reads as English; German and English are untouched
        Assert.Equal("Save", System.Text.Encoding.UTF8.GetString(id.Get("common.save")));
        Assert.Equal("Speichern", System.Text.Encoding.UTF8.GetString(Real["de"].Get("common.save")));
        Assert.Equal("Bahasa Indonesia", System.Text.Encoding.UTF8.GetString(Real["en"].Get("lang.id")));
    }

    private delegate void Wr(ref Html h);

    [Fact]
    public void The_language_choice_the_cookie_and_the_browser_allow_exactly_the_languages_of_the_app()
    {
        var two = new TextCatalog(Texts.Load(typeof(Page).Assembly));
        var three = new TextCatalog(Real);
        Assert.Equal(["de", "en"], two.Languages);
        Assert.Equal(Three, three.Languages);
        Assert.Equal("de", two.For(null, "id-ID,id;q=0.9").Language);                    // an app without id: the browser's Indonesian falls to German
        Assert.Equal("id", three.For(null, "id-ID,id;q=0.9,en;q=0.5").Language);
        Assert.Equal("en", three.For(null, "fr,en;q=0.5").Language);
        Assert.Equal("id", three.For("id", null).Language);
        Assert.Equal("de", two.For("id", null).Language);
        Assert.Equal("id", Base.Service.Cookies.LanguageValue("id", three.Languages));
        Assert.Null(Base.Service.Cookies.LanguageValue("id", two.Languages));
        Assert.Null(Base.Service.Cookies.LanguageValue("fr", three.Languages));
        Assert.Null(Base.Service.Cookies.LanguageValue(null, three.Languages));
    }

    [Fact]
    public void The_preference_rule_refuses_a_language_the_app_does_not_offer()
    {
        string? Normalize(IReadOnlyList<string> offered, string json) { using var doc = System.Text.Json.JsonDocument.Parse(json); return Base.Web.Settings.SettingRules.OfTheBaseFor(offered).Single(r => r.Key == "lang").Normalize(doc.RootElement.Clone()); }
        Assert.Null(Normalize(["de", "en"], "\"id\""));
        Assert.Equal("\"id\"", Normalize(Three, "\"id\""));
        Assert.Equal("\"system\"", Normalize(Three, "\"system\""));
        Assert.Null(Normalize(Three, "\"fr\""));
    }

    [Fact]
    public async Task The_start_app_with_id_listed_offers_it_and_a_person_in_id_gets_lang_id_and_the_english_fallback()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Languages = ["de", "en", "id"] });
        var member = await kit.AddPersonAsync("Test Person", "member", "id");
        var page = await kit.Client.SendAsync(kit.Get("/", member.Token));
        var html = await StartAppKit.Html(page);
        Assert.True(page.IsSuccessStatusCode, $"status {(int)page.StatusCode}");
        Assert.Contains("<html lang=\"id\"", html);
        Assert.Contains("Daftar", html);                                  // the start app's own Indonesian line
        Assert.Contains("Things to remember", html);                      // a text without an Indonesian line reads as English
        // the appearance settings offer id too (the language choice lives there, decision 487)
        var look = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/settings/appearance", member.Token)));
        Assert.Contains("value=\"id\"", look);

        var set = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("lang", "de"), new("next", "/")]));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, set.StatusCode);
        var back = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("lang", "id"), new("next", "/")]));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, back.StatusCode);
    }

    [Fact]
    public async Task The_start_app_by_default_refuses_the_preference_id_and_a_listed_language_without_a_file_stops_the_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using (var kit = await StartAppKit.StartAsync(db, options: o => o))
        {
            var member = await kit.AddPersonAsync("Test Person", "member");
            var refused = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("lang", "id"), new("next", "/")]));
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
            var html = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", member.Token)));
            Assert.DoesNotContain("value=\"id\"", html);
        }
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var e = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () => { await using var _ = await StartAppKit.StartAsync(db2, options: o => o with { Languages = ["de", "en", "fr"] }); });
        Assert.Contains("texts/fr.txt", e.Message);
    }
}
