using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The QR code of the server against the one of the script of 0.x. The fixtures (<c>TestData/qr-fixtures.json</c>) were made by running <c>ui/qr.js</c> itself in Chromium (the script and the
/// script that ran it are in the history of the repository, before 1.0): its modules and its SVG. The port is never tested against itself (TEST-01); the fixtures are frozen.
/// </summary>
public partial class QrTests
{
    private sealed record Fixture(string Text, string[] Rows, string Svg);

    private static readonly Fixture[] Fixtures = JsonSerializer.Deserialize<Fixture[]>(Repo.Read("tests", "Base.Tests", "TestData", "qr-fixtures.json"), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [GeneratedRegex(@"viewBox=""0 0 (\d+) \d+""")]
    private static partial Regex ViewBox();

    [GeneratedRegex(@"<path d=""([^""]*)""")]
    private static partial Regex PathOf();

    private static string[] Rows(bool[][] matrix) => [.. matrix.Select(r => string.Concat(r.Select(b => b ? '1' : '0')))];

    [Fact]
    public void The_fixtures_cover_a_short_text_an_authenticator_address_and_a_long_one()
    {
        Assert.True(Fixtures.Length >= 3);
        Assert.Contains(Fixtures, f => f.Text.StartsWith("otpauth://totp/", StringComparison.Ordinal));
        var sizes = Fixtures.Select(f => f.Rows.Length).Distinct().ToArray();
        Assert.True(sizes.Length >= 4, "versions: " + string.Join(", ", sizes));
        Assert.Contains(sizes, n => n >= 45);                          // version 7 or more: the version bits and several alignment patterns
        Assert.Contains(sizes, n => n <= 25);
    }

    [Fact]
    public void Every_module_equals_the_one_the_script_draws()
    {
        foreach (var fixture in Fixtures)
            Assert.Equal(fixture.Rows, Rows(Qr.Matrix(fixture.Text)));
    }

    [Fact]
    public void The_path_and_the_size_equal_those_of_the_scripts_svg()
    {
        foreach (var fixture in Fixtures)
        {
            var total = int.Parse(ViewBox().Match(fixture.Svg).Groups[1].Value);
            var matrix = Qr.Matrix(fixture.Text);
            Assert.Equal(matrix.Length + 8, total);
            Assert.Equal(PathOf().Match(fixture.Svg).Groups[1].Value, Qr.PathData(matrix));
        }
    }

    [Fact]
    public void A_text_that_does_not_fit_is_refused()
    {
        _ = Qr.Matrix(new string('a', 213));
        Assert.Throws<ArgumentException>(() => Qr.Matrix(new string('a', 214)));
    }

    [Fact]
    public void The_component_writes_one_inline_svg_without_script_or_style()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var texts = Texts.Load(typeof(Page).Assembly);
        var h = new Html(buffer, texts["en"]);
        new QrCode(Fixtures[2].Text, "steps.label").Write(ref h);
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.StartsWith("<div class=\"qr\"><svg viewbox=\"0 0 57 57\"", html);
        Assert.Contains("role=\"img\"", html);
        Assert.Equal(PathOf().Match(Fixtures[2].Svg).Groups[1].Value, PathOf().Match(html).Groups[1].Value);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
    }
}
