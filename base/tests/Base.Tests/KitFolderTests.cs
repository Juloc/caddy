namespace Base.Tests;

/// <summary>The Kit folder (src/Base.Ui/Kit/, decision 355): the tokens, the font, the icons and two scripts. kit.css and demo.html are not in it any more (decision 862): the server puts kit.css together at its start.</summary>
public class KitFolderTests
{
    [Fact]
    public void The_kit_folder_holds_tokens_font_icons_and_two_scripts_and_carries_the_version_of_the_base()
    {
        var dir = Repo.Path_("src", "Base.Ui", "Kit");
        // the flag files are checked by FlagTests, their licence text stands here
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => !(f.StartsWith("flags/", StringComparison.Ordinal) && f.EndsWith(".svg", StringComparison.Ordinal))).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["VERSION", "dock.js", "flags/LICENSE-flag-icons.txt", "fonts/IBMPlexSans-OFL.txt", "fonts/IBMPlexSansVariable.woff2", "fonts/InterTight-OFL.txt", "fonts/InterTightVariable.woff2", "fonts/Manrope-OFL.txt", "fonts/ManropeVariable.woff2", "icons.svg", "kit.js", "tokens.css"], files);
        Assert.Equal(File.ReadAllText(Repo.Path_("VERSION")).Trim(), File.ReadAllText(Path.Combine(dir, "VERSION")).Trim());
        Assert.Contains("system-ui, -apple-system, \"Segoe UI\", Roboto, sans-serif", File.ReadAllText(Path.Combine(dir, "tokens.css")));
        // no dependency: the helper scripts import nothing and the styles import nothing
        Assert.DoesNotContain("import ", File.ReadAllText(Path.Combine(dir, "kit.js")));
        Assert.DoesNotContain("import ", File.ReadAllText(Path.Combine(dir, "dock.js")));       // the helper of the desk's dock (decision 475) is as plain
        Assert.DoesNotContain("@import", Repo.KitCss());
    }
}
