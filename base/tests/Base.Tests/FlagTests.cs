using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>Flag (decision 858): the picture of a country from the files of the base, and the files themselves.</summary>
public partial class FlagTests
{
    private static string Render(IComponent c, string language = "en") =>
        HtmlWriterTests.Render((ref Html h) => c.Write(ref h), new Base.Ui.TextSet(language, System.Collections.Frozen.FrozenDictionary<string, byte[]>.Empty));

    private static string FlagDir => Repo.Path_("src", "Base.Ui", "Kit", "flags");

    [Fact]
    public void A_known_code_is_an_image_with_size_lazy_loading_and_the_file_under_the_build_id()
    {
        var html = Render(new Flag("de"));
        Assert.Matches("^<img class=\"flag\" src=\"/a/test/flags/de\\.svg\" alt=\"[^\"]+\" width=\"24\" height=\"18\" loading=\"lazy\" decoding=\"async\">$", html);
        Assert.Contains("width=\"40\" height=\"30\"", Render(new Flag("de") { Width = 40 }));
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
    }

    [Fact]
    public void Upper_and_lower_case_give_the_same_picture_and_blanks_around_are_ignored()
    {
        var a = Render(new Flag("fr"));
        Assert.Equal(a, Render(new Flag("FR")));
        Assert.Equal(a, Render(new Flag(" Fr ")));
        Assert.Contains("/flags/fr.svg", a);
    }

    [Fact]
    public void An_unknown_code_is_quiet_text_and_an_empty_one_writes_nothing()
    {
        Assert.Equal("<span class=\"flag-code\">ZZ</span>", Render(new Flag("zz")));
        Assert.Equal("<span class=\"flag-code\">ABC</span>", Render(new Flag("abc")));
        Assert.Equal("<span class=\"flag-code\">../</span>", Render(new Flag("../")));
        Assert.Equal("", Render(new Flag("")));
        Assert.Equal("", Render(new Flag(null)));
        Assert.Equal("", Render(new Flag("  ")));
        Assert.DoesNotContain("<img", Render(new Flag("xx")));     // the placeholder of the set is not shipped
    }

    [Fact]
    public void The_alt_is_the_label_of_the_app_encoded_else_the_name_of_the_system_else_the_code()
    {
        var labelled = Render(new Flag("de") { Label = "Germany \"<b>\"" });
        Assert.Contains("alt=\"Germany &quot;&lt;b&gt;&quot;\"", labelled);
        Assert.DoesNotContain("<b>", labelled);
        var named = Render(new Flag("de"), "en");
        var alt = Regex.Match(named, "alt=\"([^\"]*)\"").Groups[1].Value;
        Assert.True(alt is "DE" or "Germany", "alt was " + alt);     // invariant globalization has no names (the code stands in); a machine with them says Germany
        if (alt == "Germany") Assert.Contains("alt=\"Deutschland\"", Render(new Flag("de"), "de"));
        Assert.Equal("EU", Flag.NameOf("en", "eu"));     // not a country: the code
    }

    [Fact]
    public void A_flag_that_is_not_8_to_256_pixels_wide_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(new Flag("de") { Width = 4 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(new Flag("de") { Width = 1000 }));
    }

    [Fact]
    public void Every_file_of_the_folder_is_in_the_assembly_and_is_served_as_a_vendored_svg()
    {
        var files = Directory.GetFiles(FlagDir, "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(files.Length >= 200, "the flags are missing: " + files.Length);
        Assert.Equal(files, Flag.Known.Value.Order(StringComparer.Ordinal).ToArray());
        Assert.All(files, f => Assert.Matches("^[a-z]{2}$", f));
        Assert.True(File.Exists(Path.Combine(FlagDir, "LICENSE-flag-icons.txt")));
        var assets = new Assets([typeof(Page).Assembly], new Dictionary<string, byte[]>());
        Assert.All(files, f => Assert.True(assets.Has("flags/" + f + ".svg"), f));
    }

    [Fact]
    public void Every_shipped_file_is_an_svg_without_script_handlers_or_external_links()
    {
        foreach (var file in Directory.GetFiles(FlagDir, "*.svg"))
        {
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            Assert.StartsWith("<svg ", text);
            Assert.EndsWith("</svg>", text.TrimEnd());
            Assert.True(text.Length < 250_000, name + " is large");
            Assert.False(Regex.IsMatch(text, @"<\s*(script|foreignObject|iframe|object|embed|image|use\b[^>]*(?<!#)href=""(?!#))", RegexOptions.IgnoreCase), name + ": a script, an embedded document or an image");
            Assert.False(Regex.IsMatch(text, @"\son[a-z]+\s*=", RegexOptions.IgnoreCase), name + ": an event handler");
            Assert.False(Regex.IsMatch(text, @"javascript:|data:|@import|<!ENTITY|<!DOCTYPE", RegexOptions.IgnoreCase), name + ": a script address, a data address, an import or an entity");
            foreach (Match m in Regex.Matches(text, @"(?:href|src)\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase))
                Assert.StartsWith("#", m.Groups[1].Value);                               // only a link to a part of the same file
            foreach (Match m in Regex.Matches(text, @"url\(\s*['""]?([^)'""]*)", RegexOptions.IgnoreCase))
                Assert.StartsWith("#", m.Groups[1].Value);
            // an address may stand only as a namespace name of the XML (it is no link)
            foreach (Match m in Regex.Matches(text, @"https?://[^""'\s<>)]*"))
                Assert.Contains(m.Value, new[] { "http://www.w3.org/2000/svg", "http://www.w3.org/1999/xlink" });
        }
    }

    [Fact]
    public void The_licence_and_the_source_are_named_in_third_party()
    {
        var third = File.ReadAllText(Repo.Path_("THIRD-PARTY.md"));
        Assert.Contains("flag-icons", third);
        Assert.Contains("MIT", third);
        var licence = File.ReadAllText(Path.Combine(FlagDir, "LICENSE-flag-icons.txt"));
        Assert.Contains("Permission is hereby granted, free of charge", licence);
        Assert.Contains("Panayiotis Lipiridis", licence);
    }
}
