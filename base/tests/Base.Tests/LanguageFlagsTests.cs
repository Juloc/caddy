using Base.Ui;

namespace Base.Tests;

/// <summary>LanguageFlags: the country of a language, the flag alone for sound and the flag with the CC mark for subtitles only, the unknown code, the words for a screen reader.</summary>
public class LanguageFlagsTests
{
    private static string Render(IComponent c, string language = "en") => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts(
        ("langname.de", language == "de" ? "Deutsch" : "German"), ("langname.en", language == "de" ? "Englisch" : "English"), ("langname.ja", "Japanese"), ("langname.pt", "Portuguese"),
        ("langflags.audio", "{language} (audio)"), ("langflags.subtitles", "{language} (subtitles)")));

    [Theory]
    [InlineData("de", null, "de")]
    [InlineData("DE", null, "de")]
    [InlineData("en", null, "gb")]
    [InlineData("en", "us", "us")]
    [InlineData("en", "au", "au")]
    [InlineData("en", "fr", "gb")]          // a region that is no English one: the language's own country
    [InlineData("ja", null, "jp")]
    [InlineData("ko", null, "kr")]
    [InlineData("zh", null, "cn")]
    [InlineData("zh", "tw", "tw")]
    [InlineData("pt", null, "pt")]
    [InlineData("pt", "br", "br")]
    [InlineData("pt-BR", null, "pt")]       // a language tag is read by its language
    [InlineData("es", "mx", "mx")]
    [InlineData("fr", null, "fr")]
    [InlineData("it", null, "it")]
    public void The_country_of_a_language_follows_the_table_and_the_region(string language, string? region, string country) => Assert.Equal(country, LanguageFlags.CountryOf(language, region));

    [Theory]
    [InlineData("xx")]
    [InlineData("")]
    [InlineData(null)]
    public void A_language_with_no_country_has_none(string? language) => Assert.Null(LanguageFlags.CountryOf(language));

    [Fact]
    public void Every_country_the_part_chooses_has_a_flag_file()
    {
        var flags = Directory.GetFiles(Repo.Path_("src", "Base.Ui", "Kit", "flags"), "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet();
        foreach (var code in new[] { "de", "en", "ja", "ko", "zh", "fr", "es", "it", "pt", "ru", "nl", "pl", "tr", "sv", "da", "no", "nb", "nn", "fi", "cs", "sk", "hu", "ro", "bg", "el", "uk", "he", "ar", "hi", "th", "vi", "id", "ms", "hr", "sr", "sl", "et", "lv", "lt", "is" })
        {
            foreach (var region in new string?[] { null, "us", "ca", "au", "nz", "ie", "in", "br", "mx", "tw", "hk" })
                Assert.Contains(LanguageFlags.CountryOf(code, region)!, flags);
        }
    }

    [Fact]
    public void Sound_is_the_flag_alone_and_subtitles_only_is_the_flag_with_the_cc_mark_and_each_is_named_for_a_screen_reader()
    {
        var html = Render(new LanguageFlags(new LanguageFlag("de"), new LanguageFlag("en", Audio: false)));
        Assert.StartsWith("<span class=\"lang-flags\">", html);
        Assert.Contains("<span class=\"lang-flag\" role=\"img\" aria-label=\"German (audio)\"><img class=\"flag\" src=\"/a/test/flags/de.svg\" alt=\"\" width=\"16\" height=\"12\"", html);
        Assert.Contains("<span class=\"lang-flag subtitles\" role=\"img\" aria-label=\"English (subtitles)\"><img class=\"flag\" src=\"/a/test/flags/gb.svg\"", html);
        Assert.Equal(1, html.Split("#subtitles").Length - 1);                                         // the CC mark only on the subtitles flag
        Assert.Contains("lang-cc", html);
        Assert.Contains("/flags/us.svg", Render(new LanguageFlags(new LanguageFlag("en")) { Region = "us" }));
        Assert.Contains("width=\"24\" height=\"18\"", Render(new LanguageFlags(new LanguageFlag("de")) { Width = 24 }));
        Assert.Contains("aria-label=\"Deutsch (audio)\"", Render(new LanguageFlags(new LanguageFlag("de")), "de"));
        Assert.DoesNotContain("style=", html);
    }

    [Fact]
    public void An_unknown_code_stands_as_quiet_text_named_by_its_code_and_an_empty_list_writes_nothing()
    {
        var html = Render(new LanguageFlags(new LanguageFlag("xx"), new LanguageFlag("pt", Audio: false)));
        Assert.Contains("aria-label=\"XX (audio)\"><span class=\"flag-code\">XX</span>", html);          // no name text, no country: the code
        Assert.Contains("aria-label=\"Portuguese (subtitles)\"", html);
        Assert.Equal("", Render(new LanguageFlags()));
        Assert.DoesNotContain("<img", Render(new LanguageFlags(new LanguageFlag("")))); 
    }

    [Fact]
    public void The_cc_symbol_is_in_the_sprite_and_the_rules_use_tokens_only()
    {
        Assert.True(IconSprite.Has(Ic.Subtitles));
        var css = File.ReadAllText(Repo.Path_("src", "Base.Ui", "Components", "LanguageFlags", "LanguageFlags.css"));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", css);
        Assert.Contains(".lang-cc { position: absolute;", css);
    }
}
