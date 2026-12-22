using System.Net;
using Base.Accounts;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The real icons of other apps on the desk's tiles (decision 414, SEC-02): the door needs a session, an unknown id is a 404, a good PNG of the app is passed on as it is, and everything else (not a PNG, a redirect, too much, a wrong size) is
/// replaced by a picture the base draws, so foreign bytes never reach the browser. A fetch is made once per window.
/// </summary>
public class DeskIconTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A PNG head the check reads: signature, the IHDR chunk with the size, some more bytes.</summary>
    private static byte[] Png(uint side = 192)
    {
        var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        foreach (var v in new[] { side, side }) b.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        b.AddRange(Enumerable.Range(0, 100).Select(i => (byte)i));
        return [.. b];
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls;
        public Uri? Last;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Last = request.RequestUri;
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Ok(byte[] bytes, string type = "image/png") => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { { "Content-Type", type } } } };

    private static async Task<(StartAppKit Kit, TestPerson Who)> StartAsync(TestDb db, Handler handler)
    {
        var kit = await StartAppKit.StartAsync(db,
            options: o => o with { Desk = new DeskOptions { AppIcons = id => id == "todo" ? new ForeignAppIcon("http://todo.example:8080", "check", 218) : null }, Connect = StartAppHost.ConnectDemo },
            configure: b => b.Services.AddSingleton(new DeskIconHttp(new HttpClient(handler))));
        return (kit, await kit.AddPersonAsync("Test Member", "member", "en"));
    }

    private static async Task<(HttpResponseMessage Response, byte[] Body)> GetAsync(StartAppKit kit, TestPerson? who, string id)
    {
        var response = await kit.Client.SendAsync(kit.Get(DeskPaths.Icon(id), who?.Token), Ct);
        return (response, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Without_a_session_the_door_refuses_and_an_unknown_app_is_a_404()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var handler = new Handler(_ => Ok(Png()));
        var (kit, who) = await StartAsync(db, handler);
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(kit, null, "todo")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(kit, who, "unknown")).Response.StatusCode);
        Assert.Equal(0, handler.Calls);                                                    // nothing was asked of an app for a stranger or an unknown id
        Assert.Throws<ArgumentException>(() => DeskPaths.Icon("../x"));
    }

    [Fact]
    public async Task A_good_png_of_the_app_is_passed_on_byte_equal_with_strict_headers_and_asked_once_per_window()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var png = Png();
        var handler = new Handler(_ => Ok(png));
        var (kit, who) = await StartAsync(db, handler);
        await using var _ = kit;
        var (response, body) = await GetAsync(kit, who, "todo");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(png, body);
        Assert.Equal("http://todo.example:8080/icon-192.png", handler.Last!.ToString());
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(response.Headers.CacheControl!.Private);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.CacheControl.MaxAge);
        await GetAsync(kit, who, "todo");
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("redirect")]
    [InlineData("big")]
    [InlineData("tiny")]
    public async Task Whatever_is_not_a_small_png_is_replaced_by_the_picture_the_base_draws_and_a_failure_is_not_asked_again(string kind)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var foreign = kind switch { "svg" => "<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"u8.ToArray(), "big" => [.. Png(), .. new byte[DeskIcons.MaxBytes]], "tiny" => Png(8), _ => Png() };
        var handler = new Handler(_ => kind == "redirect"
            ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://elsewhere.example/icon.png") } }
            : Ok(foreign, kind == "svg" ? "image/svg+xml" : "image/png"));
        var (kit, who) = await StartAsync(db, handler);
        await using var _ = kit;
        var (response, body) = await GetAsync(kit, who, "todo");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));        // drawn here: a PNG
        Assert.NotEqual(foreign, body);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(kit, who, "todo")).Response.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    private static HttpResponseMessage Json(string json) => Ok(System.Text.Encoding.UTF8.GetBytes(json), "application/manifest+json");

    [Theory]
    [InlineData("{\"base_symbol\":\"check\"}", "check")]
    [InlineData("{\"name\":\"x\",\"base_symbol\":\"calendar\",\"icons\":[]}", "calendar")]
    [InlineData("{\"base_symbol\":\"no-such-symbol\"}", null)]
    [InlineData("{\"base_symbol\":\"\\\"><script>alert(1)</script>\"}", null)]
    [InlineData("{\"base_symbol\":\"javascript:alert(1)\"}", null)]
    [InlineData("{\"base_symbol\":\"Check\"}", null)]
    [InlineData("{\"base_symbol\":5}", null)]
    [InlineData("{\"base_symbol\":[\"check\"]}", null)]
    [InlineData("[\"check\"]", null)]
    [InlineData("<html>check</html>", null)]
    [InlineData("", null)]
    public async Task The_manifest_symbol_is_taken_only_when_it_is_a_known_name_in_small_json(string body, string? expected)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var handler = new Handler(r => Json(body));
        var icons = new DeskIcons(id => new ForeignAppIcon("http://todo.example:8080"), new DeskIconHttp(new HttpClient(handler)), TimeProvider.System);
        Assert.Equal(expected, await icons.SymbolAsync("todo", Ct));
        Assert.Equal("http://todo.example:8080/manifest.webmanifest", handler.Last!.ToString());
    }

    [Theory]
    [InlineData("{\"base_dock\":true}", true)]
    [InlineData("{\"name\":\"x\",\"base_dock\":true,\"base_symbol\":\"check\"}", true)]
    [InlineData("{\"base_dock\":false}", false)]
    [InlineData("{\"base_dock\":\"true\"}", false)]
    [InlineData("{\"base_dock\":1}", false)]
    [InlineData("{\"base_dock\":{\"a\":true}}", false)]
    [InlineData("{\"base_dock\":[true]}", false)]
    [InlineData("{\"base_dock\":null}", false)]
    [InlineData("{\"other\":true}", false)]
    [InlineData("[true]", false)]
    [InlineData("true", false)]
    [InlineData("<html>base_dock</html>", false)]
    [InlineData("", false)]
    public void The_manifest_dock_opt_in_is_the_boolean_true_and_nothing_else(string body, bool expected)
    {
        Assert.Equal(expected, DeskIcons.ParseDock(System.Text.Encoding.UTF8.GetBytes(body)));
        Assert.False(DeskIcons.ParseDock(System.Text.Encoding.UTF8.GetBytes("{\"base_dock\":true,\"pad\":\"" + new string('x', DeskIcons.MaxManifestBytes) + "\"}")));       // a big body is none
    }

    [Fact]
    public async Task The_dock_opt_in_comes_from_the_same_cache_as_the_symbol_and_follows_the_last_manifest()
    {
        var body = "{\"base_dock\":true}";
        var handler = new Handler(_ => Json(body));
        var time = new FakeTime();
        var icons = new DeskIcons(id => id == "remote" ? new ForeignAppIcon("http://remote.example:8080", "monitor") : null, new DeskIconHttp(new HttpClient(handler)), time);
        AppEntry A(string id) => new(id, id, "/icon.svg", "/");
        Assert.False(icons.Fill([A("remote")])[0].Dock);                                 // not known yet: never waits
        await icons.SymbolAsync("remote", Ct);
        var filled = icons.Fill([A("remote"), A("local")]);
        Assert.True(filled[0].Dock);
        Assert.Equal("monitor", filled[0].Symbol);                                        // the host's symbol still wins
        Assert.False(filled[1].Dock);                                                     // not a foreign app
        Assert.True(icons.Dock("remote"));
        // the app takes the opt-in back: the next manifest (after the cache time) turns it off
        body = "{\"name\":\"x\"}";
        time.Advance(DeskIcons.GoodFor + TimeSpan.FromMinutes(1));
        await icons.SymbolAsync("remote", Ct);
        Assert.False(icons.Dock("remote"));
    }

    [Fact]
    public async Task A_manifest_that_was_read_answers_for_the_full_time_even_without_symbol_and_dock_and_listings_start_no_new_fetch()
    {
        var handler = new Handler(_ => Json("{\"name\":\"x\"}"));
        var time = new FakeTime();
        var icons = new DeskIcons(id => id == "remote" ? new ForeignAppIcon("http://remote.example:8080", null) : null, new DeskIconHttp(new HttpClient(handler)), time);
        AppEntry A(string id) => new(id, id, "/icon.svg", "/");
        await icons.SymbolAsync("remote", Ct);
        var before = handler.Calls;
        time.Advance(FailedFor() + TimeSpan.FromMinutes(1));          // past the short time of a failed fetch
        for (var i = 0; i < 20; i++) icons.Fill([A("remote")]);
        await Task.Delay(100, Ct);
        Assert.Equal(before, handler.Calls);
        time.Advance(DeskIcons.GoodFor);                                // the 6 h refresh stays
        icons.Fill([A("remote")]);
        await Task.Delay(200, Ct);
        Assert.True(handler.Calls > before);
    }

    private static TimeSpan FailedFor() => DeskIcons.FailedFor;

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    [Theory]
    [InlineData("big")]
    [InlineData("redirect")]
    [InlineData("error")]
    public async Task A_big_or_redirected_or_failed_manifest_gives_no_symbol_and_is_not_asked_again_at_once(string kind)
    {
        var handler = new Handler(_ => kind switch
        {
            "big" => Json("{\"base_symbol\":\"check\",\"pad\":\"" + new string('x', DeskIcons.MaxManifestBytes) + "\"}"),
            "redirect" => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://elsewhere.example/manifest.webmanifest") } },
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        });
        var icons = new DeskIcons(id => new ForeignAppIcon("http://todo.example:8080"), new DeskIconHttp(new HttpClient(handler)), TimeProvider.System);
        Assert.Null(await icons.SymbolAsync("todo", Ct));
        Assert.Null(await icons.SymbolAsync("todo", Ct));
        Assert.Equal(1, handler.Calls);                                     // a failure is kept for ten minutes
        Assert.Null(DeskIcons.ParseSymbol("{\"base_symbol\":\"check\"}"u8.ToArray().Concat(new byte[DeskIcons.MaxManifestBytes]).ToArray()));
    }

    [Fact]
    public async Task The_desk_fills_a_missing_symbol_from_the_host_then_the_manifest_and_never_waits()
    {
        var gate = new TaskCompletionSource();
        var handler = new Handler(_ => { gate.Task.Wait(); return Json("{\"base_symbol\":\"bell\"}"); });
        ForeignAppIcon? Known(string id) => id switch { "todo" => new("http://todo.example:8080", "check"), "files" => new("http://files.example:8080", "not-a-symbol"), "own" => new("http://own.example:8080", null), _ => null };
        var icons = new DeskIcons(Known, new DeskIconHttp(new HttpClient(handler)), TimeProvider.System);
        AppEntry A(string id, string? symbol = null) => new(id, id, "/icon.svg", "/", Symbol: symbol);
        var first = icons.Fill([A("todo"), A("files"), A("local"), A("own", "star")]);
        Assert.Equal("check", first[0].Symbol);                              // the host's icon first
        Assert.Null(first[1].Symbol);                                        // an unknown host icon: the manifest is asked in the background, the letter this time
        Assert.Null(first[2].Symbol);                                        // not a foreign app: left alone
        Assert.Equal("star", first[3].Symbol);                               // an app's own symbol stays
        icons.Fill([A("files")]);                                            // one fetch at a time
        gate.SetResult();
        Assert.Equal("bell", await icons.SymbolAsync("files", Ct));
        Assert.Equal("bell", icons.Fill([A("files")])[0].Symbol);            // now from the cache
        Assert.InRange(handler.Calls, 1, 3);                                 // one manifest per foreign app (the symbol and the dock opt-in come from the same file), never two for one app
    }

    [Fact]
    public async Task The_base_fills_the_symbol_of_a_foreign_app_itself_the_host_calls_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var kit = await StartAppKit.StartAsync(db,
            options: o => o with
            {
                Desk = new DeskOptions { Apps = _ => [new AppEntry("files", "Files", DeskPaths.Icon("files"), "https://files.example.com/")], AppIcons = id => id == "files" ? new ForeignAppIcon("http://files.example:8080", "bell") : null },
                Connect = StartAppHost.ConnectDemo,
            },
            configure: b => b.Services.AddSingleton(new DeskIconHttp(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))))));
        await using var _ = kit;
        var who = await kit.AddPersonAsync("Test Member", "member", "en");
        var req = kit.Get("/desk/search?q=files", who.Token);
        req.Headers.Add("Accept", "text/html");
        var html = await StartAppKit.Html(await kit.Client.SendAsync(req, Ct));
        Assert.Contains("https://files.example.com/", html);
        Assert.Contains("#bell\"", html);                                  // the host's symbol, on the row of the app
        Assert.DoesNotContain("<img", html[html.IndexOf("search-group", StringComparison.Ordinal)..]);
    }

    private sealed class StallingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_body_that_stalls_ends_at_the_deadline_and_frees_the_gate()
    {
        var stall = true;
        var handler = new Handler(_ => stall ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) } : Json("{\"base_symbol\":\"check\"}"));
        var icons = new DeskIcons(_ => new ForeignAppIcon("http://todo.example:8080"), new DeskIconHttp(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }), TimeProvider.System);
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await icons.SymbolAsync("todo", Ct));
        Assert.True(started.Elapsed < DeskIcons.Deadline + TimeSpan.FromSeconds(3), "the fetch ended at the deadline");
        // the gate is free again: a background refresh can start (it is stale-free for ten minutes, so use a second id with a fast answer)
        stall = false;
        var other = new DeskIcons(_ => new ForeignAppIcon("http://todo.example:8080"), new DeskIconHttp(new HttpClient(handler)), TimeProvider.System);
        Assert.Equal("check", await other.SymbolAsync("todo", Ct));
        Assert.Null(icons.Symbol("todo"));                                  // still failed and kept for ten minutes: no second fetch, no hang
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_good_symbol_for_a_shorter_time()
    {
        var clock = new Base.Core.ManualTime(DateTimeOffset.UnixEpoch);
        var good = true;
        var handler = new Handler(_ => good ? Json("{\"base_symbol\":\"check\"}") : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var icons = new DeskIcons(_ => new ForeignAppIcon("http://todo.example:8080"), new DeskIconHttp(new HttpClient(handler)), clock);
        Assert.Equal("check", await icons.SymbolAsync("todo", Ct));
        good = false;
        clock.Advance(DeskIcons.GoodFor + TimeSpan.FromSeconds(1));
        Assert.Equal("check", await icons.SymbolAsync("todo", Ct));        // the refresh failed, the old symbol stays
        Assert.Equal(2, handler.Calls);
        clock.Advance(DeskIcons.FailedFor - TimeSpan.FromSeconds(1));
        Assert.Equal("check", await icons.SymbolAsync("todo", Ct));
        Assert.Equal(2, handler.Calls);                                     // and is not asked again before the short time ends
    }
}

