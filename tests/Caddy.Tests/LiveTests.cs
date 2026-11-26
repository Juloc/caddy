using System.Text.Json;
using Base.Core;
using Caddy.Live;
using Caddy.Statistics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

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
        Assert.Equal(0.25, all.ErrorRate); Assert.Equal(["a.example.com", "b.example.com"], c.Hosts().ToArray());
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

/// <summary>The streams of the live pages: the whole state once, then only what changed, from memory; the limits.</summary>
public sealed class LiveStreamTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-live-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly StatsStore _store; private readonly AccessLogReader _reader; private WebApplication? _app;

    public LiveStreamTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StatsStore(null!, _clock, Path.Combine(_dir, "stats.duckdb"));                     // no event is written here, so the names of the app's data are never asked
        _reader = new AccessLogReader(_store, null!, null!, _clock, NullLogger<AccessLogReader>.Instance) { File = Path.Combine(_dir, "access.json") };
    }

    public void Dispose() { _app?.StopAsync().GetAwaiter().GetResult(); _store.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } LiveEndpoints.Heartbeat = TimeSpan.FromSeconds(25); LiveEndpoints.Tick = TimeSpan.FromSeconds(1); }

    private async Task<HttpClient> Start()
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(_reader); builder.Services.AddSingleton<Caddy.Proxy.ProxyLive>(_ => null!); builder.Services.AddSingleton<Caddy.Protection.ProtectionService>(_ => null!);
        _app = builder.Build(); LiveEndpoints.MapLive(_app); await _app.StartAsync();
        return new HttpClient { BaseAddress = new Uri(_app.Urls.First()), Timeout = TimeSpan.FromSeconds(30) };
    }

    private static async Task<(string Event, JsonElement Data)> NextEvent(StreamReader r)
    {
        string? ev = null;
        while (await r.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("event: ")) ev = line[7..];
            else if (line.StartsWith("data: ")) return (ev ?? "message", JsonDocument.Parse(line[6..]).RootElement);
            else if (line.StartsWith(": ")) return (line, default);
        }
        throw new EndOfStreamException();
    }

    [Fact]
    public async Task A_stream_sends_everything_once_then_only_what_changed_and_a_heartbeat_when_nothing_did()
    {
        LiveEndpoints.Tick = TimeSpan.FromMilliseconds(100); LiveEndpoints.Heartbeat = TimeSpan.FromMilliseconds(600);
        _reader.Today.Load([]);
        using var http = await Start();
        using var res = await http.GetAsync("/api/live/stats?host=a.example.com", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType!.MediaType);
        using var r = new StreamReader(await res.Content.ReadAsStreamAsync());
        var (ev, snap) = await NextEvent(r);
        Assert.Equal("snapshot", ev); Assert.Equal(["today", "reader", "ring"], snap.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(0, snap.GetProperty("today").GetProperty("requests").GetInt64());
        var (hb, _) = await NextEvent(r); Assert.StartsWith(": keep", hb);                       // nothing changed: a comment line, no data
        _reader.Today.Add([new AccessEvent(_clock.GetUtcNow(), "198.51.100.1", "a.example.com", "GET", "/p", "/p", 200, 10, 5, "x", "text/html"), new AccessEvent(_clock.GetUtcNow(), "198.51.100.1", "b.example.com", "GET", "/p", "/p", 200, 10, 5, "x", "text/html")]);
        var (ev2, change) = await NextEvent(r);
        Assert.Equal("change", ev2); Assert.Equal(["today"], change.EnumerateObject().Select(p => p.Name).ToArray());   // only the value that differs
        Assert.Equal(1, change.GetProperty("today").GetProperty("requests").GetInt64());            // this stream asked for one host
        _reader.Today.Add([new AccessEvent(_clock.GetUtcNow(), "198.51.100.1", "b.example.com", "GET", "/p", "/p", 200, 10, 5, "x", "text/html")]);   // another host: no change for this stream
        var (next, _) = await NextEvent(r); Assert.StartsWith(": keep", next);
    }

    [Fact]
    public async Task A_stream_ends_after_its_lifetime_and_gives_its_place_back_and_too_many_are_refused()
    {
        LiveEndpoints.Tick = TimeSpan.FromMilliseconds(50); LiveEndpoints.Lifetime = TimeSpan.FromMilliseconds(300);
        _reader.Today.Load([]);
        using var http = await Start();
        try
        {
            using (var res = await http.GetAsync("/api/live/stats", HttpCompletionOption.ResponseHeadersRead))
            {
                using var r = new StreamReader(await res.Content.ReadAsStreamAsync());
                Assert.Equal("snapshot", (await NextEvent(r)).Event);
                (string Event, JsonElement Data) last;
                do last = await NextEvent(r); while (last.Event != "end");
            }
            await Task.Delay(200);
            for (var i = 0; i < AccessLogReader.MaxStreams; i++) Assert.True(_reader.TryWatch());   // the ended stream left its place: all of them are free
            using var refused = await http.GetAsync("/api/live/stats", HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(System.Net.HttpStatusCode.Conflict, refused.StatusCode);
        }
        finally { LiveEndpoints.Lifetime = TimeSpan.FromMinutes(10); }
    }
}
