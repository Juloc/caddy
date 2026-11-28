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
            var texts = File.ReadAllText(Path.Combine(Root(), "src", "Caddy", "wwwroot", "i18n", lang + ".js"));
            var missing = codes.Where(c => !texts.Contains($"\"err.{c}\"") && !texts.Contains($"\"gate.denied.{c}\"")).Order().ToList();
            Assert.True(missing.Count == 0, $"{lang}: no text for {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public void Saving_the_keys_of_a_DNS_provider_needs_a_confirmation_of_the_person()   // AUTH-15 (the base's own tests cover how the confirmation works)
    {
        var code = File.ReadAllText(Path.Combine(Root(), "src", "Caddy", "Proxy", "ProxyEndpoints.cs"));
        foreach (var start in new[] { "app.MapPost(\"/api/dns-providers\",", "app.MapPut(\"/api/dns-providers/{id:guid}\"," })
        {
            var at = code.IndexOf(start, StringComparison.Ordinal); Assert.True(at >= 0, start);
            var handler = code[at..code.IndexOf(".RequireRole(", at, StringComparison.Ordinal)];
            Assert.Contains("RequireAsync(ctx, StepUpPurpose)", handler);
        }
        var page = File.ReadAllText(Path.Combine(Root(), "src", "Caddy", "wwwroot", "pages", "providers.js"));
        Assert.Contains("withStepUp(", page);   // the page asks and tries again instead of showing "stepup.needed"
    }

    [GeneratedRegex(@"\bDateTime(Offset)?\.(Utc)?Now\b")]
    private static partial Regex ClockCall();

    /// <summary>Error.Invalid("code", …), Error.Conflict("code", …), new Error(ErrorKind.X, "code", …): codes written as a literal.</summary>
    [GeneratedRegex("""(?:Error\.(?:Invalid|Conflict|NotFound|Forbidden|Unauthorized)\(|new Error\(ErrorKind\.\w+,\s*)"([a-z_]+\.[a-z_.]+)"[,)]""")]
    private static partial Regex ErrorCode();
}
