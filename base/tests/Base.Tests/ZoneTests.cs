using System.Net;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// 1.0.0 release candidate, item 1: a person's time zone. The choice (their own, "as this device", the installation's), the formats in that zone at the edges of daylight saving time and of the day, the one small script's post and the guards around it, and the AI's day.
/// </summary>
public class ZoneTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static string Run(Func<Span<char>, int> f)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..f(b)]);
    }

    private static readonly FormatSpec En = new();

    private delegate void Wr(ref Html h);

    private static string Show(TextSet texts, Wr w, FormatContext ctx)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, texts, format: ctx);
        w(ref h);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ---- the choice ----

    [Fact]
    public void A_zone_is_the_persons_choice_else_the_one_their_device_told_else_the_installations_and_a_wrong_name_never_reaches_the_system()
    {
        var zones = new Zones();
        Assert.Equal(TimeZoneInfo.Utc, zones.Default);                                              // nothing set: UTC
        zones.Apply("\"Europe/Berlin\"");
        Assert.Equal("Europe/Berlin", zones.Default.Id);
        Assert.Equal("Europe/Berlin", zones.Of(null, null).Id);                                     // the installation's, for "as this device" before the device has told
        Assert.Equal("Europe/Berlin", zones.Of(Zones.Device, "").Id);
        Assert.Equal("Asia/Tokyo", zones.Of(Zones.Device, "Asia/Tokyo").Id);                        // as this device, once the script has told
        Assert.Equal("America/New_York", zones.Of("America/New_York", "Asia/Tokyo").Id);            // their own choice wins over the device
        Assert.Equal("Europe/Berlin", zones.Of("Not/AZone", "Not/AZone").Id);                       // stored rubbish falls back, nothing throws
        zones.Apply(null);
        Assert.Equal(TimeZoneInfo.Utc, zones.Default);                                              // taking the setting away is UTC again
        zones.Apply("\"Nowhere/Land\"");
        Assert.Equal(TimeZoneInfo.Utc, zones.Default);
        zones.Apply("{not json");
        Assert.Equal(TimeZoneInfo.Utc, zones.Default);

        // the shape is checked before the system is asked: no path, no dots, no empty parts
        foreach (var bad in new[] { "", "../etc/passwd", "Europe/../Berlin", "/etc/localtime", "Europe//Berlin", "Europe/", "a/b/c/d", "Europe/Berlin\n", new string('a', 41), "posix/../x", "Europe Berlin" })
            Assert.False(Zones.IsKnown(bad), bad);
        Assert.True(Zones.IsKnown("Europe/Berlin"));
        Assert.True(Zones.IsKnown("UTC"));
        Assert.True(Zones.IsKnown("America/Argentina/Buenos_Aires"));                                // three parts
        Assert.True(Zones.IsKnown("Etc/GMT+3"));
        foreach (var offered in Zones.Offered) Assert.True(Zones.IsKnown(offered), offered);          // the whole short list is known to this system
    }

    // ---- the formats at the edges ----

    [Fact]
    public void Times_follow_daylight_saving_time_the_day_that_the_clocks_change_in_both_directions()
    {
        // Europe/Berlin: the clocks go forward on 2027-03-28 at 01:00 UTC (02:00 becomes 03:00) and back on 2026-10-25 at 01:00 UTC (03:00 becomes 02:00)
        var before = new DateTimeOffset(2027, 3, 28, 0, 59, 0, TimeSpan.Zero);
        var after = new DateTimeOffset(2027, 3, 28, 1, 0, 0, TimeSpan.Zero);
        Assert.Equal("2027-03-28 01:59", Run(b => Format.DateTime(b, before, Berlin, En)));
        Assert.Equal("2027-03-28 03:00", Run(b => Format.DateTime(b, after, Berlin, En)));          // 02:xx does not exist that night
        var first = new DateTimeOffset(2026, 10, 24, 23, 30, 0, TimeSpan.Zero);                    // 01:30 summer time
        var second = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);                    // 02:30, the first time through
        var third = new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero);                     // 02:30 again, in winter time
        Assert.Equal("2026-10-25 01:30", Run(b => Format.DateTime(b, first, Berlin, En)));
        Assert.Equal("2026-10-25 02:30", Run(b => Format.DateTime(b, second, Berlin, En)));
        Assert.Equal("2026-10-25 02:30", Run(b => Format.DateTime(b, third, Berlin, En)));          // the same wall clock twice: the machine-readable form tells them apart
        Assert.Equal("2026-10-25T00:30:00Z", Run(b => Format.Iso(b, second)));
        Assert.Equal("2026-10-25T01:30:00Z", Run(b => Format.Iso(b, third)));

        // the 25th has 25 hours; the calendar day is still one day: 22:30 on the 25th (21:30 UTC, winter time) against 22:30 and 00:30 on the evening and the night before
        var clock = new ManualTime(new DateTimeOffset(2026, 10, 25, 21, 30, 0, TimeSpan.Zero));
        Assert.Equal(-1, Format.DayDiff(new DateTimeOffset(2026, 10, 24, 20, 30, 0, TimeSpan.Zero), clock.GetUtcNow(), Berlin));     // 22:30 on the 24th
        Assert.Equal(0, Format.DayDiff(new DateTimeOffset(2026, 10, 24, 22, 30, 0, TimeSpan.Zero), clock.GetUtcNow(), Berlin));      // 00:30 on the 25th: today
        // and a 23 hour day: 2027-03-28 has 23 hours, 20:00 on the 27th and 20:00 on the 28th are one day apart
        var spring = new ManualTime(new DateTimeOffset(2027, 3, 28, 18, 0, 0, TimeSpan.Zero));      // 20:00 on the 28th in Berlin (summer time)
        Assert.Equal(-1, Format.DayDiff(new DateTimeOffset(2027, 3, 27, 19, 0, 0, TimeSpan.Zero), spring.GetUtcNow(), Berlin));      // 20:00 on the 27th
    }

    [Fact]
    public void Today_and_yesterday_are_the_days_of_the_persons_zone_not_the_days_of_UTC()
    {
        // 2026-11-30 23:30 UTC is already 00:30 on 1 December in Berlin and still the evening of the 30th in New York
        var clock = new ManualTime(new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero));
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var atNoon = new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.Zero);                      // 12:00 on the 30th in Berlin, 06:00 on the 30th in New York
        string Say(TimeZoneInfo zone, DateTimeOffset at) => Show(All.En, (ref Html h) => h.DayName(at), new FormatContext(zone, clock.GetUtcNow()));

        Assert.Contains(">Today<", Say(TimeZoneInfo.Utc, atNoon));
        Assert.Contains(">Yesterday<", Say(Berlin, atNoon));                                         // it is the next day there
        Assert.Contains(">Today<", Say(newYork, atNoon));
        // relative time reads days by the zone as well: 30 hours back is the day before in every zone, 10 hours back crosses midnight only in Berlin
        var tenHours = clock.GetUtcNow().AddHours(-10);                                              // 13:30 UTC on the 30th: 14:30 in Berlin on the 30th
        Assert.Equal(RelativeKind.Hours, Format.Relative(tenHours, clock.GetUtcNow(), Berlin).Kind);  // under a day: hours, whatever the zone
        // the date, the clock and the title of a <time> are the zone's; datetime stays UTC
        var html = Show(All.En, (ref Html h) => h.At(atNoon), new FormatContext(Berlin, clock.GetUtcNow()));
        Assert.Equal("<time datetime=\"2026-11-30T11:00:00Z\">2026-11-30 12:00</time>", html);
        Assert.Equal("<time datetime=\"2026-11-30T11:00:00Z\">2026-11-30 06:00</time>", Show(All.En, (ref Html h) => h.At(atNoon), new FormatContext(newYork, clock.GetUtcNow())));
        // a moment in a text and a moment in a row use the zone and the language
        Assert.Equal("30.11.2026 12:00", Show(All.De, (ref Html h) => h.Text(h.When(atNoon)), new FormatContext(Berlin, clock.GetUtcNow())));
        Assert.Equal("<time datetime=\"2026-11-30T11:00:00Z\">30.11.2026 12:00</time>", Show(All.De, (ref Html h) => h.Moment(atNoon), new FormatContext(Berlin, clock.GetUtcNow())));
    }

    private static class All
    {
        private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly);
        public static TextSet En => Sets["en"];
        public static TextSet De => Sets["de"];
    }

    [Fact]
    public void The_day_of_the_AI_limit_is_the_day_of_the_zone()
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateOnly(2026, 11, 30), HubAi.DayIn(clock, TimeZoneInfo.Utc));
        Assert.Equal(new DateOnly(2026, 12, 1), HubAi.DayIn(clock, Berlin));
        Assert.Equal(new DateOnly(2026, 11, 30), HubAi.DayIn(clock, TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles")));
    }

    // ---- the pages ----

    private static async Task<(StartAppKit Kit, TestPerson Member)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member", "en"));
    }

    private static Task<HttpResponseMessage> Post(StartAppKit kit, string url, TestPerson who, params (string Name, string Value)[] fields) =>
        kit.Client.SendAsync(kit.Post(url, who, who.FormToken, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))));

    private static async Task<string> Page(StartAppKit kit, string url, TestPerson who) => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, who.Token)));

    private static readonly (string, string)[] Appearance = [("scheme", "auto"), ("lang", "en"), ("accent", ""), ("accent_custom", "#888888"), ("accent_custom_was", "#888888")];

    private static async Task<Guid> SeedItemAsync(TestDb db, TestPerson who, DateTimeOffset created)
    {
        var id = Guid.NewGuid();
        await db.ExecAsync("insert into sk_items (id, user_id, title, done, created_at) values ($1, $2, 'Zone item', false, $3)", id, who.Id, created);
        return id;
    }

    [Fact]
    public async Task A_page_shows_its_times_in_the_zone_the_person_chose_and_the_card_offers_the_short_list_and_as_this_device()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member) = await StartAsync(db);
        await using var _ = kit;
        var item = await SeedItemAsync(db, member, new DateTimeOffset(2026, 11, 30, 13, 5, 0, TimeSpan.Zero));
        var url = $"/items/{item}";

        // nothing chosen, nothing told, no installation zone: UTC
        Assert.Contains("<time datetime=\"2026-11-30T13:05:00Z\">30 Nov 2026, 13:05</time>", await Page(kit, url, member));

        // the appearance card shows "as this device" chosen and the zones of the list, in words a person reads
        var card = await Page(kit, "/settings/appearance", member);
        Assert.Matches("<option value=\"device\" selected>As this device</option>", card);
        Assert.Contains("<option value=\"America/Sao_Paulo\">America/Sao Paulo</option>", card);
        Assert.Equal(Zones.Offered.Count + 1, Regex.Matches(Regex.Match(card, "<select class=\"select\" id=\"f-zone\".*?</select>", RegexOptions.Singleline).Value, "<option ").Count);

        // choose Tokyo: the time is nine hours on, in the first byte of the answer after the save; "as this device" is no stored row
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Asia/Tokyo")])).StatusCode);
        Assert.Contains("<time datetime=\"2026-11-30T13:05:00Z\">30 Nov 2026, 22:05</time>", await Page(kit, url, member));
        Assert.Contains("<option value=\"Asia/Tokyo\" selected>", await Page(kit, "/settings/appearance", member));
        Assert.Equal(["\"Asia/Tokyo\""], await ValuesAsync(db, member, "zone"));
        await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "device")]);
        Assert.Empty(await ValuesAsync(db, member, "zone"));
        Assert.Contains(">30 Nov 2026, 13:05</time>", await Page(kit, url, member));

        // a name that is not on the list is refused, like any value a form was forged with; an old card without the field leaves the zone alone
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Mars/Olympus")])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Europe/Paris")])).StatusCode);     // a real zone, but not one of the list
        await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Europe/Berlin")]);
        await Post(kit, "/settings/appearance", member, Appearance);
        Assert.Equal(["\"Europe/Berlin\""], await ValuesAsync(db, member, "zone"));
    }

    private static async Task<List<string>> ValuesAsync(TestDb db, TestPerson who, string key) =>
        await db.Data.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), TestContext.Current.CancellationToken, who.Id, key);

    [Fact]
    public async Task As_this_device_without_script_is_the_installations_zone_and_with_the_script_the_zone_the_device_told_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member) = await StartAsync(db);
        await using var _ = kit;
        var admin = await kit.AddPersonAsync("Test Admin", "admin", "en");
        var item = await SeedItemAsync(db, member, new DateTimeOffset(2026, 11, 30, 13, 5, 0, TimeSpan.Zero));
        var url = $"/items/{item}";

        // the administrator sets the installation's zone (and it takes effect at once, as the trusted proxies do); a wrong name stands at its field
        var bad = await Post(kit, "/settings/installation", admin, ("proxies", ""), ("zone", "Nowhere/Land"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("This is not a time zone of this system", await StartAppKit.Html(bad));
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(kit, "/settings/installation", admin, ("proxies", ""), ("zone", "Europe/Berlin"))).StatusCode);
        Assert.Contains("name=\"zone\"", await Page(kit, "/settings/installation", admin));
        Assert.Contains(">30 Nov 2026, 14:05</time>", await Page(kit, url, member));                  // no script has told anything: the installation's zone

        // the page of a person on "as this device" carries the small script's element with the address and the token; the person who chose a zone does not
        var withDevice = await Page(kit, url, member);
        Assert.Contains($"<b-zone hidden data-known=\"\" data-action=\"/preferences\" data-field=\"zone_device\" data-token-name=\"_token\" data-token=\"{member.FormToken}\"></b-zone>", withDevice);
        Assert.Contains("Zone.js", withDevice);

        // the script's post: the form token is needed like any post; a name the system does not know is refused; a good one is kept and shows at the next page, and the element then knows it
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/preferences", member, null, [new("zone_device", "Asia/Tokyo"), new("next", "/")]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(kit, "/preferences", member, ("zone_device", "../etc/passwd"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(kit, "/preferences", member, ("zone_device", "Nowhere/Land"))).StatusCode);
        Assert.Empty(await ValuesAsync(db, member, "zone_device"));
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(kit, "/preferences", member, ("zone_device", "Asia/Tokyo"), ("next", "/"))).StatusCode);
        var told = await Page(kit, url, member);
        Assert.Contains(">30 Nov 2026, 22:05</time>", told);
        Assert.Contains("<b-zone hidden data-known=\"Asia/Tokyo\" data-action=", told);

        // a person who chose a zone of their own sees that zone, and the page carries no element at all (nothing to tell)
        await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "America/New_York")]);
        var chosen = await Page(kit, url, member);
        Assert.Contains(">30 Nov 2026, 08:05</time>", chosen);
        Assert.DoesNotContain("<b-zone", chosen);
        Assert.DoesNotContain("Zone.js", chosen);

        // the person's zone does not leak to another person
        var other = await kit.AddPersonAsync("Test Other", "member", "en");
        var otherItem = await SeedItemAsync(db, other, new DateTimeOffset(2026, 11, 30, 13, 5, 0, TimeSpan.Zero));
        Assert.Contains(">30 Nov 2026, 14:05</time>", await Page(kit, $"/items/{otherItem}", other));
    }

    [Fact]
    public async Task The_zone_comes_with_the_caller_statement_so_a_page_asks_for_it_with_no_trip_of_its_own()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member) = await StartAsync(db);
        await using var _ = kit;
        var item = await SeedItemAsync(db, member, new DateTimeOffset(2026, 11, 30, 13, 5, 0, TimeSpan.Zero));
        var before = StartAppKit.Numbers(await kit.Client.SendAsync(kit.Get($"/items/{item}", member.Token)));
        await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Asia/Tokyo")]);
        await Post(kit, "/preferences", member, ("zone_device", "Asia/Tokyo"));
        // the same page with both zone settings stored costs the same trips and statements
        Assert.Equal(before, StartAppKit.Numbers(await kit.Client.SendAsync(kit.Get($"/items/{item}", member.Token))));
    }

    [Fact]
    public async Task The_AI_day_of_a_job_of_the_app_is_counted_in_the_zone_of_the_persons_settings()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member) = await StartAsync(db);
        await using var _ = kit;
        var ai = kit.App.Services.GetRequiredService<HubAi>();
        var clock = kit.App.Services.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();
        Assert.Equal(DateOnly.FromDateTime(now.UtcDateTime), await ai.DayAsync(member.Id, TestContext.Current.CancellationToken));
        await Post(kit, "/settings/appearance", member, [.. Appearance, ("zone", "Pacific/Auckland")]);
        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland")).DateTime), await ai.DayAsync(member.Id, TestContext.Current.CancellationToken));
    }
}
