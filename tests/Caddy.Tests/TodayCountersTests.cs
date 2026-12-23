using Base.Core;
using Caddy.Statistics;

namespace Caddy.Tests;

// The streams of the live pages (LiveStreamTests of 0.x) went with the streams; they come back with the pages that show them, on the base's live channel (docs/DECISIONS.md). The counters they read stay tested here.
public class TodayCountersTests
{
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private AccessEvent Ev(string host = "a.example.com", int status = 200, int ms = 10, DateTimeOffset? at = null, string type = "text/html") =>
        new(at ?? _clock.GetUtcNow(), "198.51.100.1", host, "GET", "/p", "/p", status, 100, ms, "Mozilla/5.0", type);

    [Fact]
    public void The_day_so_far_comes_from_the_file_and_every_cycle_raises_it_per_host_and_hour()
    {
        var c = new TodayCounters(_clock);
        var v = new long[StatsStore.SumColumns.Length]; v[0] = 5; v[1] = 2; v[2] = 500; v[3] = 5; v[7 + 2] = 5;
        c.Load([(new DateTimeOffset(2026, 11, 25, 3, 0, 0, TimeSpan.Zero), "a.example.com", v), (new DateTimeOffset(2026, 11, 24, 23, 0, 0, TimeSpan.Zero), "a.example.com", v)]);   // yesterday's hour is not today
        Assert.Equal(5, c.Snapshot().Requests); Assert.Equal(5, c.Snapshot().Hours[3]);
        c.Add([Ev(), Ev(status: 500), Ev(host: "b.example.com", status: 404), Ev(at: _clock.GetUtcNow().AddDays(-1))]);   // the last one is not today
        var all = c.Snapshot(); var a = c.Snapshot("a.example.com");
        Assert.Equal((8L, 1L, 1L), (all.Requests, all.S5, all.S4)); Assert.Equal(7, a.Requests); Assert.Equal(2, a.Hours[12]);
        Assert.Equal(0.125, all.ErrorRate);      // the 404 is no fault of an app
        Assert.Equal(["a.example.com", "b.example.com"], c.Hosts().ToArray());
        Assert.Equal("a.example.com", c.TopHosts(1)[0].Host);
        Assert.Equal(0, c.Snapshot("nobody.example.com").Requests);
    }

    [Fact]
    public void A_new_day_starts_at_zero_and_hosts_are_capped()
    {
        var c = new TodayCounters(_clock);
        c.Load([]); c.Add([Ev()]);
        _clock.Advance(TimeSpan.FromHours(13));
        Assert.Equal(0, c.Snapshot().Requests);
        c.Add(Enumerable.Range(0, TodayCounters.MaxHosts + 10).Select(i => Ev(host: $"h{i}.example.com", at: _clock.GetUtcNow())).ToList());
        Assert.Equal(TodayCounters.MaxHosts + 1, c.Hosts().Count);                                   // the surplus is one "other"
        Assert.Equal(TodayCounters.MaxHosts + 10, c.Snapshot().Requests);
    }
}
