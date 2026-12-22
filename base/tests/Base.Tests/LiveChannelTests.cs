using System.Net;
using System.Text;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The live channel on the server (1.0 step 7d): the stream is guarded like a page, holds no connection, is capped per person, beats, and carries what a committed write publishes.</summary>
public class LiveChannelTests
{
    private const string Path = "/api/live/items";

    private static async Task<(HttpResponseMessage Response, StreamReader Lines)> OpenAsync(StartAppKit kit, TestPerson? who)
    {
        var response = await kit.Client.SendAsync(kit.Get(Path, who?.Token), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        return (response, response.StatusCode == HttpStatusCode.OK ? new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken)) : null!);
    }

    private static async Task<string> ReadBlockAsync(StreamReader r)
    {
        var sb = new StringBuilder();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (await r.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.Length == 0) return sb.ToString();
            sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    [Fact]
    public async Task A_stream_is_guarded_holds_no_connection_and_carries_two_events_and_a_committed_write()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var other = await kit.AddPersonAsync("Test Other", "member");
        var guest = await kit.AddPersonAsync("Test Guest", "guest");
        var hub = kit.App.Services.GetRequiredService<LiveHub>();
        var ct = TestContext.Current.CancellationToken;

        // nobody: 401; no permission: 403; a cross-site fetch: refused
        Assert.Equal(HttpStatusCode.Unauthorized, (await OpenAsync(kit, null)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await OpenAsync(kit, guest)).Response.StatusCode);
        var cross = kit.Get(Path, member.Token); cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(cross, ct)).StatusCode);

        var (response, lines) = await OpenAsync(kit, member);
        using (response)
        {
            Assert.Equal("text/event-stream; charset=utf-8", response.Content.Headers.ContentType!.ToString());
            Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
            Assert.Equal("no", response.Headers.GetValues("X-Accel-Buffering").Single());
            Assert.Equal(": ready", (await ReadBlockAsync(lines)).Trim());
            Assert.Equal(1, kit.App.Services.GetRequiredService<LiveStreams>().Open(member.Id));
            // two events, in order, with a line break kept as data lines; another person's topic is not heard
            hub.Publish("items:" + other.Id, "changed", "not for this person");
            hub.Publish("items:" + member.Id, "tick", "{\"n\":1}");
            hub.Publish("items:" + member.Id, "tick", "two\nlines");
            Assert.Equal("event: tick\ndata: {\"n\":1}", (await ReadBlockAsync(lines)).Trim());
            Assert.Equal("event: tick\ndata: two\ndata: lines", (await ReadBlockAsync(lines)).Trim());

            // a write that commits tells the stream; a refused one does not
            var post = new HttpRequestMessage(HttpMethod.Post, "/api/v1/items") { Content = new StringContent("{\"title\":\"Buy milk\",\"note\":\"\"}", Encoding.UTF8, "application/json") };
            post.Headers.Add("Cookie", StartAppKit.Cookie + "=" + member.Token); post.Headers.Add("Origin", kit.Origin); post.Headers.Add("X-Base", "1");
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(post, ct)).StatusCode);
            Assert.Equal("event: changed\ndata:", (await ReadBlockAsync(lines)).Trim());
        }
        // the person left: the room is freed
        for (var i = 0; i < 100 && kit.App.Services.GetRequiredService<LiveStreams>().Open(member.Id) > 0; i++) await Task.Delay(50, ct);
        Assert.Equal(0, kit.App.Services.GetRequiredService<LiveStreams>().Open(member.Id));
        Assert.Equal(0, hub.Subscribers("items:" + member.Id));
    }

    [Fact]
    public async Task A_person_may_have_only_so_many_streams_and_a_quiet_stream_beats_and_ends_by_its_age()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton(new LiveOptions { PerPerson = 2, Heartbeat = TimeSpan.FromMilliseconds(100), MaxAge = TimeSpan.FromMilliseconds(700) }));
        var member = await kit.AddPersonAsync("Test Person", "member");
        var a = await OpenAsync(kit, member);
        var b2 = await OpenAsync(kit, member);
        var third = await OpenAsync(kit, member);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.Response.StatusCode);
        Assert.True(third.Response.Headers.RetryAfter is not null, "a refused stream says when to come back (Retry-After)");
        Assert.Equal(": ready", (await ReadBlockAsync(a.Lines)).Trim());
        Assert.Equal(": ping", (await ReadBlockAsync(a.Lines)).Trim());                   // quiet: a heartbeat
        // the stream is closed by the server after its age: the reader reaches the end
        var end = await a.Lines.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains(": ping", end);
        a.Response.Dispose(); b2.Response.Dispose();
    }

    [Fact]
    public void The_hub_drops_the_oldest_for_a_slow_reader_refuses_an_odd_event_name_and_the_notifier_survives_a_failing_handler()
    {
        var hub = new LiveHub();
        using var sub = hub.Subscribe("t");
        for (var i = 0; i < LiveHub.Backlog + 10; i++) hub.Publish("t", "n", i.ToString());
        var first = sub.Reader.TryRead(out var e);
        Assert.True(first);
        Assert.Equal("10", e.Data);                                                        // the ten oldest were dropped
        Assert.Throws<ArgumentException>(() => hub.Publish("t", "Bad Name"));

        var notifier = new WriteNotifier();
        var seen = new List<Type>();
        using var bad = notifier.Subscribe(_ => throw new InvalidOperationException("boom"));
        var good = notifier.Subscribe(d => seen.Add(d.Service));
        notifier.Publish(new WriteDone(typeof(string), null));
        good.Dispose();
        notifier.Publish(new WriteDone(typeof(int), null));
        Assert.Equal([typeof(string)], seen);
    }

    [Fact]
    public async Task A_stream_per_thing_takes_its_topic_from_checked_values_and_the_language_a_page_would_use()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, map: app => app.MapLiveStream("/api/live/feed/{host}", "items.read",
            call => $"feed:{call["host"]}:{call["level"]}:{call.Language}", [LiveValue.Check("host", h => h is "a.example.com" or "b.example.com"), LiveValue.OneOf("level", ["warn", "error"])]));
        var member = await kit.AddPersonAsync("Test Person", "member");                       // language "system": the browser's counts
        var hub = kit.App.Services.GetRequiredService<LiveHub>();
        var streams = kit.App.Services.GetRequiredService<LiveStreams>();
        Assert.Contains(("GET", "/api/live/feed/{host}"), streams.Mapped);

        async Task<HttpResponseMessage> Open(string url, string? language, string? token)
        {
            var req = kit.Get(url, token);
            if (language is not null) req.Headers.Add("Accept-Language", language);
            return await kit.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        }

        // an unknown host, a level that is not on the list, a doubled value: no such stream, and nothing is subscribed
        Assert.Equal(HttpStatusCode.NotFound, (await Open("/api/live/feed/evil.example.com", "en", member.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Open("/api/live/feed/a.example.com?level=x", "en", member.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Open("/api/live/feed/a.example.com?level=warn&level=error", "en", member.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Open("/api/live/feed/" + new string('a', 200), "en", member.Token)).StatusCode);
        // the guard still comes first: nobody learns which values exist
        Assert.Equal(HttpStatusCode.Unauthorized, (await Open("/api/live/feed/evil.example.com", "en", null)).StatusCode);

        using var german = await Open("/api/live/feed/a.example.com?level=warn", "de-DE,de;q=0.9", member.Token);
        Assert.Equal(HttpStatusCode.OK, german.StatusCode);
        var lines = new StreamReader(await german.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal(": ready", (await ReadBlockAsync(lines)).Trim());
        Assert.Equal(1, hub.Subscribers("feed:a.example.com:warn:de"));
        using var english = await Open("/api/live/feed/b.example.com", "en-US", member.Token);          // the level is optional: empty
        Assert.Equal(HttpStatusCode.OK, english.StatusCode);
        for (var i = 0; i < 100 && hub.Subscribers("feed:b.example.com::en") == 0; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(1, hub.Subscribers("feed:b.example.com::en"));
    }

    [Fact]
    public void A_route_value_without_a_declaration_stops_the_start()
    {
        Assert.Throws<ArgumentException>(() => Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder().Build().MapLiveStream("/api/live/x/{id}", "items.read", c => "x", []));
    }
}
