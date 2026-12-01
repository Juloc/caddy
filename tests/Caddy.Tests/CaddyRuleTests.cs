using System.Text.RegularExpressions;

namespace Caddy.Tests;

/// <summary>Rules of base/RULES.md checked on Caddy's own code (the base's check-app.sh does not cover these yet; found by the rule audit of 2026-11-28).</summary>
public partial class CaddyRuleTests
{
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
    private static IEnumerable<string> Sources() => Directory.EnumerateFiles(Path.Combine(Root(), "src", "Caddy"), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void No_code_asks_the_system_clock_directly()   // CODE-05
    {
        var hits = Sources().SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => ClockCall().IsMatch(x.l)).Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.Empty(hits);
    }

    [Fact]
    public void Every_error_code_of_the_server_has_a_text_in_both_languages()   // I18N-02
    {
        var codes = Sources().SelectMany(f => ErrorCode().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToHashSet();
        foreach (var lang in new[] { "de", "en" })
        {
            var keys = File.ReadLines(Path.Combine(Root(), "src", "Caddy", "Texts", lang + ".txt")).Where(l => l.Contains(" = ")).Select(l => l[..l.IndexOf(" = ", StringComparison.Ordinal)].Trim()).ToList();
            // err.<code>, or a key of the app ending in .<code> (the text of a field's error, form.error.<code>; the gate's denied codes)
            var missing = codes.Where(c => !keys.Contains("err." + c) && !keys.Any(k => k.EndsWith("." + c, StringComparison.Ordinal))).Order().ToList();
            Assert.True(missing.Count == 0, $"{lang}: no text for {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public void Saving_the_keys_of_a_DNS_provider_needs_a_confirmation_of_the_person()   // AUTH-15 (the base's own tests cover how the confirmation works)
    {
        // 0.x read the source of the endpoints for RequireAsync(ctx, StepUpPurpose); on 1.0 the service declares its step-up and the framework refuses the call before anything is read or written
        Assert.Equal("dns.provider", new Caddy.Services.CreateProvider(null!).Info.StepUp);
        Assert.Equal("dns.provider", new Caddy.Services.ReplaceProviderKeys(null!).Info.StepUp);
        // the change that carries no keys needs none, and is refused when it changes where the stored keys would be sent
        Assert.Null(new Caddy.Services.UpdateProvider().Info.StepUp);
        // the pages that save keys go through these two services only, and the page leads to the confirm page and back by itself (PageHost: a service that answers stepup.needed)
        var pages = Directory.EnumerateFiles(Path.Combine(Root(), "src", "Caddy", "Pages", "Providers"), "*.cs").Select(File.ReadAllText).ToList();
        Assert.Contains(pages, p => p.Contains("ReplaceProviderKeys") && p.Contains("ProviderKeysChange"));
        Assert.Contains(pages, p => p.Contains("CreateProvider") && p.Contains("NewProvider"));
    }

    [GeneratedRegex(@"\bDateTime(Offset)?\.(Utc)?Now\b")]
    private static partial Regex ClockCall();

    /// <summary>Error.Invalid("code", …), Error.Conflict("code", …), new Error(ErrorKind.X, "code", …): codes written as a literal.</summary>
    [GeneratedRegex("""(?:Error\.(?:Invalid|Conflict|NotFound|Forbidden|Unauthorized)\(|new Error\(ErrorKind\.\w+,\s*)"([a-z_]+\.[a-z_.]+)"[,)]""")]
    private static partial Regex ErrorCode();
}
