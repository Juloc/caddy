using Base.Ui;
using Caddy.Live;
using Caddy.Proxy;
using Caddy.Statistics;

namespace Caddy.Tests;

/// <summary>The rows of the two feeds as pure code: a line of the access log and a revision, in the words of a language.</summary>
public class LiveRowsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 5, 7, TimeSpan.Zero);

    private static LiveLine Line(int status, string? country = null, bool own = false) => new(1, At, "198.51.100.7", "GET", "app.example.com", "/p/1", status, 42, own, country);

    [Theory]
    [InlineData(200, FeedTone.Ok)] [InlineData(204, FeedTone.Ok)] [InlineData(301, FeedTone.Muted)] [InlineData(304, FeedTone.Muted)] [InlineData(399, FeedTone.Muted)]
    [InlineData(400, FeedTone.Warn)] [InlineData(404, FeedTone.Warn)] [InlineData(499, FeedTone.Warn)] [InlineData(500, FeedTone.Danger)] [InlineData(503, FeedTone.Danger)]
    public void The_colour_of_a_row_is_its_status_class(int status, FeedTone tone) => Assert.Equal(tone, LogFeed.Item(Line(status)).Tone);

    [Fact]
    public void A_row_of_the_log_says_what_was_asked_who_asked_and_how_long_it_took()
    {
        var row = LogFeed.Item(Line(404, "DE"));
        Assert.Equal(Words.Data("GET app.example.com/p/1"), row.Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 5, 7, TimeSpan.Zero), row.At);                         // the moment: base writes it in the viewer's zone (decision 598)
        Assert.Equal("404 · 198.51.100.7 \U0001F1E9\U0001F1EA DE · 42 ms", row.Meta);
        Assert.Equal("200 · 198.51.100.7 · 42 ms", LogFeed.Item(Line(200)).Meta);                              // no country, no flag
    }

    [Theory]
    [InlineData("DE", "\U0001F1E9\U0001F1EA")] [InlineData("ZZ", "\U0001F1FF\U0001F1FF")] [InlineData("de", "de")] [InlineData("D", "D")] [InlineData("DEU", "DEU")] [InlineData("1A", "1A")]
    public void A_flag_is_two_capital_letters_as_regional_indicators_and_anything_else_is_itself(string code, string shown) => Assert.Equal(shown, LogFeed.Flag(code));

    /// <summary>The written text of a <c>Words.Data</c> (the type has no reader: only its page writer).</summary>
    internal static string Text(Words? w) => (string)typeof(Words).GetField("_text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;

    private static Revision Revision(string reason = "", string state = "applied", string kind = "apply", params Change[] changes) =>
        new(Guid.CreateVersion7(), At, null, "Test Admin", reason, kind, null, state, null, null, "d", At, changes);

    [Fact]
    public void The_title_of_a_revision_is_its_reason_then_the_one_host_it_changed_then_how_many_changes_then_its_kind()
    {
        var en = Sets["en"];
        var one = new Change("route.added", "wiki.example.com", [], null, null, "host:80");
        var other = new Change("route.added", "blog.example.com", [], null, null, "host:81");
        Assert.Equal(Words.Data("Moved the wiki"), RevisionFeed.Item(en, Revision("Moved the wiki", changes: one)).Title);
        Assert.Equal(Words.Data("wiki.example.com"), RevisionFeed.Item(en, Revision(changes: one)).Title);
        Assert.Equal(Words.Data("2 changes"), RevisionFeed.Item(en, Revision(changes: [one, other])).Title);
        Assert.Equal(Words.Data("Back to an earlier state"), RevisionFeed.Item(en, Revision(kind: "back_to")).Title);
        Assert.Equal(Words.Data("2 Änderungen"), RevisionFeed.Item(Sets["de"], Revision(changes: [one, other])).Title);
    }

    [Theory]
    [InlineData("applied", FeedTone.Ok)] [InlineData("rolled_back", FeedTone.Warn)] [InlineData("applying", FeedTone.Info)] [InlineData("failed", FeedTone.Danger)] [InlineData("rejected", FeedTone.Danger)] [InlineData("unknown", FeedTone.Danger)]
    public void The_colour_of_a_revision_is_how_it_ended_and_its_second_line_says_who_and_how(string state, FeedTone tone)
    {
        var row = RevisionFeed.Item(Sets["en"], Revision(state: state));
        Assert.Equal(tone, row.Tone);
        Assert.StartsWith("Test Admin · ", Text(row.Sub));
        Assert.Equal("01.12.2026 09:05", RevisionFeed.Time(Sets["de"], At));
    }
}
