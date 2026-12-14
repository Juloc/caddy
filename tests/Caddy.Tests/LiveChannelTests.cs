using System.Net;
using System.Threading.Channels;
using Base.Data;
using Base.Web;
using Caddy.Live;
using Caddy.Proxy;
using Caddy.Statistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Caddy.Tests;

/// <summary>One open stream of a test: the answer and its lines, read one event at a time with a limit of time.</summary>
internal sealed class SseStream : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private readonly Channel<string?> _lines = Channel.CreateUnbounded<string?>();

    private SseStream(HttpResponseMessage response, StreamReader reader)
    {
        _response = response; _reader = reader;
        // the test server's stream cannot be read with a limit of time (a cancelled read ends the response): a task reads it and hands the lines on, the test waits on the channel
        _ = Task.Run(async () =>
        {
            try { while (await reader.ReadLineAsync() is { } line) _lines.Writer.TryWrite(line); }
            catch { /* disposed while it waited */ }
            finally { _lines.Writer.TryWrite(null); }
        });
    }

    public HttpStatusCode Status => _response.StatusCode;

    public static async Task<SseStream> OpenAsync(AppKit kit, string url, Person? who, string language = "en")
    {
        var request = who is null ? new HttpRequestMessage(HttpMethod.Get, url) : kit.Get(url, who.Token);
        request.Headers.Add("Accept-Language", language);
        var response = await kit.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        return new SseStream(response, response.IsSuccessStatusCode ? new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken)) : StreamReader.Null);
    }

    /// <summary>The next event: its name and data; a comment line (the heartbeat, ": ping") comes back as the name ":" with the text. Null at the end of the stream or when nothing comes in time.</summary>
    public async Task<(string Name, string Data)?> NextAsync(int milliseconds = 3000)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(milliseconds);
        string? name = null; var data = new List<string>();
        try
        {
            while (await _lines.Reader.ReadAsync(limit.Token) is { } line)
            {
                if (line.StartsWith(':')) return (":", line);
                if (line.StartsWith("event: ")) name = line[7..];
                else if (line.StartsWith("data: ")) data.Add(line[6..]);
                else if (line.Length == 0 && name is not null) return (name, string.Join('\n', data));
            }
            return null;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>The next event that is not a comment (the "ready" line and the heartbeats are skipped).</summary>
    public async Task<(string Name, string Data)?> NextEventAsync(int milliseconds = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end)
            if (await NextAsync(Math.Max(50, (int)(end - DateTime.UtcNow).TotalMilliseconds)) is { } e && e.Name != ":") return e;
        return null;
    }

    public void Dispose() { _reader.Dispose(); _response.Dispose(); }
}

/// <summary>
/// The live channel of the app (0.x had four server-sent streams of its own; the base's channel replaces them): a stream is guarded like a page and holds no database connection; a person has a few; one ends by itself and gives its place back; a quiet one
/// says so with a comment line; a committed write and a cycle of the access log reach whoever watches, and nothing reaches the streams of a person who may not.
/// </summary>
public class LiveChannelTests
{
    private static Task<AppKit> StartAsync(Action<IServiceCollection>? replace = null) => AppKit.StartAsync(replace, background: false);

