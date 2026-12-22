using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>What the app runs (decision 775): the list of activities, its scopes, the clamp of a fraction, the news to the live channel, and a shell that is byte for byte as before while nothing runs.</summary>
public class ActivityTests
{
    private static readonly Guid Ann = Guid.Parse("01930000-0000-7000-8000-0000000000a1"), Bob = Guid.Parse("01930000-0000-7000-8000-0000000000b2");

    [Fact]
    public void Begin_report_and_dispose_make_the_activity_appear_move_and_go()
    {
        var list = new ActivityList();
        Assert.Empty(list.For(Ann));
        var run = list.Begin(ActivityScope.Of(Ann), "Update Calendar");
        Assert.Equal(new ActivityView("Update Calendar", null), Assert.Single(list.For(Ann)));
        run.Report(0.4);
        var seen = Assert.Single(list.For(Ann));
        Assert.Equal(40, seen.Percent);
        Assert.Equal("Update Calendar, 40 %", seen.ToString());
        run.Dispose();
        Assert.Empty(list.For(Ann));
        run.Dispose();                                   // twice does no harm
        run.Report(0.9);                                 // nor does a report after the end
        Assert.Empty(list.For(Ann));
    }

    [Fact]
    public void Two_at_once_are_listed_oldest_first_and_a_person_sees_their_own_and_those_of_everyone()
    {
        var list = new ActivityList();
        using var mine = list.Begin(ActivityScope.Of(Ann), "Import");
        using var all = list.Begin(ActivityScope.Everyone, "Update");
        using var his = list.Begin(ActivityScope.Of(Bob), "Export");
        Assert.Equal(["Import", "Update"], list.For(Ann).Select(a => a.Label));
        Assert.Equal(["Update", "Export"], list.For(Bob).Select(a => a.Label));
        Assert.Equal(["Update"], list.For(Guid.NewGuid()).Select(a => a.Label));
        mine.Dispose();
        Assert.Equal(["Update"], list.For(Ann).Select(a => a.Label));
    }

    [Fact]
    public void An_ended_job_stays_for_its_person_until_they_open_the_profile_and_is_shown_there_once()
    {
        var list = new ActivityList();
        var cancelled = list.Begin(ActivityScope.Of(Ann), "Export"); cancelled.Dispose();      // cancelled or thrown out of: it never said it worked, so nothing claims it did
        var bad = list.Begin(ActivityScope.Of(Ann), "Import"); bad.Fail(); bad.Dispose();
        var good = list.Begin(ActivityScope.Of(Ann), "Backup"); good.Finish(); good.Dispose();
        list.Begin(ActivityScope.Everyone, "Update").Dispose();                 // for everyone: no one to tell
        Assert.Equal([("Import", true), ("Backup", false)], list.Unseen(Ann).Select(r => (r.Label, r.Failed)));        // red first
        Assert.Empty(list.Unseen(Bob));                                           // a person sees only their own
        Assert.Empty(list.ResultsFor(Bob));
        Assert.True(list.Opened(Ann));
        Assert.Empty(list.Unseen(Ann));                                           // seen: the row is quiet again ...
        Assert.Equal(2, list.ResultsFor(Ann).Count);                              // ... and the page still shows them this once
        Assert.True(list.Opened(Ann));
        Assert.Empty(list.ResultsFor(Ann));                                       // gone at the next opening
        Assert.False(list.Opened(Ann));
    }

    [Fact]
    public void A_job_that_throws_never_shows_as_finished_and_a_failure_wins()
    {
        var list = new ActivityList();
        Assert.Throws<InvalidOperationException>(void () => { using var run = list.Begin(ActivityScope.Of(Ann), "Import"); throw new InvalidOperationException(); });
        Assert.Empty(list.Unseen(Ann));
        var both = list.Begin(ActivityScope.Of(Ann), "Sync"); both.Finish(); both.Fail(); both.Dispose();
        Assert.True(Assert.Single(list.Unseen(Ann)).Failed);
    }

    [Fact]
    public void A_new_job_takes_the_finished_line_away_but_a_failure_stays_until_seen_and_the_news_goes_out()
    {
        var list = new ActivityList();
        var told = new List<Guid?>();
        list.Changed += scope => told.Add(scope.Person);
        var good = list.Begin(ActivityScope.Of(Ann), "Backup"); good.Finish(); good.Dispose();
        var bad = list.Begin(ActivityScope.Of(Ann), "Import"); bad.Fail(); bad.Dispose();
        using var next = list.Begin(ActivityScope.Of(Ann), "Sync");
        Assert.Equal(["Import"], list.Unseen(Ann).Select(r => r.Label));
        told.Clear();
        list.Opened(Ann);
        Assert.Equal([Ann], told);                                                // the other open pages learn that it was seen
    }

