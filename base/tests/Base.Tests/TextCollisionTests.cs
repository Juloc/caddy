using Base.Ui;

namespace Base.Tests;

/// <summary>A text key that two modules both have: the start stops and names the key and both files, unless the later module marks it '#! override' in both languages.</summary>
public class TextCollisionTests
{
    private static (string, Func<string, TextReader>) Module(string name, string de, string en) => (name, l => new StringReader(l == "de" ? de : en));

    [Fact]
    public void The_same_key_in_two_modules_stops_the_start_and_names_the_key_and_both_files()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Texts.LoadModules([Module("Base.Ui", "save = Speichern", "save = Save"), Module("MyApp", "save = Sichern", "save = Keep")]));
        Assert.Contains("'save'", e.Message);
        Assert.Contains("Base.Ui (texts/de.txt)", e.Message);
        Assert.Contains("MyApp (texts/de.txt)", e.Message);
    }

    [Fact]
    public void An_override_on_purpose_replaces_the_text_of_the_base()
    {
        var all = Texts.LoadModules([Module("Base.Ui", "save = Speichern", "save = Save"), Module("MyApp", "# why\n#! override\nsave = Sichern", "#! override\nsave = Keep")]);
        Assert.Equal("Sichern", System.Text.Encoding.UTF8.GetString(all["de"].Get("save")));
        Assert.Equal("Keep", System.Text.Encoding.UTF8.GetString(all["en"].Get("save")));
    }

    [Fact]
    public void An_override_in_one_language_only_or_of_nothing_stops_the_start()
    {
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules([Module("Base.Ui", "save = a", "save = a"), Module("MyApp", "#! override\nsave = b", "save = b")]));
        var e = Assert.Throws<InvalidOperationException>(() => Texts.LoadModules([Module("Base.Ui", "save = a", "save = a"), Module("MyApp", "#! override\nother = b", "#! override\nother = b")]));
        Assert.Contains("no earlier module", e.Message);
    }

    [Fact]
    public void A_blank_line_ends_the_marker()
    {
        Assert.Throws<InvalidOperationException>(() => Texts.LoadModules([Module("Base.Ui", "save = a", "save = a"), Module("MyApp", "#! override\n\nsave = b", "#! override\n\nsave = b")]));
    }
}