    [Fact]
    public async Task A_stream_holds_no_database_connection_while_it_waits()
    {
        // the pool of the test app has 20 connections: 6 people with 4 streams each are 24 streams. If a stream kept the request's connection the pool would be empty and a page could not be answered.
        await using var kit = await StartAsync();
        var people = new List<Person>();
        for (var i = 0; i < 6; i++) people.Add(await kit.AddAsync("Admin " + i, "admin"));
        var open = new List<SseStream>();
        try
        {
            foreach (var who in people)
                for (var i = 0; i < 4; i++)
                {
                    open.Add(await SseStream.OpenAsync(kit, i % 2 == 0 ? "/api/live/overview" : "/api/live/log", who));
                    Assert.Equal(HttpStatusCode.OK, open[^1].Status);
                    Assert.Equal(":", (await open[^1].NextAsync())!.Value.Name);                              // open and waiting
                }
            var (response, _) = await kit.VisitAsync("/routes", people[0]).WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally { foreach (var s in open) s.Dispose(); }
    }

    [Fact]
    public async Task A_person_may_have_four_streams_open_the_fifth_is_refused_and_a_closed_one_gives_its_place_back()
    {
        // base's default is 12 streams a person since decision 526; the test sets the limit to four to keep the count small
        await using var kit = await StartAsync(services => services.AddSingleton(new LiveOptions { PerPerson = 4 }));
        var admin = await kit.AdminAsync();
        var open = new List<SseStream>();
        try
        {
            foreach (var path in new[] { "/api/live/overview", "/api/live/overview", "/api/live/log", "/api/live/log-all" })
            {
                open.Add(await SseStream.OpenAsync(kit, path, admin));
                Assert.Equal(HttpStatusCode.OK, open[^1].Status);
                Assert.Equal(":", (await open[^1].NextAsync())!.Value.Name);
            }
            using var fifth = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
            Assert.Equal(HttpStatusCode.TooManyRequests, fifth.Status);
            // another person has places of their own
            var second = await kit.AddAsync("Second Admin", "admin");
            using var theirs = await SseStream.OpenAsync(kit, "/api/live/overview", second);
            Assert.Equal(HttpStatusCode.OK, theirs.Status);
            // a stream that is closed gives its place back (the server sees the end of the request and counts it off)
            open[0].Dispose();
            await WaitUntilAsync(async () =>
            {
                using var again = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
                return again.Status == HttpStatusCode.OK;
            });
        }
        finally { foreach (var s in open) s.Dispose(); }
    }

    [Fact]
    public async Task A_stream_ends_after_its_age_and_gives_its_place_back_and_a_quiet_one_sends_a_comment_line()
    {
        await using var kit = await StartAsync(services => services.AddSingleton(new LiveOptions { MaxAge = TimeSpan.FromMilliseconds(700), Heartbeat = TimeSpan.FromMilliseconds(150), PerPerson = 1 }));
        var admin = await kit.AdminAsync();
        var streams = kit.App.Services.GetRequiredService<LiveStreams>();
        using (var stream = await SseStream.OpenAsync(kit, "/api/live/overview", admin))
        {
            Assert.Equal(":", (await stream.NextAsync())!.Value.Name);                                       // ready
            var beat = (await stream.NextAsync())!.Value;
            Assert.Equal((":", ": ping"), beat);                                                              // nothing happened: a comment line, no event
            using var refused = await SseStream.OpenAsync(kit, "/api/live/overview", admin);                  // one place only, and it is taken
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
            (string Name, string Data)? last;
            do last = await stream.NextAsync(); while (last is not null);                                     // it ends by itself (the browser would connect again)
        }
        await WaitUntilAsync(() => Task.FromResult(streams.Open(admin.Id) == 0));
        using var next = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
        Assert.Equal(HttpStatusCode.OK, next.Status);
    }

    [Fact]
    public async Task A_committed_write_reaches_the_overview_and_a_read_does_not()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        var domain = await kit.DomainAsync("example.com");
        var route = await kit.RouteAsync(domain, "www", host: "web");
        using var stream = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
        Assert.Equal(":", (await stream.NextAsync())!.Value.Name);
        await kit.VisitAsync("/overview", admin);                                                              // a page that only reads
        await kit.VisitAsync("/routes", admin);
        Assert.Null(await stream.NextEventAsync(500));
        // a switch of a route is a write that committed: the head and the tiles are asked to look again (the event is the base's region event, its data the name of the region)
        var (post, _) = await kit.PostAsync($"/routes/{route}/active", admin, ("active", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);
        var names = new HashSet<string>();
        for (var i = 0; i < 3 && await stream.NextEventAsync(2000) is { } e; i++) { Assert.Equal("region", e.Name); names.Add(e.Data); }
        Assert.Contains("head", names); Assert.Contains("tiles", names);
        // somebody who may not read the overview gets nothing of it (the stream is refused before it subscribes)
        var other = await kit.OtherAsync();
        using var refused = await SseStream.OpenAsync(kit, "/api/live/overview", other);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
    }

    [Fact]
    public async Task A_revision_that_ends_is_a_row_in_the_feed_of_changes_in_the_language_of_the_stream_and_one_that_still_runs_is_not()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        var deutsch = await kit.AddAsync("Second Admin", "admin");
        await kit.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"en\"'::jsonb), ($2, 'lang', '\"de\"'::jsonb)", default, admin.Id, deutsch.Id);   // a person's own choice; "system" (the default) has no language a stream could know
        await kit.Data.ExecAsync("insert into revisions (id, actor_name, reason, kind, data, config, digest, state, applied_at, changes) values ($1, 'Test Admin', 'Older change', 'apply', '{}', '{}', 'old', 'applied', now(), '[]')", default, Guid.CreateVersion7());
        // a look at the history remembers what is there (the app's start made one before this row existed): the older change is not news
        await kit.App.Services.GetRequiredService<OverviewFeed>().LookAsync();
        using var english = await SseStream.OpenAsync(kit, "/api/live/overview", admin, "en");
        using var german = await SseStream.OpenAsync(kit, "/api/live/overview", deutsch, "de");
        foreach (var s in new[] { english, german }) Assert.Equal(":", (await s.NextAsync())!.Value.Name);
        var live = kit.App.Services.GetRequiredService<ProxyLive>();
        var id = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into revisions (id, actor_name, reason, kind, data, config, digest, state, changes) values ($1, 'Test Admin', 'Moved the wiki', 'apply', '{}', '{}', 'new', 'applying', '[]')", default, id);
        live.Touch();                                                                                           // an apply started
        var names = new List<string>();
        for (var i = 0; i < 4 && await english.NextEventAsync(800) is { } e; i++) { { Assert.Equal("region", e.Name); names.Add(e.Data); } Assert.NotEqual("message", e.Name); }     // the head and the tiles look again; a revision that still runs is no row
        await kit.Data.ExecAsync("update revisions set state = 'applied', applied_at = now() where id = $1", default, id);
        live.Touch();                                                                                           // and it ended
        (string Name, string Data)? row = null;
        for (var i = 0; i < 6 && row is null; i++) if (await english.NextEventAsync(1500) is { Name: "message" } m) row = m;
        Assert.NotNull(row);
        Assert.Contains("Moved the wiki", row!.Value.Data); Assert.Contains("Test Admin", row.Value.Data); Assert.Contains("Applied", row.Value.Data); Assert.Contains("feed-row", row.Value.Data);
        (string Name, string Data)? inGerman = null;
        for (var i = 0; i < 6 && inGerman is null; i++) if (await german.NextEventAsync(1500) is { Name: "message" } m) inGerman = m;
        Assert.Contains("Angewendet", inGerman!.Value.Data);                                                     // the same row in the other language, for the stream that asked in it
    }

    [Fact]
    public async Task Signals_of_one_region_are_sent_at_most_once_in_the_interval_and_the_last_one_is_never_lost()
    {
        await using var kit = await StartAsync(services => services.AddSingleton(sp => new LiveBeat(sp.GetRequiredService<LiveHub>(), sp.GetRequiredService<Base.Ui.TextCatalog>(), TimeProvider.System, TimeSpan.FromMilliseconds(400))));
        var admin = await kit.AdminAsync();
        var beat = kit.App.Services.GetRequiredService<LiveBeat>();
        using var stream = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
        Assert.Equal(":", (await stream.NextAsync())!.Value.Name);
        for (var i = 0; i < 20; i++) beat.RequestsChanged();                                                  // a burst
        Assert.Equal(("region", "requests"), (await stream.NextEventAsync(1000))!.Value);                              // the first goes at once
        Assert.Equal(("region", "requests"), (await stream.NextEventAsync(1500))!.Value);                              // the rest become one, late
        Assert.Null(await stream.NextEventAsync(900));                                                          // and no more
    }

    [Fact]
    public async Task A_cycle_of_the_access_log_sends_its_rows_to_the_live_log_and_the_owners_own_requests_only_to_the_stream_that_asks_for_all()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"'::jsonb)", default, admin.Id);   // the rows of the stream are in the person's own language
        var dir = Path.Combine(kit.DataDir, "log"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "access.json");
        var sp = kit.App.Services;
        var reader = new AccessLogReader(sp.GetRequiredService<StatsStore>(), sp.GetRequiredService<Caddy.Protection.ProtectionService>(), sp.GetRequiredService<Base.Web.Settings.SettingsStore>(), TimeProvider.System, NullLogger<AccessLogReader>.Instance, sp.GetRequiredService<LiveBeat>()) { File = file };
        await kit.DomainWithRoutesAsync("example.com");
        using var visible = await SseStream.OpenAsync(kit, "/api/live/log", admin);
        using var all = await SseStream.OpenAsync(kit, "/api/live/log-all", admin);
        using var overview = await SseStream.OpenAsync(kit, "/api/live/overview", admin);
        foreach (var s in new[] { visible, all, overview }) Assert.Equal(":", (await s.NextAsync())!.Value.Name);
        // the address of this person's session is the owner's own: it is told apart when the line is read (192.0.2.7 is the address of every request of the test server)
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        string Line(string ip, string uri, int status) => $"{{\"ts\":{ts.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"request\":{{\"remote_ip\":\"{ip}\",\"method\":\"GET\",\"host\":\"app.example.com\",\"uri\":\"{uri}\",\"headers\":{{\"User-Agent\":[\"Mozilla/5.0\"]}}}},\"resp_headers\":{{\"Content-Type\":[\"text/html\"]}},\"status\":{status},\"size\":321,\"duration\":0.012}}";
        await File.WriteAllTextAsync(file, Line("198.51.100.20", "/stranger", 404) + "\n" + Line("192.0.2.7", "/mine", 200) + "\n", TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);

        var seen = (await visible.NextEventAsync())!.Value;
        Assert.Equal("message", seen.Name);                                                                     // a row of the base's feed
        Assert.Contains("GET app.example.com/stranger", seen.Data); Assert.Contains("404", seen.Data); Assert.Contains("198.51.100.20", seen.Data); Assert.Contains("feed-row", seen.Data);
        Assert.Contains("Warnung", (await all.NextEventAsync())!.Value.Data);                                    // the 404 is a warning: its tone is told in the words of this stream's language (German)
        var second = (await all.NextEventAsync())!.Value;
        Assert.Contains("/mine", second.Data);
        Assert.Null(await visible.NextEventAsync(400));                                                          // the owner's own request is not in the stream that hides it
        Assert.Equal(("region", "requests"), (await overview.NextEventAsync())!.Value);                                 // and the overview is told that today's numbers changed
    }

    [Fact]
    public async Task The_log_tab_has_one_stream_per_chip_that_follows_the_base_live_log_and_a_wrong_chip_or_person_gets_nothing()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        var other = await kit.OtherAsync();
        using var nobody = await SseStream.OpenAsync(kit, "/api/live/proxylog", null);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.Status);
        using var refused = await SseStream.OpenAsync(kit, "/api/live/proxylog?cat=errors", other);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);                                                 // the permission of the statistics
        using var unknown = await SseStream.OpenAsync(kit, "/api/live/proxylog?cat=nothing", admin);
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);                                                  // a chip that does not exist is no stream

        var dir = Path.Combine(kit.DataDir, "log"); Directory.CreateDirectory(dir);
        var sp = kit.App.Services;
        var proxyFile = Path.Combine(dir, "proxy.json");
        await File.WriteAllTextAsync(proxyFile, "", TestContext.Current.CancellationToken);
        var proxyReader = new ProxyLogReader(new ProxyLogBook(), sp.GetRequiredService<Base.Web.LiveHub>(), TimeProvider.System, NullLogger<ProxyLogReader>.Instance) { File = proxyFile };
        proxyReader.Cycle();
        using var errors = await SseStream.OpenAsync(kit, "/api/live/proxylog?cat=errors", admin);
        using var certs = await SseStream.OpenAsync(kit, "/api/live/proxylog?cat=certs", admin);
        using var requests = await SseStream.OpenAsync(kit, "/api/live/proxylog?cat=requests", admin);
        foreach (var s in new[] { errors, certs, requests }) Assert.Equal(":", (await s.NextAsync())!.Value.Name);
        await File.AppendAllTextAsync(proxyFile, """{"level":"error","ts":1796000100.0,"logger":"tls.obtain","msg":"will retry","error":"[files.example.com] Obtain: x"}""" + "\n" + """{"level":"info","ts":1796000101.0,"logger":"admin.api","msg":"received request"}""" + "\n", TestContext.Current.CancellationToken);
        proxyReader.Cycle();
        var e = (await errors.NextEventAsync())!.Value;
        Assert.Equal("log", e.Name);                                                                            // an event of the base's live log: {at, text, level}
        Assert.Contains("\"level\":\"error\"", e.Data); Assert.Contains("will retry", e.Data); Assert.Contains("\"at\":\"2026-", e.Data);
        Assert.Null(await errors.NextEventAsync(400));                                                           // the configuration line is not an error
        Assert.Contains("will retry", (await certs.NextEventAsync())!.Value.Data);                              // and the failed order is a certificate line
        Assert.Null(await certs.NextEventAsync(400));

        // the requests of the access log reach the chip "requests" (not the owner's own)
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        string Line(string ip, string uri, int status) => $"{{\"ts\":{ts.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"request\":{{\"remote_ip\":\"{ip}\",\"method\":\"GET\",\"host\":\"app.example.com\",\"uri\":\"{uri}\",\"headers\":{{\"User-Agent\":[\"Mozilla/5.0\"]}}}},\"resp_headers\":{{\"Content-Type\":[\"text/html\"]}},\"status\":{status},\"size\":321,\"duration\":0.012}}";
        var file = Path.Combine(dir, "access.json");
        await File.WriteAllTextAsync(file, Line("198.51.100.20", "/stranger", 404) + "\n" + Line("192.0.2.7", "/mine", 200) + "\n", TestContext.Current.CancellationToken);
        await kit.DomainWithRoutesAsync("example.com");
        var reader = new AccessLogReader(sp.GetRequiredService<StatsStore>(), sp.GetRequiredService<Caddy.Protection.ProtectionService>(), sp.GetRequiredService<Base.Web.Settings.SettingsStore>(), TimeProvider.System, NullLogger<AccessLogReader>.Instance, sp.GetRequiredService<LiveBeat>()) { File = file };
        await reader.CycleAsync(TestContext.Current.CancellationToken);
        var row = (await requests.NextEventAsync())!.Value;
        Assert.Equal("log", row.Name);
        Assert.Contains("GET app.example.com/stranger 404", row.Data); Assert.Contains("\"level\":\"warn\"", row.Data);
        Assert.Null(await requests.NextEventAsync(400));                                                         // the owner's own request is not shown
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until) { if (await ready()) return; await Task.Delay(50, TestContext.Current.CancellationToken); }
        Assert.Fail("the condition did not come true in time");
    }
}