    [Fact]
    public void A_job_that_counts_its_items_says_so_and_a_result_that_arrives_while_the_page_is_open_is_kept_once_seen()
    {
        var list = new ActivityList();
        var run = list.Begin(ActivityScope.Of(Ann), "Pictures");
        run.Report(4, 12);
        var view = Assert.Single(list.For(Ann));
        Assert.Equal((4, 12, 33), (view.Done, view.Total, view.Percent));
        run.Finish();
        run.Dispose();
        list.Opened(Ann, keepShown: true);
        Assert.Empty(list.Unseen(Ann));
        Assert.Single(list.ResultsFor(Ann));
        var more = list.Begin(ActivityScope.Of(Ann), "More"); more.Finish(); more.Dispose();
        list.Opened(Ann, keepShown: true);
        Assert.Equal(["More"], list.ResultsFor(Ann).Select(r => r.Label));       // a new job took the older finished line away
    }

    [Theory]
    [InlineData(-3.0, 0)]
    [InlineData(0.0, 0)]
    [InlineData(0.456, 46)]
    [InlineData(1.0, 100)]
    [InlineData(7.5, 100)]
    public void A_fraction_is_cut_to_0_and_1(double given, int percent)
    {
        var list = new ActivityList();
        using var run = list.Begin(ActivityScope.Of(Ann), "Job");
        run.Report(given);
        Assert.Equal(percent, list.For(Ann)[0].Percent);
    }

    [Fact]
    public void No_number_and_not_a_number_mean_unknown_and_the_ring_turns()
    {
        var list = new ActivityList();
        using var run = list.Begin(ActivityScope.Of(Ann), "Job");
        run.Report(0.5);
        run.Report(double.NaN);
        Assert.Null(list.For(Ann)[0].Fraction);
        run.Report(0.5);
        run.Report(null);
        Assert.Null(list.For(Ann)[0].Percent);
        Assert.Null(ActivityList.Clamp(double.PositiveInfinity));
    }

    [Fact]
    public void The_ring_shows_the_mean_when_all_know_their_progress_and_turns_otherwise()
    {
        Assert.Null(ActivityList.Combined([]));
        Assert.Equal(0.5, ActivityList.Combined([new("A", 0.25), new("B", 0.75)]));
        Assert.Null(ActivityList.Combined([new("A", 0.25), new("B", null)]));
        Assert.Equal("Update Calendar, 40 %; Import", ActivityList.Summary([new("Update Calendar", 0.4), new("Import", null)]));
    }

    [Fact]
    public void A_label_is_trimmed_cut_and_never_empty_and_the_list_holds_a_few()
    {
        var list = new ActivityList();
        Assert.Throws<ArgumentException>(() => list.Begin(ActivityScope.Everyone, "  "));
        using var long_ = list.Begin(ActivityScope.Everyone, "  " + new string('x', 200) + " ");
        Assert.Equal(ActivityList.LabelLength, list.For(Ann)[0].Label.Length);
        var handles = Enumerable.Range(0, ActivityList.Most + 5).Select(i => list.Begin(ActivityScope.Everyone, "n" + i)).ToList();
        Assert.Equal(ActivityList.Most, list.Count);
        handles.ForEach(x => x.Dispose());
        Assert.Equal(1, list.Count);
    }

    [Fact]
    public void Changed_fires_for_a_new_end_and_a_new_whole_percent_but_not_for_the_same_percent()
    {
        var list = new ActivityList();
        var told = new List<ActivityScope>();
        list.Changed += told.Add;
        var run = list.Begin(ActivityScope.Of(Ann), "Job");        // 1
        run.Report(0.401);                                          // 2
        run.Report(0.404);                                          // the same 40 %: no news
        run.Report(0.5);                                            // 3
        run.Dispose();                                              // 4
        Assert.Equal(4, told.Count);
        Assert.All(told, s => Assert.Equal(Ann, s.Person));
        list.Changed += _ => throw new InvalidOperationException("a broken listener");
        list.Begin(ActivityScope.Everyone, "More").Dispose();       // a listener that throws never breaks the job
    }

