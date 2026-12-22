using System.Net;
using Base.Ui;
using Base.Web;
using Base.Web.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The guarded file answer of a raw door (decision 586, SEC-03): the permission is checked before any byte, the headers are the strict ones, a drawing or a page is never inline outside a sandbox, and a stream is not held in memory.
/// </summary>
public class FileAnswerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The policy of every file answer (the writer all of them share): nothing allowed, sandboxed, and nobody may frame it when the app has no hub.</summary>
    private const string Sandboxed = "default-src 'none'; style-src 'unsafe-inline'; sandbox; frame-ancestors 'none'";

    private static readonly RawDoor[] Doors = [new("GET", "/answers/{what}", DoorProof.Session), new("POST", "/answers/post", DoorProof.Session), new("GET", "/named", DoorProof.Session)];

    public static int PageLoads;
    private static CountingStream? LastStream;

    /// <summary>A page that answers a GET with a file from its load, and a post with a file as its result (decision 586).</summary>
    [Page("/probe-file", "items.read")]
    public sealed class ProbeFile : Page
    {
        public override ValueTask Load(PageContext c)
        {
            Interlocked.Increment(ref PageLoads);
            var mode = c.Query("mode");
            if (mode is "fail" or "redirect")
            {
                // a page that made its answer and then changed its mind: the failure or the redirect wins and the stream of the answer must still be closed
                LastStream = new CountingStream(10);
                c.File(FileAnswer.Stream(LastStream, "application/zip", "x.zip"));
                if (mode == "fail") c.Fail(Base.Core.Error.NotFound()); else c.Redirect("/");
                return ValueTask.CompletedTask;
            }
            c.File(FileAnswer.Bytes("a,b\n1,2\n"u8.ToArray(), "text/csv", "Übersicht.csv"));
            return ValueTask.CompletedTask;
        }

        public override ValueTask<PageResult> Post(PageContext c, FormData form)
        {
            if (form.Get("mode") == "fail")
            {
                LastStream = new CountingStream(10);
                c.Fail(Base.Core.Error.NotFound());                                           // the failure wins over the file the page returns
                return ValueTask.FromResult(PageResult.File(FileAnswer.Stream(LastStream, "application/zip", "x.zip")));
            }
            return ValueTask.FromResult(PageResult.File(FileAnswer.Stream(new MemoryStream("zip"u8.ToArray()), "application/zip", "export.zip")));
        }

        public override void Define(PageBody page) => page.Title("settings.title");
    }

    /// <summary>A stream that makes zero bytes and counts: the largest piece anybody asked for, how many bytes were read and whether it was closed.</summary>
    private sealed class CountingStream(long length) : Stream
    {
        public long Total, MaxAsk;
        public bool Closed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("asynchronous only");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            MaxAsk = Math.Max(MaxAsk, buffer.Length);
            var n = (int)Math.Min(buffer.Length, length - Total);
            buffer.Span[..n].Clear();
            Total += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Guest, Probe Probe)> StartAsync(TestDb db, bool embeddable = false)
    {
        var probe = new Probe();
        var kit = await StartAppKit.StartAsync(db, options: o => o with { RawDoors = Doors, Embeddable = embeddable }, map: app =>
        {
            app.MapPages(t => t == typeof(ProbeFile), typeof(FileAnswerTests).Assembly);
            app.MapGet("/named", (Func<HttpContext, Task<IResult>>)(ctx => FileAnswer.GuardedAsync(ctx, "items.read", (_, _) =>
                Task.FromResult<Base.Core.Result<FileAnswer>>(FileAnswer.Bytes("x"u8.ToArray(), "text/plain", ctx.Request.Query["name"].ToString())))));
            app.MapGet("/answers/{what}", (HttpContext ctx, string what) => FileAnswer.GuardedAsync(ctx, "items.read", (scope, caller) =>
            {
                probe.Made++;
                return Task.FromResult<Base.Core.Result<FileAnswer>>(what switch
                {
                    "bytes" => FileAnswer.Bytes("hello"u8.ToArray(), "text/plain", "Bericht Übersicht.txt"),
                    "inline" => FileAnswer.Bytes([1, 2, 3], "image/png"),
                    "svg" => FileAnswer.Bytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "image/svg+xml"),
                    "svg-download" => FileAnswer.Bytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "image/svg+xml", "cover.svg"),
                    "html" => FileAnswer.Bytes("<script>alert(1)</script>"u8.ToArray(), "text/html"),
                    "pdf" => FileAnswer.Bytes("%PDF-1.4"u8.ToArray(), "application/pdf"),
                    "big" => FileAnswer.Stream(probe.Stream = new CountingStream(100L * 1024 * 1024), "application/zip", "export.zip", 100L * 1024 * 1024),
                    "missing" => Base.Core.Error.NotFound(),
                    _ => Base.Core.Error.NotFound(),
                });
            })).ExcludeFromDescription();
            app.MapPost("/answers/post", (Func<HttpContext, Task<IResult>>)(ctx => FileAnswer.GuardedAsync(ctx, "items.read", (_, _) => Task.FromResult<Base.Core.Result<FileAnswer>>(FileAnswer.Bytes([1], "image/png")))));
        });
        return (kit, await kit.AddPersonAsync("Test Member", "member"), await kit.AddPersonAsync("Test Guest", "guest"), probe);
    }

    private sealed class Probe
    {
        public int Made;
        public CountingStream? Stream;
    }

    [Fact]
    public async Task A_download_has_the_strict_headers_and_the_name_encoded_for_http()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/answers/bytes", member.Token), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("hello", await response.Content.ReadAsStringAsync(Ct));
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Sandboxed, response.Headers.GetValues("Content-Security-Policy").Single());
        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal("Bericht Übersicht.txt", disposition.FileNameStar);                   // RFC 6266 filename*, the name is not ASCII
        Assert.Contains("filename*=UTF-8''", string.Join(' ', response.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal(5, response.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task Without_a_name_the_answer_is_inline_and_a_name_makes_it_an_attachment()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var picture = await kit.Client.SendAsync(kit.Get("/answers/inline", member.Token), Ct);
        Assert.Equal("inline", picture.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("image/png", picture.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", picture.Headers.GetValues("X-Content-Type-Options").Single());
        var pdf = await kit.Client.SendAsync(kit.Get("/answers/pdf", member.Token), Ct);
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", pdf.Headers.GetValues("Content-Security-Policy").Single());      // the viewer cannot draw in a sandbox
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("html")]
    [InlineData("svg-download")]
    public async Task A_drawing_or_a_page_is_never_served_without_the_sandbox(string what)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/answers/" + what, member.Token), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Sandboxed, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(what == "svg-download" ? "attachment" : "inline", response.Content.Headers.ContentDisposition!.DispositionType);
    }

    [Fact]
    public async Task A_person_without_the_permission_gets_a_403_and_the_app_code_never_runs()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, guest, probe) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/answers/big", guest.Token), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(Ct);
        Assert.True(body.Length < 100_000);                                                // the error page, not 100 MB
        Assert.Equal(0, probe.Made);                                                       // nothing was looked up, opened or read
        Assert.Null(probe.Stream);
        Assert.DoesNotContain("application/zip", response.Content.Headers.ContentType?.ToString() ?? "");
        Assert.False(response.Content.Headers.Contains("Content-Disposition"));
    }

    [Fact]
    public async Task Nobody_is_a_401_and_an_error_of_the_app_code_is_written_without_file_bytes()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, probe) = await StartAsync(db);
        await using var _ = kit;
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(kit.Get("/answers/bytes"), Ct)).StatusCode);
        Assert.Equal(0, probe.Made);
        var missing = await kit.Client.SendAsync(kit.Get("/answers/missing", member.Token), Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.False(missing.Content.Headers.Contains("Content-Disposition"));
    }

    [Fact]
    public async Task Only_a_read_is_answered()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, probe) = await StartAsync(db);
        await using var _ = kit;
        var request = new HttpRequestMessage(HttpMethod.Post, "/answers/post") { Content = new StringContent("") };
        request.Headers.Add("Cookie", StartAppKit.Cookie + "=" + member.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(request, Ct)).StatusCode);
        Assert.Equal(0, probe.Made);
    }

    [Fact]
    public async Task A_stream_of_100_MB_is_sent_in_small_pieces_with_its_length_and_closed()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, probe) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/answers/big", member.Token), HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100L * 1024 * 1024, response.Content.Headers.ContentLength);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        long received = 0;
        await using (var body = await response.Content.ReadAsStreamAsync(Ct))
        {
            var buffer = new byte[256 * 1024];
            int n;
            while ((n = await body.ReadAsync(buffer, Ct)) > 0) received += n;
        }
        Assert.Equal(100L * 1024 * 1024, received);
        Assert.Equal(received, probe.Stream!.Total);
        Assert.True(probe.Stream.MaxAsk <= 1024 * 1024, "the answer asked the stream for " + probe.Stream.MaxAsk + " bytes at once");      // never the whole file
        Assert.True(probe.Stream.Closed);
    }

    [Fact]
    public void A_wrong_content_type_is_a_mistake_of_the_code()
    {
        Assert.Throws<ArgumentException>(() => FileAnswer.Bytes([1], "text/html; charset=utf-8"));
        Assert.Throws<ArgumentException>(() => FileAnswer.Bytes([1], "html"));
        Assert.Throws<ArgumentException>(() => FileAnswer.Bytes([1], "a/b\r\nSet-Cookie: x=1"));
    }

    [Fact]
    public async Task A_page_answers_a_file_from_its_load_and_from_a_post_behind_its_own_guard_with_the_same_headers()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, guest, _) = await StartAsync(db);
        await using var _ = kit;
        PageLoads = 0;

        var get = await kit.Client.SendAsync(kit.Get("/probe-file", member.Token), Ct);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("a,b\n1,2\n", await get.Content.ReadAsStringAsync(Ct));
        Assert.True(get.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("nosniff", get.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Sandboxed, get.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("attachment", get.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("Übersicht.csv", get.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal("text/csv; charset=utf-8", get.Content.Headers.ContentType!.ToString());
        Assert.Equal(1, PageLoads);

        var post = await kit.SendFormAsync("/probe-file", member);
        Assert.Equal(HttpStatusCode.OK, post.Response.StatusCode);
        Assert.Equal("zip", post.Html);
        Assert.Equal("attachment", post.Response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("application/zip", post.Response.Content.Headers.ContentType!.MediaType);

        // the page's own guard comes first: no permission is a 403, nobody is sent to sign in, and the load never ran
        PageLoads = 0;
        var refused = await kit.Client.SendAsync(kit.Get("/probe-file", guest.Token), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(refused.Content.Headers.Contains("Content-Disposition"));
        var nobody = await kit.Client.SendAsync(kit.Get("/probe-file"), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, nobody.StatusCode);
        Assert.Equal(0, PageLoads);
    }
    // ---- the shared writer, names, leaks ----

    [Fact]
    public async Task In_an_embeddable_app_with_a_hub_an_inline_answer_is_framed_by_the_hub_alone_and_a_stored_file_agrees()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db, embeddable: true);
        await using var _ = kit;
        await kit.App.Services.GetRequiredService<HubSettingsStore>().SaveAsync("https://hub.example", "client-id", "a-made-up-secret", true, Ct);

        foreach (var what in new[] { "inline", "svg", "html" })
        {
            var response = await kit.Client.SendAsync(kit.Get("/answers/" + what, member.Token), Ct);
            var csp = response.Headers.GetValues("Content-Security-Policy").Single();
            Assert.EndsWith("frame-ancestors https://hub.example", csp);
            Assert.Contains("sandbox", csp);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(csp, "frame-ancestors"));      // one list of ancestors: the hub's, and nobody else
            Assert.False(response.Headers.Contains("X-Frame-Options"), what);
        }
        // the same app without a connected hub: nobody frames it
        await kit.App.Services.GetRequiredService<HubSettingsStore>().ClearAsync(Ct);
        var alone = await kit.Client.SendAsync(kit.Get("/answers/inline", member.Token), Ct);
        Assert.Equal(Sandboxed, alone.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("a\"b.txt")]
    [InlineData("a\r\nX-Evil: 1.txt")]
    [InlineData("a;b.txt")]
    [InlineData("../../etc/passwd")]
    [InlineData("Übersicht ü.txt")]
    public async Task A_download_name_cannot_break_the_header_or_name_a_path(string name)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;
        var response = await kit.Client.SendAsync(kit.Get("/named?name=" + Uri.EscapeDataString(name), member.Token), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = Assert.Single(response.Content.Headers.GetValues("Content-Disposition"));
        Assert.DoesNotContain('\r', raw);
        Assert.DoesNotContain('\n', raw);
        Assert.False(response.Headers.Contains("X-Evil"));
        Assert.DoesNotContain("../", raw);
        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal(FileNames.Clean(name), disposition.FileNameStar ?? disposition.FileName!.Trim('"'));      // what the base keeps as a name, and nothing else
        Assert.DoesNotContain("/", FileNames.Clean(name));
    }

    /// <summary>A stream that gives a few bytes and then waits for the person to go away.</summary>
    private sealed class WaitingStream : Stream
    {
        private bool _first = true;
        public bool Closed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_first) { _first = false; buffer.Span[..10].Clear(); return 10; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    [Fact]
    public async Task A_person_who_goes_away_in_the_middle_closes_the_stream_and_so_does_an_answer_that_was_never_written()
    {
        using var gone = new CancellationTokenSource();
        var waiting = new WaitingStream();
        var ctx = new DefaultHttpContext { RequestAborted = gone.Token };
        ctx.Request.Method = "GET";
        ctx.Response.Body = new MemoryStream();
        var answering = FileAnswer.Stream(waiting, "application/zip", "x.zip").ExecuteAsync(ctx);
        gone.CancelAfter(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answering);
        Assert.True(waiting.Closed);
        Assert.Equal(10, ctx.Response.Body.Length);                                          // what was sent before the person left

        var unused = new WaitingStream();
        var never = FileAnswer.Stream(unused, "application/zip");
        await never.DisposeAsync();
        await never.DisposeAsync();                                                          // once is enough, twice does no harm
        Assert.True(unused.Closed);

        var refused = new WaitingStream();
        Assert.Throws<ArgumentException>(() => FileAnswer.Stream(refused, "not a type"));      // a wrong type is a mistake of the code, and the stream is still closed
        Assert.True(refused.Closed);
    }

    [Fact]
    public async Task A_file_a_page_made_is_closed_when_a_failure_or_a_redirect_wins()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _, _) = await StartAsync(db);
        await using var _ = kit;

        var failed = await kit.Client.SendAsync(kit.Get("/probe-file?mode=fail", member.Token), Ct);
        Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
        Assert.False(failed.Content.Headers.Contains("Content-Disposition"));
        Assert.True(LastStream!.Closed);

        var redirected = await kit.Client.SendAsync(kit.Get("/probe-file?mode=redirect", member.Token), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, redirected.StatusCode);
        Assert.True(LastStream!.Closed);

        var post = await kit.SendFormAsync("/probe-file", member, ("mode", "fail"));
        Assert.Equal(HttpStatusCode.NotFound, post.Response.StatusCode);
        Assert.True(LastStream!.Closed);
    }
}
