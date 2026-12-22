using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Notifications;
using Base.Web.Push;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// Quiet hours (decision 783, SHELL-05): the pure rule of the window (midnight, weekday, time zone, the urgent kinds), the notices that wait and are shown in the bell at once, ONE summary at the window's end that is never sent twice, and the form of the settings
/// (24-hour fields, toggle chips, every wrong field at once, works without script). The push goes to a fake push service in memory: no network.
/// </summary>
public class QuietHoursTests
{
    // ---- the rule (pure) ----

    private static QuietSettings Hours(string from, string to, params int[] days)
    {
        Assert.True(QuietHours.TryParseClock(from, out var f));
        Assert.True(QuietHours.TryParseClock(to, out var t));
        return new QuietSettings(true, f, t, days.Length == 0 ? QuietSettings.AllDays : days.Aggregate(0, (m, d) => m | QuietSettings.Bit(d)));
    }

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso + "Z", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Fact]
    public void A_window_over_midnight_holds_the_evening_and_the_morning_and_ends_at_its_end()
    {
        var night = Hours("22:00", "07:00");
        Assert.Equal(Utc("2026-12-17T07:00:00"), QuietHours.WindowEnd(night, Utc("2026-12-16T23:00:00"), TimeZoneInfo.Utc));        // the evening: the end is tomorrow morning
        Assert.Equal(Utc("2026-12-17T07:00:00"), QuietHours.WindowEnd(night, Utc("2026-12-17T03:30:00"), TimeZoneInfo.Utc));        // after midnight: the same window
        Assert.Equal(Utc("2026-12-16T07:00:00"), QuietHours.WindowEnd(night, Utc("2026-12-16T00:00:00"), TimeZoneInfo.Utc));        // exactly midnight
        Assert.Null(QuietHours.WindowEnd(night, Utc("2026-12-17T07:00:00"), TimeZoneInfo.Utc));                                     // the end itself is outside
        Assert.Null(QuietHours.WindowEnd(night, Utc("2026-12-16T12:00:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(night, Utc("2026-12-16T21:59:59"), TimeZoneInfo.Utc));                                     // one second before the start is outside
        Assert.NotNull(QuietHours.WindowEnd(night, Utc("2026-12-16T22:00:00"), TimeZoneInfo.Utc));                                  // the start itself is inside
    }

    [Fact]
    public void A_window_inside_one_day_holds_only_that_stretch()
    {
        var lunch = Hours("12:00", "13:30");
        Assert.Equal(Utc("2026-12-16T13:30:00"), QuietHours.WindowEnd(lunch, Utc("2026-12-16T12:45:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(lunch, Utc("2026-12-16T11:59:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(lunch, Utc("2026-12-16T13:30:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(lunch, Utc("2026-12-17T00:30:00"), TimeZoneInfo.Utc));                                     // never into the next day
    }

    [Fact]
    public void The_weekday_is_the_day_the_window_starts_on()
    {
        var fridays = Hours("22:00", "07:00", 5);                                                                                   // 2026-12-18 is a Friday
        Assert.Equal(DayOfWeek.Friday, new DateTime(2026, 12, 18).DayOfWeek);
        Assert.Equal(Utc("2026-12-19T07:00:00"), QuietHours.WindowEnd(fridays, Utc("2026-12-18T23:00:00"), TimeZoneInfo.Utc));      // Friday evening
        Assert.Equal(Utc("2026-12-19T07:00:00"), QuietHours.WindowEnd(fridays, Utc("2026-12-19T03:00:00"), TimeZoneInfo.Utc));      // Saturday morning belongs to the Friday window
        Assert.Null(QuietHours.WindowEnd(fridays, Utc("2026-12-19T23:00:00"), TimeZoneInfo.Utc));                                   // Saturday evening: not a chosen day
        Assert.Null(QuietHours.WindowEnd(fridays, Utc("2026-12-18T03:00:00"), TimeZoneInfo.Utc));                                   // Friday morning: the window of Thursday, not chosen
        var sundays = Hours("22:00", "07:00", 7);                                                                                   // Sunday evening into Monday morning
        Assert.Equal(Utc("2026-12-21T07:00:00"), QuietHours.WindowEnd(sundays, Utc("2026-12-21T01:00:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(sundays, Utc("2026-12-22T01:00:00"), TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_window_counts_in_the_time_zone_of_the_person_and_off_or_empty_hours_hold_nothing()
    {
        var night = Hours("22:00", "07:00");
        // 21:30 UTC in December is 22:30 in Berlin: inside, and the end (07:00 Berlin) is 06:00 UTC
        Assert.Equal(Utc("2026-12-17T06:00:00"), QuietHours.WindowEnd(night, Utc("2026-12-16T21:30:00"), Berlin));
        Assert.Null(QuietHours.WindowEnd(night, Utc("2026-12-16T21:30:00"), TimeZoneInfo.Utc));
        // the summer clock: 20:30 UTC is 22:30 Berlin, the end 07:00 is 05:00 UTC
        Assert.Equal(Utc("2026-07-16T05:00:00"), QuietHours.WindowEnd(night, Utc("2026-07-15T20:30:00"), Berlin));
        Assert.Null(QuietHours.WindowEnd(night with { On = false }, Utc("2026-12-16T23:00:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(night with { Days = 0 }, Utc("2026-12-16T23:00:00"), TimeZoneInfo.Utc));
        Assert.Null(QuietHours.WindowEnd(night with { To = night.From }, Utc("2026-12-16T23:00:00"), TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData("ai.approval", true)]
    [InlineData("ai.approval.asked", true)]
    [InlineData("security", true)]
    [InlineData("security.new-device", true)]
    [InlineData("signin.code", true)]
    [InlineData("item.done", false)]
    [InlineData("security-x", false)]
    [InlineData("ai.approvals", false)]
    [InlineData("ai", false)]
    public void Urgent_kinds_are_one_list_the_approvals_of_the_AI_security_and_sign_in(string kind, bool urgent)
    {
        Assert.Equal(urgent, QuietHours.Urgent(kind));
        var inside = QuietHours.HoldUntil(Hours("22:00", "07:00"), kind, Utc("2026-12-16T23:00:00"), TimeZoneInfo.Utc);
        Assert.Equal(!urgent, inside is not null);
    }

    [Theory]
    [InlineData("22:00", true)]
    [InlineData("00:00", true)]
    [InlineData("23:59", true)]
    [InlineData("24:00", false)]
    [InlineData("7:00", false)]
    [InlineData("07:60", false)]
    [InlineData("07.00", false)]
    [InlineData("", false)]
    [InlineData("10:00 PM", false)]
    public void A_time_is_hh_mm_in_24_hours(string text, bool ok) => Assert.Equal(ok, QuietHours.TryParseClock(text, out _));

    // ---- the notices that wait and the one summary ----

    private const string Site = "https://app.example.test";

    private sealed class FakePush : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required FakePush Fake;
        public required TestPerson Ann, Bob;
        public Notifier Notifier => Kit.App.Services.GetRequiredService<Notifier>();
        public QuietSummary Summary => Kit.App.Services.GetRequiredService<QuietSummary>();
        public Base.Core.ManualTime Clock => Kit.Accounts.Clock;

        public static async Task<Rig> CreateAsync()
        {
            var db = await TestDb.CreateAsync();
            await db.ExecAsync("insert into instance_settings (key, value) values ('site.address', $1::text::jsonb)", JsonSerializer.Serialize(Site));
            var fake = new FakePush();
            // the night of the tests begins before the app starts (the summary worker reads the clock once at the start, see StartAppKit)
            var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton(new PushHttp(new HttpClient(fake))), now: Utc("2026-12-16T12:00:00"));
            var rig = new Rig { Db = db, Kit = kit, Fake = fake, Ann = await kit.AddPersonAsync("Test Ann", "member", "en"), Bob = await kit.AddPersonAsync("Test Bob", "member", "de") };
            await rig.SubscribeAsync(rig.Ann);
            await rig.SubscribeAsync(rig.Bob);
            return rig;
        }

        private async Task SubscribeAsync(TestPerson who)
        {
            using var k = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var p = k.ExportParameters(true);
            static byte[] Pad(byte[] b) => b.Length == 32 ? b : [.. new byte[32 - b.Length], .. b];
            var store = Kit.App.Services.GetRequiredService<PushStore>();
            await store.SubscribeAsync(who.Id, "https://push.example.test/v2/" + Guid.NewGuid().ToString("N"), [4, .. Pad(p.Q.X!), .. Pad(p.Q.Y!)], RandomNumberGenerator.GetBytes(16), "Phone", TestContext.Current.CancellationToken);
        }

        /// <summary>Moves the clock of the app to this moment (UTC).</summary>
        public void At(string iso) => Clock.Advance(Utc(iso) - Clock.GetUtcNow());

        public Task ZoneAsync(TestPerson who, string zone = "UTC") =>
            Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'zone', $2::jsonb) on conflict (user_id, key) do update set value = excluded.value", who.Id, "\"" + zone + "\"");

        public async Task QuietAsync(TestPerson who, string from = "22:00", string to = "07:00", string days = "[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\"]", string? zone = "UTC")
        {
            if (zone is not null) await ZoneAsync(who, zone);
            await Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'quiet_on', 'true'::jsonb), ($1, 'quiet_from', $2::jsonb), ($1, 'quiet_to', $3::jsonb), ($1, 'quiet_days', $4::jsonb)",
                who.Id, "\"" + from + "\"", "\"" + to + "\"", days);
        }

        public Task TellAsync(TestPerson who, string kind, string title = "Something happened") =>
            Notifier.SendAsync(who.Id, new NotificationDraft(kind, title, "", "/"), TestContext.Current.CancellationToken);

        public Task IdleAsync() => Kit.App.Services.GetRequiredService<PushDispatcher>().IdleAsync(TimeSpan.FromSeconds(10));

        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    private static Task<long> Held(Rig r, TestPerson who) => r.Db.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and held_until is not null", who.Id);

    [Fact]
    public async Task Inside_the_window_a_notice_is_in_the_bell_at_once_but_its_push_waits_while_an_urgent_one_and_other_people_are_told_at_once()
    {
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);

        await r.TellAsync(r.Ann, "item.done", "Waits");
        await r.IdleAsync();
        Assert.Equal(0, r.Fake.Calls);                                                                                              // no push
        Assert.Equal(1, await r.Db.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and title = 'Waits'", r.Ann.Id));   // but it is in the bell
        Assert.Equal(Utc("2026-12-17T07:00:00").UtcDateTime, await r.Db.ScalarAsync<DateTime>("select held_until from notifications where user_id = $1", r.Ann.Id));

        await r.TellAsync(r.Ann, "security.new-device", "Urgent");                                                                  // urgent passes
        await r.IdleAsync();
        Assert.Equal(1, r.Fake.Calls);
        Assert.Equal(1, await Held(r, r.Ann));                                                                                      // the urgent one does not wait

        await r.TellAsync(r.Bob, "item.done", "Bob has no quiet hours");                                                            // another person is not held
        await r.IdleAsync();
        Assert.Equal(2, r.Fake.Calls);
        Assert.Equal(0, await Held(r, r.Bob));

        r.At("2026-12-17T12:00:00");                                                                                                // outside the window nothing waits
        await r.TellAsync(r.Ann, "item.done", "Daytime");
        await r.IdleAsync();
        Assert.Equal(3, r.Fake.Calls);
        _ = ct;
    }

    [Fact]
    public async Task One_summary_is_told_at_the_window_end_it_counts_what_is_unread_and_is_never_sent_twice()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);
        await r.QuietAsync(r.Bob, "23:00", "06:00");
        await r.TellAsync(r.Ann, "item.done", "One");
        await r.TellAsync(r.Ann, "item.done", "Two");
        await r.TellAsync(r.Ann, "item.done", "Three");
        await r.TellAsync(r.Bob, "item.done", "Read before the end");
        await r.Db.ExecAsync("update notifications set read_at = now() where title = 'Read before the end'");
        await r.IdleAsync();
        Assert.Equal(0, r.Fake.Calls);

        r.At("2026-12-17T05:59:00");                                                                                                // before the end of Bob's window
        Assert.Empty(await r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));

        r.At("2026-12-17T06:00:00");                                                                                                // Bob's window ends: he has nothing unread, so no summary
        Assert.Empty(await r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await Held(r, r.Bob));                                                                                      // but his rows are released

        r.At("2026-12-17T07:00:00");                                                                                                // Ann's window ends
        var told = await Task.WhenAll(r.Summary.RunOnceAsync(TestContext.Current.CancellationToken), r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));   // two at once: still one
        Assert.Equal([new QuietSummarySent(r.Ann.Id, 3)], told.SelectMany(x => x));
        await r.IdleAsync();
        Assert.Equal(1, r.Fake.Calls);                                                                                              // ONE push for three notices
        Assert.Empty(await r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));                                         // and never again
        await r.IdleAsync();
        Assert.Equal(1, r.Fake.Calls);
        Assert.Equal(0, await Held(r, r.Ann));
        Assert.Equal(3, await r.Db.ScalarAsync<long>("select count(*) from notifications where user_id = $1", r.Ann.Id));          // the bell kept all three
    }

    [Fact]
    public async Task The_summary_says_the_number_in_the_language_of_the_person_and_the_state_is_in_the_database_so_a_restart_tells_a_missed_window()
    {
        await using var r = await Rig.CreateAsync();
        var texts = r.Kit.App.Services.GetRequiredService<TextCatalog>();
        Assert.Equal("3 Mitteilungen", QuietSummary.Title(texts.For("de"), 3));
        Assert.Equal("1 Mitteilung", QuietSummary.Title(texts.For("de"), 1));
        Assert.Equal("2 notices", QuietSummary.Title(texts.For("en"), 2));

        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);
        await r.TellAsync(r.Ann, "item.done");
        r.At("2026-12-18T09:00:00");                                                                                                // the server was down over the window's end
        var fresh = ActivatorUtilities.CreateInstance<QuietSummary>(r.Kit.App.Services);                                            // another instance, as after a restart
        Assert.Equal([new QuietSummarySent(r.Ann.Id, 1)], await fresh.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    // ---- the form ----

    private static async Task<HttpResponseMessage> Send(Rig r, TestPerson who, params KeyValuePair<string, string>[] fields) =>
        await r.Kit.Client.SendAsync(r.Kit.Post(QuietHoursCard.Address, who, who.FormToken, fields), TestContext.Current.CancellationToken);

    private static async Task<string> Page(Rig r, TestPerson who)
    {
        var req = r.Kit.Get(QuietHoursCard.Address, who.Token);
        req.Headers.Add("Accept", "text/html");
        var response = await r.Kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await StartAppKit.Html(response);
    }

    private static KeyValuePair<string, string> F(string k, string v) => new(k, v);

    [Fact]
    public async Task The_card_has_a_switch_two_24_hour_fields_and_seven_toggle_chips_and_needs_no_script()
    {
        await using var r = await Rig.CreateAsync();
        var html = await Page(r, r.Ann);
        Assert.Contains("Quiet hours", html);
        Assert.Contains("role=\"switch\"", html);
        Assert.Contains("name=\"quiet_on\"", html);
        Assert.Equal(2, Regex.Matches(html, "inputmode=\"numeric\"[^>]*pattern=\"\\[0-2\\]\\[0-9\\]:\\[0-5\\]\\[0-9\\]\"|pattern=\"\\[0-2\\]\\[0-9\\]:\\[0-5\\]\\[0-9\\]\"[^>]*inputmode=\"numeric\"").Count);
        Assert.Contains("value=\"22:00\"", html);
        Assert.Contains("value=\"07:00\"", html);
        Assert.DoesNotContain("type=\"time\"", html);                                                                               // a time control would show AM or PM by the device
        var chips = Regex.Matches(html, "<label class=\"chip[^\"]*\"><input class=\"sr-only\" type=\"checkbox\" name=\"quiet_days\" value=\"([1-7])\"[^>]*><span>(Mon|Tue|Wed|Thu|Fri|Sat|Sun)</span></label>");
        Assert.Equal(7, chips.Count);                                                                                               // a real checkbox inside a label that holds the text
        Assert.Contains("Urgent things still get through: AI approvals, security, sign-in.", html);
        Assert.DoesNotContain("wait until", html);                                                                                  // nothing waits yet
        Assert.Contains("<form", html);                                                                                             // a plain form: it posts without script
    }

    [Fact]
    public async Task A_save_stores_the_hours_the_card_shows_them_again_and_the_waiting_line_names_the_count_and_the_end()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.ZoneAsync(r.Ann);
        var saved = await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "21:30"), F("quiet_to", "06:45"), F("quiet_days", "1"), F("quiet_days", "3"), F("quiet_days", "5"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("true", await r.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'quiet_on'", r.Ann.Id));
        Assert.Equal("[\"1\", \"3\", \"5\"]", await r.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'quiet_days'", r.Ann.Id));
        var html = await Page(r, r.Ann);
        Assert.Contains("value=\"21:30\"", html);
        Assert.Contains("value=\"06:45\"", html);
        Assert.Equal(3, Regex.Matches(html, "class=\"chip on\"").Count);
        Assert.Contains("name=\"quiet_on\" value=\"1\" checked", html);

        // Wednesday 23:00 is a day that is not chosen; Friday evening is
        r.At("2026-12-18T23:00:00");
        await r.TellAsync(r.Ann, "item.done");
        r.At("2026-12-18T23:30:00");
        await r.TellAsync(r.Ann, "item.done");
        html = await Page(r, r.Ann);
        Assert.Contains("2 notices wait until 06:45.", html);

        // switching the hours off lets what waits come at the next pass
        var off = await Send(r, r.Ann, F("quiet_from", "21:30"), F("quiet_to", "06:45"), F("quiet_days", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, off.StatusCode);
        Assert.Equal([new QuietSummarySent(r.Ann.Id, 2)], await r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Every_wrong_field_is_named_at_once_and_what_was_typed_stays()
    {
        await using var r = await Rig.CreateAsync();
        var bad = await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "25:99"), F("quiet_to", "7"));
        var html = await StartAppKit.Html(bad);
        Assert.NotEqual(HttpStatusCode.SeeOther, bad.StatusCode);
        Assert.Equal(2, Regex.Matches(html, Regex.Escape("Please write it as HH:MM, for example 22:00.")).Count);                  // both times
        Assert.Contains("Choose at least one day.", html);                                                                          // and the days, in the same answer
        Assert.Contains("value=\"25:99\"", html);
        Assert.Contains("value=\"7\"", html);
        Assert.Equal(0, await r.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key like 'quiet%'", r.Ann.Id));    // nothing was stored

        var same = await StartAppKit.Html(await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "08:00"), F("quiet_to", "08:00"), F("quiet_days", "2")));
        Assert.Contains("From and To must not be the same time.", same);

        var day = await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "08:00"), F("quiet_to", "09:00"), F("quiet_days", "9"));
        Assert.NotEqual(HttpStatusCode.SeeOther, day.StatusCode);
        Assert.Equal(0, await r.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key like 'quiet%'", r.Ann.Id));

        // off with no day is fine: it holds nothing
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(r, r.Ann, F("quiet_from", "22:00"), F("quiet_to", "07:00"))).StatusCode);
    }

    [Fact]
    public async Task A_person_changes_only_their_own_hours_and_sees_only_their_own_waiting_notices()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);
        await r.TellAsync(r.Ann, "item.done");
        Assert.Contains("1 notice waits until 07:00.", await Page(r, r.Ann));
        Assert.DoesNotMatch("wartet? bis", await Page(r, r.Bob));                                                                   // Bob has nothing waiting (his page is in German)
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(r, r.Bob, F("quiet_from", "20:00"), F("quiet_to", "06:00"))).StatusCode);
        Assert.Equal("\"22:00\"", await r.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'quiet_from'", r.Ann.Id));
    }

    private sealed class FailingReader(Base.Data.DataSources data, Zones zones) : QuietHoursReader(data, zones)
    {
        public override Task<QuietPerson> ForAsync(Guid person, CancellationToken ct) => throw new InvalidOperationException("the read failed");
    }

    [Fact]
    public async Task A_person_whose_zone_nobody_knows_is_not_held_and_the_card_says_which_zone_the_window_uses()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann, zone: null);                                                      // on, 22:00 to 07:00, but no zone of the person, the device or the installation
        Assert.Null(QuietHours.WindowEnd(QuietSettings.Default with { On = true }, Utc("2026-12-16T23:00:00"), null));
        await r.TellAsync(r.Ann, "item.done");
        await r.IdleAsync();
        Assert.Equal(1, r.Fake.Calls);                                                              // told at once
        Assert.Equal(0, await Held(r, r.Ann));
        Assert.Contains("Your time zone is not known", await Page(r, r.Ann));

        await r.ZoneAsync(r.Ann, "Europe/Berlin");                                                  // 23:00 UTC is 00:00 in Berlin: inside, the end is 06:00 UTC
        var html = await Page(r, r.Ann);
        Assert.Contains("Time zone: Europe/Berlin", html);
        await r.TellAsync(r.Ann, "item.done");
        Assert.Equal(Utc("2026-12-17T06:00:00").UtcDateTime, await r.Db.ScalarAsync<DateTime>("select held_until from notifications where user_id = $1 and held_until is not null", r.Ann.Id));

        // a zone the device told counts too, and the installation's once it is set
        await using var r2 = await Rig.CreateAsync();
        await r2.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'zone_device', '\"Asia/Tokyo\"'::jsonb)", r2.Ann.Id);
        await r2.QuietAsync(r2.Ann, zone: null);
        r2.At("2026-12-16T14:00:00");                                                               // 23:00 in Tokyo
        await r2.TellAsync(r2.Ann, "item.done");
        Assert.Equal(1, await Held(r2, r2.Ann));
    }

    [Fact]
    public async Task The_summary_is_still_told_when_the_language_of_the_person_cannot_be_read()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);
        await r.TellAsync(r.Ann, "item.done");
        r.At("2026-12-17T07:00:00");
        var failing = ActivatorUtilities.CreateInstance<QuietSummary>(r.Kit.App.Services, new FailingReader(r.Kit.App.Services.GetRequiredService<Base.Data.DataSources>(), r.Kit.App.Services.GetRequiredService<Zones>()));
        Assert.Equal([new QuietSummarySent(r.Ann.Id, 1)], await failing.RunOnceAsync(TestContext.Current.CancellationToken));
        await r.IdleAsync();
        Assert.Equal(1, r.Fake.Calls);
    }

    [Fact]
    public async Task Saving_a_changed_window_moves_what_waits_to_the_new_window_or_lets_it_come_at_once()
    {
        await using var r = await Rig.CreateAsync();
        r.At("2026-12-16T23:00:00");
        await r.QuietAsync(r.Ann);                                                                  // 22:00 to 07:00: the notice waits until 07:00
        await r.TellAsync(r.Ann, "item.done");
        await r.TellAsync(r.Bob, "item.done");                                                      // Bob is not held and is not touched
        Task<DateTime?> Until() => r.Db.ScalarAsync<DateTime?>("select held_until from notifications where user_id = $1", r.Ann.Id);

        // the new window still holds now and ends later: the wait follows it
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "20:00"), F("quiet_to", "09:30"), F("quiet_days", "1"), F("quiet_days", "2"), F("quiet_days", "3"), F("quiet_days", "4"), F("quiet_days", "5"), F("quiet_days", "6"), F("quiet_days", "7"))).StatusCode);
        Assert.Equal(Utc("2026-12-17T09:30:00").UtcDateTime, await Until());

        // the new window does not hold now: it comes at once (the next pass of the worker)
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(r, r.Ann, F("quiet_on", "1"), F("quiet_from", "08:00"), F("quiet_to", "09:00"), F("quiet_days", "3"))).StatusCode);
        Assert.Equal(Utc("2026-12-16T23:00:00").UtcDateTime, await Until());
        Assert.Equal([new QuietSummarySent(r.Ann.Id, 1)], await r.Summary.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await Held(r, r.Bob));
    }
}
