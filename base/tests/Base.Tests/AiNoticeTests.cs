using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Base.Tests.AiChangesTests;
using World = Base.Tests.ToolStatementTests.World;

namespace Base.Tests;

/// <summary>
/// The batched notice of an AI's changes and the purge of its archive (1.4, TOOL-06, decisions 375 and 378): two changes are one notice, a person is told at most once per quarter of an hour and only when something changed, a notifier that fails keeps the changes un-told,
/// and the purge removes only what is older than the setting <c>ai.keepDays</c>. Through the start app and the hub's statement, throwaway values only.
/// </summary>
public sealed class AiNoticeTests
{
    [Fact]
    public async Task The_purge_removes_only_old_entries_by_the_setting_and_never_a_younger_one()
    {
        await using var w = await World.CreateAsync();
        var job = w.Kit.App.Services.GetRequiredService<AiChangeJob>();
        var now = w.Kit.Accounts.Clock.GetUtcNow();
        foreach (var days in new[] { 100, 10, 1 })
        {
            await w.Db.ExecAsync("insert into ai_archive (id, user_id, at, tool, entity, entity_id, content) values ($1, $2, $3, 'delete_item', 'item', $4, '{}')", Guid.NewGuid(), w.Mia.Id, now - TimeSpan.FromDays(days), "age" + days);
            await w.Db.ExecAsync("insert into ai_changes (user_id, call_line, at, tool, kind, entity, entity_id) values ($1, 1, $2, 'update_item', 'update', 'item', $3)", w.Mia.Id, now - TimeSpan.FromDays(days), "age" + days);
        }
        Assert.Equal(90, await job.KeepDaysAsync(TestContext.Current.CancellationToken));          // nobody set it: ninety days
        Assert.Equal((1, 1), await job.PurgeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["age1", "age10"], (await w.Db.Data.QueryAsync("select entity_id from ai_archive order by entity_id", r => r.GetString(0), TestContext.Current.CancellationToken)).Order());
        Assert.Equal(["age1", "age10"], (await w.Db.Data.QueryAsync("select entity_id from ai_changes order by entity_id", r => r.GetString(0), TestContext.Current.CancellationToken)).Order());

        // the setting is the keep time; one out of its range is not used
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('ai.keepDays', '3')");
        Assert.Equal(90, await job.KeepDaysAsync(TestContext.Current.CancellationToken));
        await w.Db.ExecAsync("update instance_settings set value = '7' where key = 'ai.keepDays'");
        Assert.Equal(7, await job.KeepDaysAsync(TestContext.Current.CancellationToken));
        Assert.Equal((1, 1), await job.PurgeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["age1"], await w.Db.Data.QueryAsync("select entity_id from ai_archive", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.Equal((0, 0), await job.PurgeAsync(TestContext.Current.CancellationToken));          // nothing young is touched
        // the setting is one of the base's: a value out of range is not saved
        Assert.Null(w.Kit.App.Services.GetRequiredService<Base.Web.Settings.SettingRules>().Find(Base.Web.Settings.SettingScope.Instance, "ai.keepDays")!.Normalize(JsonDocument.Parse("3").RootElement));
        Assert.Equal("30", w.Kit.App.Services.GetRequiredService<Base.Web.Settings.SettingRules>().Find(Base.Web.Settings.SettingScope.Instance, "ai.keepDays")!.Normalize(JsonDocument.Parse("30").RootElement));
    }

    private sealed class Recorder : IAiChangeNotifier
    {
        public List<AiChangeNotice> Notices { get; } = [];
        public bool Fail { get; set; }

        public Task NotifyAsync(AiChangeNotice notice, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("the notify part is down");
            Notices.Add(notice);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_notice_is_batched_two_changes_give_one_notice_and_only_when_something_changed()
    {
        var recorder = new Recorder();
        var ct = TestContext.Current.CancellationToken;
        await using var w = await World.CreateAsync(configure: b => b.Services.AddSingleton<IAiChangeNotifier>(recorder));
        var boss = await w.Kit.AddPersonAsync("boss", "admin");
        var job = w.Kit.App.Services.GetRequiredService<AiChangeJob>();

        // nothing changed (a read): nothing to tell
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
        Assert.Equal(0, await job.NoticeAsync(ct));

        // two changes: not told at once (the stretch is gathered), and then told ONCE with the count of both
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "one", note = "" })).IsError);
        await AgeAsync(w, 5);
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "two", note = "" })).IsError);
        Assert.Equal(0, await job.NoticeAsync(ct));
        await AgeAsync(w, 11);
        Assert.Equal(1, await job.NoticeAsync(ct));
        var notice = Assert.Single(recorder.Notices);
        Assert.Equal(("mia", 2, "/settings/ai-activity"), (notice.Person, notice.Count, notice.Link));
        Assert.Equal("Die KI hat 2 Änderungen gemacht", notice.TitleDe);
        Assert.Equal("The AI made 2 changes", notice.Title);
        Assert.Equal(["boss"], notice.Administrators);          // it is for the administrators of the app
        Assert.Equal(0, await job.NoticeAsync(ct));          // and what was told is not told again
        Assert.Single(recorder.Notices);

        // the next change starts the next stretch: never more than one notice per person in the window
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "three", note = "" })).IsError);
        await AgeAsync(w, 14);
        Assert.Equal(0, await job.NoticeAsync(ct));
        await AgeAsync(w, 2);
        recorder.Fail = true;                                   // a notifier that is down keeps the change un-told: it is not lost
        Assert.Equal(0, await job.NoticeAsync(ct));
        recorder.Fail = false;
        Assert.Equal(1, await job.NoticeAsync(ct));
        Assert.Equal(1, recorder.Notices[^1].Count);
        // each person has their own count
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "bea one", note = "" }, "sub-bea")).IsError);
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "mia four", note = "" })).IsError);
        await AgeAsync(w, 16);
        Assert.Equal(2, await job.NoticeAsync(ct));
        Assert.Equal(["bea", "mia"], recorder.Notices.Skip(2).Select(n => n.Person).Order());
        Assert.NotNull(boss);
    }

    [Fact]
    public async Task The_default_notice_is_one_line_in_the_history_of_the_person()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var w = await World.CreateAsync();
        var job = w.Kit.App.Services.GetRequiredService<AiChangeJob>();
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "one", note = "" })).IsError);
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "two", note = "" })).IsError);
        await AgeAsync(w, 20);
        Assert.Equal(1, await job.NoticeAsync(ct));
        var line = await w.Db.ScalarAsync<string>("select detail from account_audit where event = 'ai.notice' and user_name = 'mia'");
        Assert.StartsWith("changes=2 ", line);
        Assert.Contains("link=/settings/ai-activity", line);
        Assert.Equal(0, await job.NoticeAsync(ct));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'ai.notice'"));
        // the line has words in the person's own history
        Assert.Contains("Notice: the AI made changes", StartAppKit.Plain((await w.Kit.VisitAsync("/account", await w.Kit.AddDeviceAsync(w.Mia.Id))).Html));
    }
}