    [Fact]
    public void The_live_channel_is_told_the_whole_list_of_each_person_who_is_connected()
    {
        var live = new LiveHub();
        var list = ActivityLive.Wire(new ActivityList(), live);
        using var ann = live.Subscribe(Base.Web.Notifications.Notifier.Topic(Ann));
        using var bob = live.Subscribe(Base.Web.Notifications.Notifier.Topic(Bob));
        using var other = live.Subscribe("items:" + Ann.ToString("N"));          // a topic of something else hears nothing
        var run = list.Begin(ActivityScope.Of(Ann), "Update Calendar");
        run.Report(0.4);
        Assert.True(ann.Reader.TryRead(out var first));
        Assert.Equal(new LiveEvent("activity", "[{\"l\":\"Update Calendar\"}]"), first);
        Assert.True(ann.Reader.TryRead(out var second));
        Assert.Equal("[{\"l\":\"Update Calendar\",\"p\":40}]", second.Data);
        Assert.False(bob.Reader.TryRead(out _));
        using var all = list.Begin(ActivityScope.Everyone, "Import");
        Assert.True(bob.Reader.TryRead(out var forBob));
        Assert.Equal("[{\"l\":\"Import\"}]", forBob.Data);
        run.Dispose();
        ann.Reader.TryRead(out _);                                                 // the "Import" one
        Assert.True(ann.Reader.TryRead(out var end));
        Assert.Equal("[{\"l\":\"Import\"}]", end.Data);
        all.Dispose();
        Assert.True(ann.Reader.TryRead(out var none));
        Assert.Equal("[]", none.Data);
        Assert.False(other.Reader.TryRead(out _));
    }

    [Fact]
    public async Task The_profile_shows_the_ring_and_the_line_while_something_runs_the_result_until_it_is_seen_and_only_for_its_own_person()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");
        var other = await kit.AddPersonAsync("Test Other", "member", "en");
        async Task<string> Page(TestPerson who, string path = "/") => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(path, who.Token)));

        var idle = await Page(member);
        Assert.DoesNotContain("act-ring", idle);
        Assert.DoesNotContain("av-sign", idle);
        Assert.Contains("<span class=\"pr-line\">No new notifications</span>", idle);                       // the line is always there

        var list = kit.App.Services.GetRequiredService<ActivityList>();
        using (var run = list.Begin(ActivityScope.Of(member.Id), "Update Calendar"))
        {
            run.Report(0.4);
            var busy = await Page(member);
            Assert.Contains("aria-label=\"Notifications and profile: Update Calendar · 40 %\"", busy);
            Assert.Contains("<span class=\"pr-line\">Update Calendar · 40 %</span>", busy);
            Assert.Contains("stroke-dasharray=\"40 100\"", busy);
            run.Report(null);
            Assert.Contains("class=\"act-ring act-spin\"", await Page(member));
            run.Report(4, 12);
            Assert.Contains("Update Calendar · 4 of 12", await Page(member));
            Assert.DoesNotContain("act-ring", await Page(other));                                                // a person sees only their own job
            run.Finish();
        }
        // ended: green until the profile is opened
        var done = await Page(member);
        Assert.Contains("<span class=\"pr-line ok\">Update Calendar finished</span>", done);
        Assert.Contains("av-sign done", done);
        Assert.DoesNotContain("finished", await Page(other));
        // the page of the notifications shows it once and opens it: the row is quiet again
        await Page(member, "/notifications");
        Assert.DoesNotContain("av-sign done", await Page(member));
        Assert.Contains("<span class=\"pr-line\">No new notifications</span>", await Page(member));
        // a failed job stays red; the part answers for the live channel, and only for the caller
        var bad = list.Begin(ActivityScope.Of(member.Id), "Import"); bad.Fail(); bad.Dispose();
        var red = await Page(member);
        Assert.Contains("<span class=\"pr-line err\">Import failed</span>", red);
        Assert.Contains("av-sign err", red);
        var part = await StartAppKit.Html(await kit.Client.SendAsync(Part(kit, member, NotifyHost.ProfileAt)));
        Assert.Contains("data-profile-state", part);
        Assert.Contains("Import failed", part);
        Assert.DoesNotContain("Import failed", await StartAppKit.Html(await kit.Client.SendAsync(Part(kit, other, NotifyHost.ProfileAt))));
    }

    private static HttpRequestMessage Part(StartAppKit kit, TestPerson who, string path)
    {
        var request = kit.Get(path, who.Token);
        request.Headers.Add("X-Base-Part", "1");
        return request;
    }
}
