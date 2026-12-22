using System.Buffers;
using System.Text;
using Base.Core;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The formats of the server (1.0 step 7d): numbers, sizes, percentages, dates and relative times in German and English, by the pure functions with a manual clock and by the writers; and the texts that depend on a count or a server code.
/// </summary>
public class FormatTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> All = Texts.Load(typeof(Page).Assembly);
    private static FormatSpec De => All["de"].Format;
    private static FormatSpec En => All["en"].Format;

    private static string Run(Func<Span<char>, int> f)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..f(b)]);
    }

    private static string Num(double v, int d, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Number(b, v, d, s)]); }
    private static string Compact(double v, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Compact(b, v, s)]); }
    private static string Bytes(long v, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Bytes(b, v, s)]); }
    private static string Percent(double v, int d, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Percent(b, v, d, s)]); }

    [Fact]
    public void Numbers_have_the_grouping_and_the_decimal_mark_of_the_language()
    {
        Assert.Equal("1,234,567.50", Num(1234567.5, 2, En));
        Assert.Equal("1.234.567,50", Num(1234567.5, 2, De));
        Assert.Equal("0", Num(0, 0, En));
        Assert.Equal("999", Num(999, 0, En));
        Assert.Equal("1,000", Num(1000, 0, En));
        Assert.Equal("-1.234,5", Num(-1234.5, 1, De));
        Assert.Equal("0.0", Num(-0.04, 1, En));                       // a small negative that rounds to zero has no sign
        Assert.Equal("3", Num(2.5, 0, En));                           // the half goes away from zero
        Assert.Equal("12.346", Num(12.3456, 3, En));
        Assert.Equal("1E+18", Num(1e18, 0, En));                                                  // beyond 1e15 it is written plain
        Assert.Equal("NaN", Num(double.NaN, 0, En));
    }

    [Fact]
    public void Compact_numbers_and_sizes_choose_their_unit_and_their_decimals()
    {
        Assert.Equal("999", Compact(999, En));
        Assert.Equal("1.2K", Compact(1234, En));
        Assert.Equal("12K", Compact(12_345, En));
        Assert.Equal("123K", Compact(123_456, En));
        Assert.Equal("1M", Compact(999_999, En));                     // 1000K is 1M
        Assert.Equal("3.4M", Compact(3_400_000, En));
        Assert.Equal("-1.2K", Compact(-1234, En));
        Assert.Equal("1,2 Tsd.", Compact(1234, De));
        Assert.Equal("2 Mio.", Compact(2_000_000, De));
        Assert.Equal("5 Mrd.", Compact(5e9, De));

        Assert.Equal("999 B", Bytes(999, En));
        Assert.Equal("1.5 MB", Bytes(1_500_000, En));
        Assert.Equal("1,5 MB", Bytes(1_500_000, De));
        Assert.Equal("12 kB", Bytes(12_345, En));
        Assert.Equal("1 MB", Bytes(999_999, En));
        Assert.Equal("2 TB", Bytes(2_000_000_000_000, En));
        Assert.Equal("0 B", Bytes(0, En));
    }

    [Fact]
    public void A_percentage_is_a_fraction_times_a_hundred_in_the_pattern_of_the_language()
    {
        Assert.Equal("12.5%", Percent(0.125, 1, En));
        Assert.Equal("12,5 %", Percent(0.125, 1, De));
        Assert.Equal("100%", Percent(1, 0, En));
        Assert.Equal("-5 %", Percent(-0.05, 0, De));
    }

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Fact]
    public void The_stamp_writer_and_the_page_menu_lines_of_the_phone_bar()
    {
        var now = new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);
        var ctx = new FormatContext(Berlin, now);
        Assert.Equal("<time datetime=\"2026-12-12T16:37:00Z\">heute 17:37</time>", Show("de", (ref Html h) => h.Stamp(new DateTimeOffset(2026, 12, 12, 16, 37, 0, TimeSpan.Zero)), ctx));
        // decision 523: a page's own lines are first in the bar's one "⋮"; HeadMenu takes them, and no lines means no group at all
        var body = new PageBody().HeadMenu(MenuItem.Heading("common.cancel"), MenuItem.Link("common.cancel", "/x", null, current: true));
        Assert.Equal(2, body.HeadMenuItems!.Length);
        Assert.Null(new PageBody().HeadMenu().HeadMenuItems);
        var lines = Show("en", (ref Html h) => Menu.Lines(ref h, body.HeadMenuItems!));
        Assert.StartsWith("<div class=\"menu-label\">", lines);
        Assert.Contains("href=\"/x\"", lines);
        Assert.DoesNotContain("class=\"menu\"", lines);        // lines only: the panel is the bar's own
    }

    [Fact]
    public void One_family_of_dates_a_stamp_near_now_a_stamp_far_off_and_an_axis_date()
    {
        // decision 522: "heute 17:37" and "gestern 17:37" near now, "2. Dez. 2026, 17:37" otherwise; English the same shape; the axis without the weekday
        var now = new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);                      // 21:00 on the 12th in Berlin
        var today = new DateTimeOffset(2026, 12, 12, 16, 37, 0, TimeSpan.Zero);
        var yesterday = new DateTimeOffset(2026, 12, 11, 16, 37, 0, TimeSpan.Zero);
        var older = new DateTimeOffset(2026, 12, 2, 16, 37, 0, TimeSpan.Zero);
        Assert.Equal("heute 17:37", Run(b => Format.Stamp(b, today, now, Berlin, De)));
        Assert.Equal("gestern 17:37", Run(b => Format.Stamp(b, yesterday, now, Berlin, De)));
        Assert.Equal("2. Dez. 2026, 17:37", Run(b => Format.Stamp(b, older, now, Berlin, De)));
        Assert.Equal("today 16:37", Run(b => Format.Stamp(b, today, now, TimeZoneInfo.Utc, En)));
        Assert.Equal("yesterday 16:37", Run(b => Format.Stamp(b, yesterday, now, TimeZoneInfo.Utc, En)));
        Assert.Equal("2 Dec 2026, 16:37", Run(b => Format.Stamp(b, older, now, TimeZoneInfo.Utc, En)));
        Assert.Equal("19. Okt.", Run(b => Format.Axis(b, new DateOnly(2026, 10, 19), De)));
        Assert.Equal("19 Oct", Run(b => Format.Axis(b, new DateOnly(2026, 10, 19), En)));
        Assert.Equal("Mi., 2. Dez.", Run(b => Format.ShortDate(b, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 12), De)));    // the date in a list
    }

    [Fact]
    public void Dates_and_times_are_written_in_the_zone_and_the_pattern_of_the_language()
    {
        var at = new DateTimeOffset(2026, 11, 30, 13, 5, 9, TimeSpan.Zero);
        Assert.Equal("2026-11-30 13:05", Run(b => Format.DateTime(b, at, TimeZoneInfo.Utc, En)));
        Assert.Equal("30.11.2026 14:05", Run(b => Format.DateTime(b, at, Berlin, De)));       // winter time: one hour on
        Assert.Equal("14:05", Run(b => Format.Clock(b, at, Berlin)));
        var summer = new DateTimeOffset(2026, 7, 1, 22, 30, 0, TimeSpan.Zero);
        Assert.Equal("02.07.2026 00:30", Run(b => Format.DateTime(b, summer, Berlin, De)));    // two hours on, and the next day
        Assert.Equal("2026-11-30T13:05:09Z", Run(b => Format.Iso(b, at.ToOffset(TimeSpan.FromHours(5)))));
    }

    [Fact]
    public void Relative_times_follow_the_rules_of_the_0x_helper_with_the_calendar_days_of_the_zone()
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        RelativeTime Rel(TimeSpan by, TimeZoneInfo? zone = null) => Format.Relative(clock.GetUtcNow() + by, clock.GetUtcNow(), zone ?? TimeZoneInfo.Utc);
        Assert.Equal(new(RelativeKind.Now, 0, false), Rel(TimeSpan.FromSeconds(-30)));
        Assert.Equal(new(RelativeKind.Now, 0, false), Rel(TimeSpan.FromSeconds(44)));
        Assert.Equal(new(RelativeKind.Minutes, 1, false), Rel(TimeSpan.FromSeconds(-45)));
        Assert.Equal(new(RelativeKind.Minutes, 5, false), Rel(TimeSpan.FromMinutes(-5)));
        Assert.Equal(new(RelativeKind.Minutes, 10, true), Rel(TimeSpan.FromMinutes(10)));
        Assert.Equal(new(RelativeKind.Hours, 1, false), Rel(TimeSpan.FromMinutes(-59.9)));     // 60 minutes is an hour
        Assert.Equal(new(RelativeKind.Hours, 3, false), Rel(TimeSpan.FromHours(-3)));
        Assert.Equal(new(RelativeKind.Yesterday, 1, false), Rel(TimeSpan.FromHours(-30)));
        Assert.Equal(new(RelativeKind.Tomorrow, 1, true), Rel(TimeSpan.FromHours(30)));
        Assert.Equal(new(RelativeKind.Days, 3, false), Rel(TimeSpan.FromDays(-3)));
        Assert.Equal(new(RelativeKind.Days, 6, true), Rel(TimeSpan.FromDays(6)));
        Assert.Equal(RelativeKind.Date, Rel(TimeSpan.FromDays(-7)).Kind);
        Assert.Equal(RelativeKind.Date, Rel(TimeSpan.FromDays(40)).Kind);

        // the day is the day of the zone: 23:30 UTC the evening before is already "today" in Berlin at 00:10 there
        var night = new ManualTime(new DateTimeOffset(2026, 11, 29, 23, 10, 0, TimeSpan.Zero));        // 00:10 on the 30th in Berlin
        var evening = new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);                       // 21:00 on the 29th in Berlin
        Assert.Equal(0, Format.DayDiff(evening, night.GetUtcNow(), TimeZoneInfo.Utc));
        Assert.Equal(-1, Format.DayDiff(evening, night.GetUtcNow(), Berlin));
    }

    private static string Rate(double v, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Rate(b, v, s)]); }
    private static string Dur(TimeSpan v, FormatSpec s) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Duration(b, v, s)]); }

    [Fact]
    public void Rate_uses_powers_of_1000_and_one_decimal_below_ten()
    {
        Assert.Equal("12\u00a0MB/s", Rate(12_000_000, En));
        Assert.Equal("1.5\u00a0MB/s", Rate(1_500_000, En));
        Assert.Equal("1,5\u00a0MB/s", Rate(1_500_000, De));
        Assert.Equal("999\u00a0B/s", Rate(999, De));
        Assert.Equal("0\u00a0B/s", Rate(0, En));
    }

    [Fact]
    public void Duration_picks_the_largest_whole_unit()
    {
        Assert.Equal("59 s", Dur(TimeSpan.FromSeconds(59), En));
        Assert.Equal("1 min", Dur(TimeSpan.FromSeconds(61), En));
        Assert.Equal("59 min", Dur(TimeSpan.FromMinutes(59), En));
        Assert.Equal("2 h", Dur(new TimeSpan(2, 59, 0), En));
        Assert.Equal("41 d", Dur(TimeSpan.FromDays(41.5), En));
        Assert.Equal("41 Tg.", Dur(TimeSpan.FromDays(41), De));
        Assert.Equal("5 Min.", Dur(TimeSpan.FromMinutes(5), De));
        Assert.Equal("2 Std.", Dur(TimeSpan.FromHours(2), De));
        Assert.Equal("7 Sek.", Dur(TimeSpan.FromSeconds(7), De));
    }

    [Fact]
    public void Duration_of_a_negative_span_is_zero()
    {
        Assert.Equal("0 s", Dur(TimeSpan.FromMinutes(-5), En));
        Assert.Equal("0 Sek.", Dur(TimeSpan.FromDays(-1), De));
    }

    [Fact]
    public void Fmt_strings_equal_the_writers()
    {
        foreach (var lang in new[] { "de", "en" })
        {
            var buffer = new ArrayBufferWriter<byte>();
            var h = new Html(buffer, All[lang]);
            var strings = new[]
            {
                Fmt.Number(ref h, 1234.5, 1), Fmt.Percent(ref h, 0.125, 1), Fmt.Bytes(ref h, 12_345_678), Fmt.Rate(ref h, 12_000_000),
                Fmt.Duration(ref h, TimeSpan.FromHours(5)), Fmt.Compact(ref h, 12_345),
            };
            Assert.Equal(string.Concat(strings), Show(lang, (ref Html w) =>
            {
                w.Num(1234.5, 1); w.Percent(0.125, 1); w.Bytes(12_345_678); w.Rate(12_000_000); w.Duration(TimeSpan.FromHours(5)); w.Compact(12_345);
            }));
        }
    }

    private static string Show(string language, Wr w, FormatContext? ctx = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, All[language], format: ctx);
        w(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_notice_time_is_short_today_yesterday_weekday_date_and_date_with_year_in_both_languages()
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);           // a Monday
        string N(DateTimeOffset at, FormatSpec s, DateTimeOffset? n = null) => Run(b => Format.Notice(b, at, n ?? now, TimeZoneInfo.Utc, s));
        Assert.Equal("Vor 2 Std.", N(now.AddHours(-2).AddMinutes(-10), De));
        Assert.Equal("Vor 5 Min.", N(now.AddMinutes(-5), De));
        Assert.Equal("Gerade eben", N(now.AddSeconds(-10), De));
        Assert.Equal("2 h ago", N(now.AddHours(-2), En));
        Assert.Equal("5 min ago", N(now.AddMinutes(-5), En));
        Assert.Equal("Gestern, 18:30", N(new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero), De));
        Assert.Equal("Yesterday, 18:30", N(new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero), En));
        Assert.Equal("Samstag, 14:05", N(new DateTimeOffset(2026, 12, 19, 14, 5, 0, TimeSpan.Zero), De));
        Assert.Equal("Tuesday, 14:05", N(new DateTimeOffset(2026, 12, 15, 14, 5, 0, TimeSpan.Zero), En));
        Assert.Equal("14. Dez.", N(new DateTimeOffset(2026, 12, 14, 14, 5, 0, TimeSpan.Zero), De));        // the 7th day back is a date
        Assert.Equal("3 Mar", N(new DateTimeOffset(2026, 3, 3, 9, 0, 0, TimeSpan.Zero), En));
        Assert.Equal("5. Dez. 2025", N(new DateTimeOffset(2025, 12, 5, 9, 0, 0, TimeSpan.Zero), De));
        Assert.Equal("5 Dec 2025", N(new DateTimeOffset(2025, 12, 5, 9, 0, 0, TimeSpan.Zero), En));
        // the year changes: on 2 Jan the 30 Dec is a weekday, the 20 Dec of last year a date with its year
        var january = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Mittwoch, 10:00", N(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), De, january));
        Assert.Equal("20. Dez. 2026", N(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), De, january));
        Assert.Equal("1. Jan.", N(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), De, new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void The_notice_tray_puts_the_newest_first_inside_a_day()
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        NoticeEntry E(long id, string title, int daysBack) => new(id, "App", title, "", null, "info", now.AddDays(-daysBack), true);
        var html = Show("en", (ref Html h) => new NoticeTray([], [], [E(1, "N17", 4), E(2, "N18", 3), E(3, "N19", 2)]).Write(ref h), new FormatContext(TimeZoneInfo.Utc, now));
        Assert.True(html.IndexOf("N19", StringComparison.Ordinal) < html.IndexOf("N18", StringComparison.Ordinal));
        Assert.True(html.IndexOf("N18", StringComparison.Ordinal) < html.IndexOf("N17", StringComparison.Ordinal));
    }

    private delegate void Wr(ref Html h);

    [Fact]
    public void The_writers_encode_wrap_a_time_in_a_time_element_and_say_the_distance_in_the_words_of_the_language()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var ctx = new FormatContext(Berlin, now);
        var at = now.AddMinutes(-5);
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\" title=\"30.11.2026 12:55\">vor 5 Minuten</time>", Show("de", (ref Html h) => h.Ago(at), ctx));
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\" title=\"2026-11-30 12:55\">5 minutes ago</time>", Show("en", (ref Html h) => h.Ago(at), ctx));
        Assert.Contains(">1 minute ago<", Show("en", (ref Html h) => h.Ago(now.AddSeconds(-60)), ctx));          // one, not "1 minutes"
        Assert.Contains(">in 2 hours<", Show("en", (ref Html h) => h.Ago(now.AddHours(2)), ctx));
        Assert.Contains(">gerade eben<", Show("de", (ref Html h) => h.Ago(now), ctx));
        Assert.Contains(">Gestern<", Show("de", (ref Html h) => h.Ago(now.AddHours(-30)), ctx));
        Assert.Contains(">2026-10-01<", Show("en", (ref Html h) => h.Ago(now.AddDays(-60)), ctx));              // a week or more: the date
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\" title=\"2026-11-30 12:55\">Today</time>", Show("en", (ref Html h) => h.DayName(at), ctx));
        Assert.Contains(">Yesterday<", Show("en", (ref Html h) => h.DayName(now.AddDays(-1)), ctx));
        Assert.Contains(">Morgen<", Show("de", (ref Html h) => h.DayName(now.AddDays(1)), ctx));
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\">30.11.2026 12:55</time>", Show("de", (ref Html h) => h.At(at), ctx));
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\">12:55</time>", Show("en", (ref Html h) => h.Clock(at), ctx));
        Assert.Equal("<time datetime=\"2026-11-30T11:55:00Z\">30.11.2026</time>", Show("de", (ref Html h) => h.On(at), ctx));

        Assert.Equal("1.234,5", Show("de", (ref Html h) => h.Num(1234.5, 1)));
        Assert.Equal("1.2K", Show("en", (ref Html h) => h.Compact(1234)));
        Assert.Equal("1,5&nbsp;MB".Replace("&nbsp;", " "), Show("de", (ref Html h) => h.Bytes(1_500_000)));
        Assert.Equal("12.5%", Show("en", (ref Html h) => h.Percent(0.125, 1)));
        // a set without the fmt texts reads as English
        var bare = new ArrayBufferWriter<byte>();
        var plain = new Html(bare, TextSet.Empty);
        plain.Num(1234.5, 1);
        Assert.Equal("1,234.5", Encoding.UTF8.GetString(bare.WrittenSpan));
    }

    [Fact]
    public void A_text_for_a_count_takes_one_or_other_and_a_text_for_a_server_code_is_asked_for_by_try()
    {
        var texts = HtmlWriterTests.Texts(("n.items.one", "{n} item"), ("n.items.other", "{n} items"), ("err.too_many", "Too many."), ("only.one", "{n} thing"));
        Assert.Equal("1 item", HtmlWriterTests.Render((ref Html h) => h.Plural("n.items", 1), texts));
        Assert.Equal("0 items", HtmlWriterTests.Render((ref Html h) => h.Plural("n.items", 0), texts));
        Assert.Equal("2 items", HtmlWriterTests.Render((ref Html h) => h.Plural("n.items", 2), texts));
        Assert.Equal("12 items", HtmlWriterTests.Render((ref Html h) => h.Plural("n.items", 12), texts));
        Assert.Throws<KeyNotFoundException>(() => HtmlWriterTests.Render((ref Html h) => h.Plural("only", 2), texts));       // a missing text is a mistake of the code
        Assert.Equal(Encoding.UTF8.GetBytes("{n} item"), texts.GetPlural("n.items", 1));

        Assert.True(texts.TryGet("err.too_many", out var found));
        Assert.Equal("Too many."u8.ToArray(), found);
        Assert.False(texts.TryGet("err.nothing_like_it", out var none));
        Assert.Null(none);
        Assert.Equal("Too many.", HtmlWriterTests.Render((ref Html h) => { if (!h.TryT("err.too_many")) h.Text("fallback"); }, texts));
        Assert.Equal("fallback", HtmlWriterTests.Render((ref Html h) => { if (!h.TryT("err.unknown")) h.Text("fallback"); }, texts));
    }

    [Fact]
    public void Every_fmt_text_of_the_base_exists_in_both_languages_and_the_count_texts_come_in_pairs()
    {
        foreach (var set in All.Values)
        {
            var keys = set.Keys.Where(k => k.StartsWith("fmt.", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(keys);
            foreach (var one in keys.Where(k => k.EndsWith(".one", StringComparison.Ordinal))) Assert.Contains(one[..^4] + ".other", keys);
            foreach (var other in keys.Where(k => k.EndsWith(".other", StringComparison.Ordinal))) Assert.Contains(other[..^6] + ".one", keys);
        }
    }
}
