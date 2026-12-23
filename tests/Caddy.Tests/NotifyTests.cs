using System.Net;
using System.Text.Json;
using Caddy.Notify;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>The notices (docs/DECISIONS.md): the pure rules (TEST-01), one down target that queues exactly one hub message and one notification, and the widget "Proxy status".</summary>
public class NotifyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_target_is_told_only_after_five_minutes_without_an_answer()
    {
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Down, Now.AddMinutes(-4).AddSeconds(-59), Now, told: false));   // a blip
        Assert.Equal(TargetCall.Down, NotifyRules.Target(TargetState.Down, Now.AddMinutes(-5), Now, told: false));
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Down, null, Now, told: false));
    }

    [Fact]
    public void One_warning_per_outage_and_one_answers_again_after_it()
    {
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Down, Now.AddHours(-2), Now, told: true));          // still down: not again
        Assert.Equal(TargetCall.Back, NotifyRules.Target(TargetState.Answers, null, Now, told: true));
        Assert.Equal(TargetCall.Back, NotifyRules.Target(TargetState.Errors, null, Now, told: true));                      // it answers, with errors
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Answers, null, Now, told: false));                 // never warned: nothing to take back
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Unknown, null, Now, told: true));                  // not asked now: no "again"
        Assert.Equal(TargetCall.Nothing, NotifyRules.Target(TargetState.Off, null, Now, told: true));
    }

    [Fact]
    public void A_certificate_is_told_when_expired_or_under_fourteen_days_and_once_a_day()
    {
        Assert.Equal(CertCall.Expired, NotifyRules.Certificate(Now.AddSeconds(-1), Now, null));
        Assert.Equal(CertCall.RunsOut, NotifyRules.Certificate(Now.AddDays(14).AddSeconds(-1), Now, null));
        Assert.Equal(CertCall.Nothing, NotifyRules.Certificate(Now.AddDays(14), Now, null));
        Assert.Equal(CertCall.Nothing, NotifyRules.Certificate(Now.AddDays(25), Now, null));
        Assert.Equal(CertCall.Nothing, NotifyRules.Certificate(null, Now, null));
        Assert.Equal(CertCall.Nothing, NotifyRules.Certificate(Now.AddDays(3), Now, NotifyRules.Day(Now)));                  // told today
        Assert.Equal(CertCall.RunsOut, NotifyRules.Certificate(Now.AddDays(3), Now, NotifyRules.Day(Now.AddDays(-1))));      // told yesterday: today's replaces it
    }

    private static async Task<long> CountAsync(AppKit kit, string sql, params object[] args)
    {
        await using var cmd = kit.Data.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new Npgsql.NpgsqlParameter { Value = a });
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static void Outage(AppKit kit, Guid route, string host, bool answers)
    {
        var probes = kit.App.Services.GetRequiredService<TargetProbes>();
        probes.SetRoutes([new ProbedRoute(route, host, "192.0.2.10:8080")]);
        var now = DateTimeOffset.UtcNow;
        if (answers) probes.Record("192.0.2.10:8080", ProbeResult.Ok, 3, now);
        else { probes.Record("192.0.2.10:8080", ProbeResult.Failed, 0, now.AddMinutes(-10)); probes.Record("192.0.2.10:8080", ProbeResult.Failed, 0, now.AddMinutes(-9)); }
    }

    private static void Many(AppKit kit, int count, bool answers)
    {
        var probes = kit.App.Services.GetRequiredService<TargetProbes>();
        var now = DateTimeOffset.UtcNow;
        var routes = Enumerable.Range(1, count).Select(i => new ProbedRoute(new Guid(i, 0, 0, new byte[8]), "h" + i.ToString("00") + ".example.com", "192.0.2." + i + ":8080")).ToList();
        probes.SetRoutes(routes);
        foreach (var r in routes)
        {
            if (answers) probes.Record(r.Target, ProbeResult.Ok, 3, now);
            else { probes.Record(r.Target, ProbeResult.Failed, 0, now.AddMinutes(-10)); probes.Record(r.Target, ProbeResult.Failed, 0, now.AddMinutes(-9)); }
        }
    }

    [Fact]
    public async Task Two_targets_down_in_a_round_are_two_notices()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        Many(kit, 2, answers: false);
        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(2, await CountAsync(kit, "select count(*) from hub_messages"));
        Assert.Equal(2, await CountAsync(kit, "select count(*) from notifications where user_id = $1", anna.Id));
        Many(kit, 2, answers: true);
        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(4, await CountAsync(kit, "select count(*) from hub_messages"));   // back likewise: two single notices
    }

    [Fact]
    public async Task Three_or_more_targets_in_a_round_are_one_notice_down_and_back_and_a_restart_repeats_nothing()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        Many(kit, 16, answers: false);
        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages where title = '16 Ziele antworten nicht' and body = 'h01.example.com, h02.example.com, h03.example.com und 13 weitere' and href = '/routes?f=down'"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1 and key = 'targets.down' and level = 'danger'", anna.Id));
        Assert.Equal(16, await CountAsync(kit, "select count(*) from notify_told"));   // the rows are still one per route

        await ActivatorUtilities.CreateInstance<NotifyRound>(kit.App.Services).RunAsync(DateTimeOffset.UtcNow, default);   // a restart
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1", anna.Id));

        Many(kit, 16, answers: true);
        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(2, await CountAsync(kit, "select count(*) from hub_messages"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages where title = '16 Ziele antworten wieder'"));
        Assert.Equal(0, await CountAsync(kit, "select count(*) from notify_told"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1 and key = 'targets.down' and level = 'ok'", anna.Id));   // the summary of the outage is replaced
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1", anna.Id));
    }

    [Fact]
    public void Three_is_the_first_group()
    {
        Assert.False(NotifyRules.Grouped(2));
        Assert.True(NotifyRules.Grouped(3));
    }

    [Fact]
    public async Task A_target_that_is_down_queues_one_hub_message_and_one_notification_and_a_restart_repeats_nothing()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var route = Guid.NewGuid();
        Outage(kit, route, "photos.example.com", answers: false);

        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages where kind = 'caddy.target' and audience_role = 'admin' and title = 'photos.example.com antwortet nicht' and href = $1", "/routes/" + route.ToString("D")));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1 and kind = 'caddy.target' and level = 'danger'", anna.Id));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notify_told"));

        // the next round, and a round of a fresh instance (a restart reads the "told" state from the database): nothing new
        var again = ActivatorUtilities.CreateInstance<NotifyRound>(kit.App.Services);
        await kit.App.Services.GetRequiredService<NotifyRound>().RunAsync(DateTimeOffset.UtcNow, default);
        await again.RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1", anna.Id));

        // it answers again: one word of it, the open outage is closed, and the bell's warning is replaced (the same key)
        Outage(kit, route, "photos.example.com", answers: true);
        await again.RunAsync(DateTimeOffset.UtcNow, default);
        await again.RunAsync(DateTimeOffset.UtcNow, default);
        Assert.Equal(2, await CountAsync(kit, "select count(*) from hub_messages"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from hub_messages where title like '%antwortet wieder'"));
        Assert.Equal(0, await CountAsync(kit, "select count(*) from notify_told"));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1 and level = 'ok'", anna.Id));
        Assert.Equal(1, await CountAsync(kit, "select count(*) from notifications where user_id = $1", anna.Id));
    }

    [Fact]
    public async Task The_widget_answers_only_a_signed_in_administrator_and_the_about_document_lists_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var about = JsonDocument.Parse(await kit.Client.GetStringAsync("/api/about")).RootElement;
        var w = Assert.Single(about.GetProperty("widgets").EnumerateArray());
        Assert.Equal("status", w.GetProperty("id").GetString());
        Assert.Equal("/widgets/status", w.GetProperty("path").GetString());
        Assert.Equal(["1x1", "2x1", "2x2"], w.GetProperty("sizes").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal("Proxy-Status", w.GetProperty("name").GetProperty("de").GetString());

        var anonymous = new HttpRequestMessage(HttpMethod.Get, "/widgets/status?size=1x1");
        anonymous.Headers.Add("Accept", "text/html");
        Assert.NotEqual(HttpStatusCode.OK, (await kit.Client.SendAsync(anonymous)).StatusCode);

        Outage(kit, Guid.NewGuid(), "photos.example.com", answers: false);
        foreach (var (cells, size) in new[] { ("2x2", "1x1"), ("4x2", "2x1"), ("4x4", "2x2") })              // the frame asks for the word and its true cells, the widget draws the preset for them
        {
            var request = kit.Get("/widgets/status?size=" + size + "&cells=" + cells, anna.Token);
            request.Headers.Add("Accept", "text/html");
            var response = await kit.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("wg-s-" + size, html);
            Assert.Contains("<b>1</b>", html);
            Assert.DoesNotContain("192.0.2.10", html);
            if (size == "2x2") Assert.Contains("photos.example.com", html);
        }
    }
}
