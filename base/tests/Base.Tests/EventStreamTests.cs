using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// A service that streams (<c>[ServiceEndpoint(..., Stream = true)]</c>, an <c>EventStream&lt;T&gt;</c>): the guard runs before the first byte, every item is one flushed event, a failure midway is <c>event: error</c>, the client leaving cancels the
/// enumeration, and the stream holds no connection of the framework (SVC-01, PERF-02, SEC-07).
/// </summary>
public class EventStreamTests
{
    private const string Key = "Bearer test-door-key-1";

    public sealed record Count(int N, string? Mode = null);
    public sealed record Tick(int I, string? Pad = null);

    /// <summary>What the producers tell a test, and the gate a test opens one item at a time.</summary>
    public sealed class Probe
    {
        public readonly SemaphoreSlim Next = new(0);
        public int Started;
        public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool? HeldDuring;
        public int OpenedDuring = -1;
    }

    public abstract class CountService(Probe probe, IHttpContextAccessor accessor) : Service<Count, EventStream<Tick>>
    {
        protected override Error? Validate(Count input) => input.N is < 1 or > 10 ? Error.Invalid("n.range", "N is 1 to 10.") : null;

        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<Count> c)
        {
            if (c.In.Mode == "refuse") return ValueTask.FromResult<Result<EventStream<Tick>>>(Error.Conflict("count.refused", "Refused by the service."));
            return ValueTask.FromResult<Result<EventStream<Tick>>>(new EventStream<Tick>(Produce(c.In, c.Ct)));
        }

        private async IAsyncEnumerable<Tick> Produce(Count input, [EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref probe.Started);
            try
            {
                if (input.Mode == "probe" && accessor.HttpContext?.RequestServices.GetService<RequestScope>() is { } scope)
                {
                    probe.HeldDuring = scope.Sql.Holds;
                    probe.OpenedDuring = scope.Sql.Opened;
                }
                if (input.Mode == "quiet") await Task.Delay(450, ct);
                for (var i = 1; i <= input.N; i++)
                {
                    yield return input.Mode == "big" ? new Tick(i, new string('x', 300_000)) : new Tick(i);
                    if (input.Mode == "deaf" && i == 1) await Task.Delay(2500, CancellationToken.None);          // a producer that ignores the token
                    if (input.Mode == "busy") await Task.Delay(40, ct);
                    if (input.Mode == "gate" && i < input.N) await probe.Next.WaitAsync(ct);
                    if (input.Mode == "fail" && i == 1) throw new EventStreamException(new Error(ErrorKind.Unavailable, "upstream.down", "The upstream is down."));
                    if (input.Mode == "crash" && i == 1) throw new InvalidOperationException("secret detail of the producer");
                    if (input.Mode == "hang" && i == 1) await Task.Delay(Timeout.Infinite, ct);
                }
            }
            finally { probe.Stopped.TrySetResult(); }
        }
    }

    [ServiceEndpoint("POST", "/api/feed/count", Stream = true)]
    public sealed class DoorCount(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
    }

    [ServiceEndpoint("POST", "/api/v1/count", Stream = true)]
    public sealed class UserCount(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => new(Op.Execute, "items.read");
    }

    [ServiceEndpoint("GET", "/api/v1/count-get", Stream = true)]
    public sealed class UserCountGet(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => new(Op.Execute, "items.read");
    }

    private const string OtherKey = "Bearer test-door-key-2";

    /// <summary>The streams that run for a second at most, and the door that lets one caller have one.</summary>
    [ServiceEndpoint("POST", "/api/v1/long", Stream = true, MaxSeconds = 1)]
    public sealed class UserLong(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => new(Op.Execute, "items.read");
    }

    [ServiceEndpoint("POST", "/api/feed/long", Stream = true, MaxSeconds = 1, MaxOpen = 1)]
    public sealed class DoorLong(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
    }

    [ServiceEndpoint("POST", "/api/v1/one", Stream = true, MaxOpen = 1)]
    public sealed class UserOne(Probe probe, IHttpContextAccessor accessor) : CountService(probe, accessor)
    {
        public override ServiceInfo Info => new(Op.Execute, "items.read");
    }

    private static ValueTask<bool> KeyOk(HttpContext ctx) => ValueTask.FromResult(ctx.Request.Headers.Authorization == Key || ctx.Request.Headers.Authorization == OtherKey);

    private static Task AppShape(HttpContext ctx, Error error)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { code = error.Code, message = error.Message } }));
    }

    private static string? KeyOfHeader(HttpContext ctx) => ctx.Request.Headers.Authorization.ToString();

    private static async Task<(StartAppKit Kit, Probe Probe)> StartAsync(TestDb db, Func<HttpContext, Error, Task>? writer = null, Func<HttpContext, string?>? key = null)
    {
        var probe = new Probe();
        var kit = await StartAppKit.StartAsync(db, options: o => o with { Doors = [new ApiDoor("/api/feed", KeyOk, 1024) { Refuse = writer, Key = key ?? KeyOfHeader }] }, configure: b =>
        {
            b.Services.AddHttpContextAccessor();
            b.Services.AddSingleton(probe);
            b.Services.AddSingleton(new LiveOptions { Heartbeat = TimeSpan.FromMilliseconds(100) });
            b.Services.AddSingleton<DoorCount>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<DoorCount>());
            b.Services.AddSingleton<UserCount>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<UserCount>());
            b.Services.AddSingleton<UserOne>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<UserOne>());
            b.Services.AddSingleton<UserLong>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<UserLong>());
            b.Services.AddSingleton<DoorLong>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<DoorLong>());
            b.Services.AddSingleton<UserCountGet>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<UserCountGet>());
        });
        return (kit, probe);
    }

    private static HttpRequestMessage Door(Count input, string? key = Key)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, "/api/feed/count") { Content = new StringContent(JsonSerializer.Serialize(input), Encoding.UTF8, "application/json") };
        if (key is not null) r.Headers.TryAddWithoutValidation("Authorization", key);
        return r;
    }

    private static HttpRequestMessage User(Count input, TestPerson? who, string url = "/api/v1/count")
    {
        var r = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(input), Encoding.UTF8, "application/json") };
        r.Headers.Add("Origin", "http://localhost"); r.Headers.Add("X-Base", "1");
        if (who is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
        return r;
    }

    private static async Task<(HttpResponseMessage Response, StreamReader Lines)> OpenAsync(StartAppKit kit, HttpRequestMessage request, CancellationToken ct = default)
    {
        var response = await kit.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct == default ? TestContext.Current.CancellationToken : ct);
        return (response, new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken)));
    }

    /// <summary>The line about a stream is written when the stream has ended, a moment after its last event: wait for it.</summary>
    private static async Task LogHasAsync(StartAppKit kit, string text)
    {
        for (var i = 0; i < 100 && !kit.Logs.All.Contains(text); i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Contains(text, kit.Logs.All);
    }

    /// <summary>The next event (its lines up to the blank line); gives up after ten seconds so a test that goes wrong fails instead of hanging.</summary>
    private static async Task<string> FrameAsync(StreamReader r)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var sb = new StringBuilder();
        while (await r.ReadLineAsync(cts.Token) is { } line)
        {
            if (line.Length == 0) { if (sb.Length > 0) break; else continue; }
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }

    [Fact]
    public async Task Items_arrive_in_order_each_flushed_as_it_is_made_with_the_headers_of_a_stream_and_no_compression()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var request = Door(new Count(3, "gate"));
        request.Headers.Add("Accept-Encoding", "gzip, br");
        var (response, lines) = await OpenAsync(kit, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("no", response.Headers.GetValues("X-Accel-Buffering").Single());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Empty(response.Content.Headers.ContentEncoding);                          // never compressed: a compressor would hold the events back

        Assert.Equal(": ready", await FrameAsync(lines));
        // the first item is read while the producer is still waiting for the gate: it was flushed, not held until the end
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
        Assert.Equal(0, probe.Next.CurrentCount);
        probe.Next.Release();
        Assert.Equal("data: {\"i\":2}", await FrameAsync(lines));
        probe.Next.Release();
        Assert.Equal("data: {\"i\":3}", await FrameAsync(lines));
        Assert.Equal("event: done\ndata: {\"items\":3}", await FrameAsync(lines));
        Assert.Null(await lines.ReadLineAsync(TestContext.Current.CancellationToken));      // and the stream ends
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        // the counts of the request go to the log, where a header can no longer carry them (decision 343)
        await LogHasAsync(kit, "Stream /api/feed/count done: items=3");
    }

    [Fact]
    public async Task A_failure_midway_is_an_error_event_with_its_code_and_an_unknown_one_tells_nothing_of_itself()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _ = kit;
        var (r1, l1) = await OpenAsync(kit, Door(new Count(3, "fail")));
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);                                  // the status went out with the first byte
        Assert.Equal(": ready", await FrameAsync(l1));
        Assert.Equal("data: {\"i\":1}", await FrameAsync(l1));
        Assert.Equal("event: error\ndata: {\"error\":\"upstream.down\",\"message\":\"The upstream is down.\"}", await FrameAsync(l1));
        Assert.Null(await l1.ReadLineAsync(TestContext.Current.CancellationToken));      // no `done` after an error

        var (_, l2) = await OpenAsync(kit, Door(new Count(3, "crash")));
        Assert.Equal(": ready", await FrameAsync(l2));
        Assert.Equal("data: {\"i\":1}", await FrameAsync(l2));
        var error = await FrameAsync(l2);
        Assert.Equal("event: error\ndata: {\"error\":\"stream.failed\",\"message\":\"The stream failed.\"}", error);
        Assert.DoesNotContain("secret", error);
        Assert.Contains("secret detail of the producer", kit.Logs.All);                   // it is in the log for the owner, not in the answer
        await LogHasAsync(kit, "error: items=1");
    }

    [Fact]
    public async Task The_client_leaving_cancels_the_enumeration_and_a_quiet_stream_beats()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        using var left = new CancellationTokenSource();
        var (response, lines) = await OpenAsync(kit, Door(new Count(3, "hang")), left.Token);
        Assert.Equal(": ready", await FrameAsync(lines));
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
        Assert.Equal(": ping", await FrameAsync(lines));                                  // nothing comes: the heartbeat keeps the proxies open
        Assert.False(probe.Stopped.Task.IsCompleted);
        await left.CancelAsync();
        response.Dispose();
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);      // the producer's own finally ran: it was told to stop
        await LogHasAsync(kit, "aborted: items=1");

        // a stream that is slow to its first item beats before it
        var (_, quiet) = await OpenAsync(kit, Door(new Count(1, "quiet")));
        Assert.Equal(": ready", await FrameAsync(quiet));
        Assert.Equal(": ping", await FrameAsync(quiet));
    }

    [Fact]
    public async Task The_whole_guard_runs_before_the_first_byte_and_a_refused_call_never_starts_the_enumeration()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        var guest = await kit.AddPersonAsync("Test Guest", "guest");
        var ct = TestContext.Current.CancellationToken;

        async Task<HttpResponseMessage> Refused(HttpRequestMessage r, HttpStatusCode status)
        {
            var response = await kit.Client.SendAsync(r, ct);
            Assert.Equal(status, response.StatusCode);
            Assert.StartsWith("application/json", response.Content.Headers.ContentType!.ToString());      // an error, not a stream
            Assert.DoesNotContain(": ready", await response.Content.ReadAsStringAsync(ct));
            return response;
        }
        // the door: no key, a wrong key, an input out of range, an error result of the service
        await Refused(Door(new Count(2), key: null), HttpStatusCode.Unauthorized);
        await Refused(Door(new Count(2), key: "Bearer wrong"), HttpStatusCode.Unauthorized);
        await Refused(Door(new Count(0)), HttpStatusCode.BadRequest);
        await Refused(Door(new Count(2, "refuse")), HttpStatusCode.Conflict);
        // a person: nobody, no permission, no origin, no header, a bad input
        await Refused(User(new Count(2), null), HttpStatusCode.Unauthorized);
        await Refused(User(new Count(2), guest), HttpStatusCode.Forbidden);
        var noOrigin = User(new Count(2), member); noOrigin.Headers.Remove("Origin");
        await Refused(noOrigin, HttpStatusCode.Forbidden);
        var noHeader = User(new Count(2), member); noHeader.Headers.Remove("X-Base");
        await Refused(noHeader, HttpStatusCode.Forbidden);
        await Refused(User(new Count(99), member), HttpStatusCode.BadRequest);
        // a GET that a foreign page could start is refused too (the same-origin fetch, as the live streams ask)
        var cross = new HttpRequestMessage(HttpMethod.Get, "/api/v1/count-get?n=2") { };
        cross.Headers.Add("Cookie", StartAppKit.Cookie + "=" + member.Token); cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        await Refused(cross, HttpStatusCode.Forbidden);
        Assert.Equal(0, probe.Started);                                                  // not one enumeration began

        // and a good call of the person streams
        var (ok, lines) = await OpenAsync(kit, User(new Count(2), member));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(": ready", await FrameAsync(lines));
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
        Assert.Equal("data: {\"i\":2}", await FrameAsync(lines));
        Assert.Equal("event: done\ndata: {\"items\":2}", await FrameAsync(lines));
        Assert.Equal(1, probe.Started);
    }

    [Fact]
    public async Task A_stream_holds_no_connection_of_the_framework_while_it_runs()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        var (response, lines) = await OpenAsync(kit, User(new Count(2, "probe"), member));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        while (await FrameAsync(lines) is { Length: > 0 } frame && !frame.StartsWith("event: done")) { }
        // the session was read on the read connection (one was opened for it), and it had gone back to the pool before the service ran and while it streamed
        Assert.Equal(1, probe.OpenedDuring);
        Assert.False(probe.HeldDuring);
        await LogHasAsync(kit, "held=False");                                              // and still free when the stream ended (the line is written then)
    }

    [Fact]
    public async Task A_door_stream_refuses_in_the_shape_of_the_door_before_any_byte()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db, AppShape);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;

        var nobody = await kit.Client.SendAsync(Door(new Count(2), key: null), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Equal("auth.none", JsonDocument.Parse(await nobody.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetProperty("code").GetString());
        var invalid = await kit.Client.SendAsync(Door(new Count(0)), ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("n.range", JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetProperty("code").GetString());
        var refused = await kit.Client.SendAsync(Door(new Count(2, "refuse")), ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("count.refused", JsonDocument.Parse(await refused.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, probe.Started);

        // the stream itself is the same as without a writer
        var (_, lines) = await OpenAsync(kit, Door(new Count(1)));
        Assert.Equal(": ready", await FrameAsync(lines));
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
    }

    // ---- the limits of a stream (SVC-01, decision 344) ----

    /// <summary>Opens a stream and waits for its first line, so the place it takes is taken.</summary>
    private static async Task<(HttpResponseMessage Response, StreamReader Lines, CancellationTokenSource Left)> HoldAsync(StartAppKit kit, HttpRequestMessage request)
    {
        var left = new CancellationTokenSource();
        var (response, lines) = await OpenAsync(kit, request, left.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(": ready", await FrameAsync(lines));
        return (response, lines, left);
    }

    private static async Task<string> BodyOfAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_fifth_stream_of_a_person_is_refused_before_any_byte_and_a_place_comes_back_when_one_ends()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        var other = await kit.AddPersonAsync("Test Other", "member");
        var held = new List<(HttpResponseMessage Response, StreamReader Lines, CancellationTokenSource Left)>();
        for (var i = 0; i < 4; i++) held.Add(await HoldAsync(kit, User(new Count(1, "hang"), member)));       // four: the default
        for (var i = 0; i < 60 && Volatile.Read(ref probe.Started) < 4; i++) await Task.Delay(50, TestContext.Current.CancellationToken);      // the ready frame is sent before the producer's first step: on a busy machine it comes a moment later
        Assert.Equal(4, probe.Started);

        var fifth = await kit.Client.SendAsync(User(new Count(1, "hang"), member), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.StatusCode);
        Assert.StartsWith("application/json", fifth.Content.Headers.ContentType!.ToString());                 // an error, not a stream: nothing was written before
        Assert.Contains("too_many", await BodyOfAsync(fifth));
        Assert.DoesNotContain(": ready", await BodyOfAsync(fifth));
        Assert.Equal(4, probe.Started);                                                                       // the fifth never began

        // another person has their own places (the limit is per endpoint and per person)
        var theirs = await HoldAsync(kit, User(new Count(1, "hang"), other));
        theirs.Left.Cancel(); theirs.Response.Dispose();
        // one ends: its place is free again (the server notices a left client in a moment)
        held[0].Left.Cancel();
        held[0].Response.Dispose();
        HttpResponseMessage again;
        var tries = 0;
        do { again = await kit.Client.SendAsync(User(new Count(1, "hang"), member), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken); }
        while (again.StatusCode == HttpStatusCode.TooManyRequests && ++tries < 100 && await Task.Delay(100, TestContext.Current.CancellationToken).ContinueWith(_ => true));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        foreach (var h in held) { h.Left.Cancel(); h.Response.Dispose(); }
        again.Dispose();
    }

    [Fact]
    public async Task A_door_counts_per_key_refuses_in_its_own_shape_and_the_limit_is_the_endpoints_own()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db, AppShape);
        await using var _ = kit;
        HttpRequestMessage Long(string key) { var r = Door(new Count(1, "hang"), key); r.RequestUri = new Uri("/api/feed/long", UriKind.Relative); return r; }

        // MaxOpen = 1 on this endpoint: the second stream of the same key is refused in the door's shape, a second key has its own place
        var first = await HoldAsync(kit, Long(Key));
        var second = await kit.Client.SendAsync(Long(Key), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        var body = JsonDocument.Parse(await BodyOfAsync(second)).RootElement.GetProperty("error");
        Assert.Equal("too_many", body.GetProperty("code").GetString());                                        // the writer of the door shaped it
        Assert.Equal("5", second.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ToString());
        var otherKey = await HoldAsync(kit, Long(OtherKey));
        for (var i = 0; i < 60 && Volatile.Read(ref probe.Started) < 2; i++) await Task.Delay(50, TestContext.Current.CancellationToken);      // the ready frame is sent before the producer's first step: on a busy machine it comes a moment later
        Assert.Equal(2, probe.Started);
        first.Left.Cancel(); otherKey.Left.Cancel();
        first.Response.Dispose(); otherKey.Response.Dispose();

        // the default (four) on the door's other endpoint
        var held = new List<(HttpResponseMessage Response, StreamReader Lines, CancellationTokenSource Left)>();
        for (var i = 0; i < 4; i++) held.Add(await HoldAsync(kit, Door(new Count(1, "hang"))));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await kit.Client.SendAsync(Door(new Count(1, "hang")), TestContext.Current.CancellationToken)).StatusCode);
        foreach (var h in held) { h.Left.Cancel(); h.Response.Dispose(); }
    }

    [Fact]
    public async Task A_stream_that_runs_too_long_ends_with_an_error_event_and_its_producer_is_told_to_stop_at_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        var (response, lines, left) = await HoldAsync(kit, User(new Count(1, "hang"), member, "/api/v1/long"));
        using var __ = left;
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
        string frame;
        do frame = await FrameAsync(lines); while (frame == ": ping");                                          // quiet: heartbeats, until it is a second old
        Assert.StartsWith("event: error\ndata: {\"error\":\"stream.too_long\"", frame);
        Assert.Null(await lines.ReadLineAsync(TestContext.Current.CancellationToken));                       // and nothing after it, no `done`
        // the producer was waiting (mode hang): ending the stream cancelled it, it did not have to wait for the grace time of five seconds
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await LogHasAsync(kit, "error: items=1");
        response.Dispose();

        // a door's stream the same, in the shape of the base (no writer here)
        var door = Door(new Count(1, "hang")); door.RequestUri = new Uri("/api/feed/long", UriKind.Relative);
        var (_, doorLines, doorLeft) = await HoldAsync(kit, door);
        using var ___ = doorLeft;
        Assert.Equal("data: {\"i\":1}", await FrameAsync(doorLines));
        do frame = await FrameAsync(doorLines); while (frame == ": ping");
        Assert.StartsWith("event: error\ndata: {\"error\":\"stream.too_long\"", frame);
    }

    [Fact]
    public async Task Ending_the_session_ends_the_stream_of_a_person_also_while_items_keep_coming()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        // a quiet stream: the session is looked at every heartbeat (100 ms in this test)
        var (response, lines, left) = await HoldAsync(kit, User(new Count(1, "hang"), member));
        using var __ = left;
        Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
        Assert.Equal(": ping", await FrameAsync(lines));                                                      // while the session holds, it only beats
        await db.ExecAsync("delete from sessions where user_id = $1", member.Id);                               // the person signs out (elsewhere)
        string frame;
        do frame = await FrameAsync(lines); while (frame == ": ping");
        Assert.StartsWith("event: error\ndata: {\"error\":\"stream.session_ended\"", frame);
        Assert.Null(await lines.ReadLineAsync(TestContext.Current.CancellationToken));
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        response.Dispose();

        // a busy stream (an item every 40 ms, so the heartbeat never fires) is looked at after its items: it ends before its tenth
        var busyPerson = await kit.AddPersonAsync("Test Busy", "member");
        var (busy, busyLines, busyLeft) = await HoldAsync(kit, User(new Count(10, "busy"), busyPerson));
        using var ___ = busyLeft;
        Assert.Equal("data: {\"i\":1}", await FrameAsync(busyLines));
        await db.ExecAsync("delete from sessions where user_id = $1", busyPerson.Id);
        string last = "";
        for (var f = await FrameAsync(busyLines); f.Length > 0; f = await FrameAsync(busyLines)) last = f;
        Assert.StartsWith("event: error\ndata: {\"error\":\"stream.session_ended\"", last);
        busy.Dispose();
    }

    [Fact]
    public void The_limits_of_a_stream_are_checked_when_the_service_is_declared()
    {
        ApiDoor[] doors = [new("/api/feed", KeyOk, 1024) { Key = KeyOfHeader }];
        var good = ServiceEndpoints.Declared([new UserLong(new Probe(), new HttpContextAccessor()), new DoorLong(new Probe(), new HttpContextAccessor())], doors);
        Assert.Equal(2, good.Count);
        Assert.Contains("MaxOpen is 1 to 1000", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new NoPlaces()], doors)).Message);
        Assert.Contains("MaxSeconds is 1 to 86400", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new NoTime()], doors)).Message);
        Assert.Contains("belong to Stream = true", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new LimitWithoutStream()], doors)).Message);
        Assert.Equal(4, ServiceEndpointAttribute.DefaultMaxOpen);
        Assert.Equal(600, ServiceEndpointAttribute.DefaultMaxSeconds);
    }

    [ServiceEndpoint("GET", "/api/feed/noplaces", Stream = true, MaxOpen = 0)]
    private sealed class NoPlaces : Service<None, EventStream<Tick>>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<None> c) => ValueTask.FromResult<Result<EventStream<Tick>>>(Error.NotFound());
    }

    [ServiceEndpoint("GET", "/api/feed/notime", Stream = true, MaxSeconds = 0)]
    private sealed class NoTime : Service<None, EventStream<Tick>>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<None> c) => ValueTask.FromResult<Result<EventStream<Tick>>>(Error.NotFound());
    }

    [ServiceEndpoint("GET", "/api/feed/nostream", MaxOpen = 2)]
    private sealed class LimitWithoutStream : Service<None, string>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>("x");
    }

    [Fact]
    public async Task A_door_with_a_stream_must_name_its_key_and_a_varied_header_cannot_dodge_the_count()
    {
        // M1: the start stops for a door with a stream and no Key; nothing is guessed from a header
        var keyless = new ApiDoor("/api/feed", KeyOk, 1024);
        Assert.Contains("must set ApiDoor.Key", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new DoorCount(new Probe(), new HttpContextAccessor())], [keyless])).Message);
        // a door without a stream needs none
        Assert.Empty(ServiceEndpoints.Declared([], [keyless]));

        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db, key: _ => "the-one-key");                       // the check accepts two spellings of the header, the door says it is one key
        await using var _ = kit;
        HttpRequestMessage Long(string authorization) { var r = Door(new Count(1, "hang"), authorization); r.RequestUri = new Uri("/api/feed/long", UriKind.Relative); return r; }
        var first = await HoldAsync(kit, Long(Key));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await kit.Client.SendAsync(Long(OtherKey), TestContext.Current.CancellationToken)).StatusCode);
        first.Left.Cancel(); first.Response.Dispose();

        // a door whose Key says nothing for a request (or throws) lets no stream start, and nothing ran
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var (kit2, probe2) = await StartAsync(db2, key: _ => null);
        await using var __ = kit2;
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit2.Client.SendAsync(Door(new Count(1, "hang")), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(0, probe2.Started);
        Assert.Equal(1, probe.Started);
    }

    [Fact]
    public async Task A_place_comes_back_only_when_the_producer_has_really_ended_not_after_the_grace_time()
    {
        var grace = EventStreamWriter.Grace;
        EventStreamWriter.Grace = TimeSpan.FromMilliseconds(200);
        try
        {
            await using var db = await TestDb.CreateAsync(migrate: false);
            var (kit, probe) = await StartAsync(db);
            await using var _ = kit;
            var member = await kit.AddPersonAsync("Test Person", "member");
            var (response, lines, left) = await HoldAsync(kit, User(new Count(2, "deaf"), member, "/api/v1/one"));        // MaxOpen = 1; the producer ignores the token for 2.5 s
            using var __ = left;
            Assert.Equal("data: {\"i\":1}", await FrameAsync(lines));
            left.Cancel(); response.Dispose();
            await Task.Delay(900, TestContext.Current.CancellationToken);                                            // the grace time (200 ms) is long over, the producer is still deaf
            var early = await kit.Client.SendAsync(User(new Count(1, "hang"), member, "/api/v1/one"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.TooManyRequests, early.StatusCode);
            // when the producer is over the place is free
            await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            HttpResponseMessage later;
            var tries = 0;
            do { later = await kit.Client.SendAsync(User(new Count(1, "hang"), member, "/api/v1/one"), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken); }
            while (later.StatusCode == HttpStatusCode.TooManyRequests && ++tries < 50 && await Task.Delay(100, TestContext.Current.CancellationToken).ContinueWith(_ => true));
            Assert.Equal(HttpStatusCode.OK, later.StatusCode);
            later.Dispose();
        }
        finally { EventStreamWriter.Grace = grace; }
    }

    [Fact]
    public async Task A_client_that_stops_reading_cannot_hold_a_stream_past_its_longest_life()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, probe) = await StartAsync(db);
        await using var _ = kit;
        var member = await kit.AddPersonAsync("Test Person", "member");
        // items of 300 KB and a reader that never reads: the write blocks (the pipe is full); MaxSeconds = 1 ends the stream anyway
        var left = new CancellationTokenSource();
        var (response, _) = await OpenAsync(kit, User(new Count(10, "big"), member, "/api/v1/long"), left.Token);
        using var __ = response;
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);       // the producer was told to stop: the stream ended by itself
        await LogHasAsync(kit, "Stream /api/v1/long ");
        Assert.DoesNotContain("Stream /api/v1/long done", kit.Logs.All);                                          // it did not get to write all ten items: a blocked write was cut off
        left.Cancel();
    }

    private sealed class WrongOutput : Service<None, string>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>("x");
    }

    [Fact]
    public void A_stream_is_declared_only_for_an_execute_service_of_a_person_or_a_door_with_an_event_stream_as_its_output()
    {
        ApiDoor[] doors = [new("/api/feed", KeyOk, 1024) { Key = KeyOfHeader }];
        var probe = new Probe();
        var accessor = new HttpContextAccessor();
        var good = ServiceEndpoints.Declared([new DoorCount(probe, accessor), new UserCount(probe, accessor)], [.. doors, new("/api/other", KeyOk, 1)]);
        // UserCount lies outside every door: fine; DoorCount lies under /api/feed
        Assert.All(good, d => { Assert.True(d.Stream); Assert.Equal(Op.Execute, d.Op); });
        Assert.Contains("Stream = true", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new WrongStream()], doors)).Message);
        Assert.Contains("declared with Stream = true", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new NotDeclaredStream()], doors)).Message);
        Assert.Contains("Execute service", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new ReadingStream()], doors)).Message);
        Assert.Contains("not Public", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared([new PublicStream()], doors)).Message);
    }

    [ServiceEndpoint("GET", "/api/feed/wrong", Stream = true)]
    private sealed class WrongStream : Service<None, string>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>("x");
    }

    [ServiceEndpoint("GET", "/api/feed/notdeclared")]
    private sealed class NotDeclaredStream : Service<None, EventStream<Tick>>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);
        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<None> c) => ValueTask.FromResult<Result<EventStream<Tick>>>(Error.NotFound());
    }

    [ServiceEndpoint("GET", "/api/feed/reading", Stream = true)]
    private sealed class ReadingStream : Service<None, EventStream<Tick>>
    {
        public override ServiceInfo Info => ServiceInfo.Door(Op.Read);
        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<None> c) => ValueTask.FromResult<Result<EventStream<Tick>>>(Error.NotFound());
    }

    [ServiceEndpoint("GET", "/api/public-stream", Stream = true)]
    private sealed class PublicStream : Service<None, EventStream<Tick>>
    {
        public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);
        protected override ValueTask<Result<EventStream<Tick>>> Run(Call<None> c) => ValueTask.FromResult<Result<EventStream<Tick>>>(Error.NotFound());
    }

    [Fact]
    public void An_item_that_is_already_an_event_is_written_with_its_name_and_a_line_break_in_data_cannot_end_the_event()
    {
        Assert.Equal("event: start\ndata: {\"a\":1}\n\n", EventStreamWriter.FrameOf(new SseEvent("start", "{\"a\":1}")));
        Assert.Equal("data: one\ndata: two\n\n", EventStreamWriter.FrameOf(new SseEvent(null, "one\r\ntwo")));
        Assert.Throws<InvalidOperationException>(() => EventStreamWriter.FrameOf(new SseEvent("bad\nname", "x")));
    }
}
