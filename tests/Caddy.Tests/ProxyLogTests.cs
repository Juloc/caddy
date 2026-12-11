using System.Text;
using Base.Web;
using Caddy.Proxy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The proxy's own log (TEST-01, pure logic and a temporary folder): the groups of a line, the bounded ring, the last certificate attempt per name, and the reader over a file that grows and rolls. Lines are samples of what Caddy writes.</summary>
public sealed class ProxyLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "proxylog-" + Guid.NewGuid().ToString("N"));
    public ProxyLogTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-11T20:00:00Z");

    // what Caddy writes (field order and names as Caddy has them; the names are made up)
    private const string Obtaining = """{"level":"info","ts":1796000000.5,"logger":"tls.obtain","msg":"obtaining certificate","identifier":"app.example.com"}""";
    private const string Obtained = """{"level":"info","ts":1796000010.25,"logger":"tls.obtain","msg":"certificate obtained successfully","identifier":"app.example.com","issuer":"acme-v02.api.letsencrypt.org-directory"}""";
    private const string WillRetry = """{"level":"error","ts":1796000100.0,"logger":"tls.obtain","msg":"will retry","error":"[files.example.com] Obtain: [files.example.com] solving challenges: presenting for challenge: adding temporary record for zone example.com: error code 5017 (order: 1) (ca=https://acme-v02.api.letsencrypt.org/directory)","attempt":1,"retrying_in":60,"elapsed":5.1,"max_duration":2592000}""";
    private const string Renewed = """{"level":"info","ts":1796000200.0,"logger":"tls.renew","msg":"certificate renewed successfully","identifier":"*.example.com","issuer":"acme-v02.api.letsencrypt.org-directory"}""";
    private const string AcmeWarn = """{"level":"warn","ts":1796000300.0,"logger":"http.acme_client","msg":"validating authorization","identifier":"wild.example.com","error":"acme: error: 429"}""";
    private const string Load = """{"level":"info","ts":1796000400.0,"logger":"admin.api","msg":"received request","method":"POST","host":"localhost","uri":"/load","remote_addr":"@","headers":{"Content-Length":["4096"]}}""";
    private const string Servers = """{"level":"info","ts":1796000401.0,"logger":"http","msg":"servers shutting down with eternal grace period"}""";
    private const string Saved = """{"level":"info","ts":1796000402.0,"logger":"admin","msg":"autosaved config (load with --resume flag)","file":"/data/config/caddy/autosave.json"}""";
    private const string Plain = """{"level":"info","ts":1796000500.0,"logger":"tls.cache.maintenance","msg":"started background certificate maintenance"}""";
    private const string Upstream = """{"level":"error","ts":1796000600.0,"logger":"http.log.error","msg":"dial tcp 192.0.2.9:9000: connect: connection refused","request":{"remote_ip":"198.51.100.4","method":"GET","host":"app.example.com","uri":"/secret?token=abc123","headers":{"Cookie":["REDACTED"]}},"duration":0.001}""";
    private const string Debug = """{"level":"debug","ts":1796000700.0,"logger":"http","msg":"something fine"}""";

    private static ProxyLogEntry Entry(string line) => ProxyLogParser.Parse(line, 1, Now);

    [Fact]
    public void A_line_belongs_to_the_groups_its_logger_and_level_name()
    {
        Assert.Equal(ProxyLogKind.Certificate, Entry(Obtaining).Kind);
        Assert.Equal(ProxyLogKind.Certificate, Entry(Obtained).Kind);
        Assert.Equal(ProxyLogKind.Certificate | ProxyLogKind.Error, Entry(WillRetry).Kind);                 // a failed order is an error and a certificate line
        Assert.Equal(ProxyLogKind.Certificate, Entry(Renewed).Kind);
        Assert.Equal(ProxyLogKind.Certificate, Entry(AcmeWarn).Kind);                                       // http.acme_client*
        Assert.Equal(ProxyLogKind.Configuration, Entry(Load).Kind);                                         // admin.api
        Assert.Equal(ProxyLogKind.Configuration, Entry(Servers).Kind);                                      // http: servers that stop and start with a load
        Assert.Equal(ProxyLogKind.Configuration, Entry(Saved).Kind);
        Assert.Equal(ProxyLogKind.Configuration, Entry("""{"level":"info","ts":1796000403.0,"logger":"http.log","msg":"server running","name":"main","protocols":["h1","h2"]}""").Kind);   // what the file really holds after a load
        Assert.Equal(ProxyLogKind.Other, Entry("""{"level":"info","logger":"http.log.access.main","msg":"handled request"}""").Kind);
        Assert.Equal(ProxyLogKind.Certificate, Entry(Plain).Kind);                                          // tls.cache.maintenance is tls.*
        Assert.Equal(ProxyLogKind.Error, Entry(Upstream).Kind);                                             // http.log.error at level error
        Assert.Equal(ProxyLogKind.Configuration, Entry(Debug).Kind);
        Assert.Equal(ProxyLogKind.Other, Entry("""{"level":"info","logger":"http.handlers.reverse_proxy","msg":"x"}""").Kind);
        Assert.Equal(ProxyLogKind.Other, Entry("not json at all").Kind);
    }

    [Fact]
    public void The_level_moment_and_text_are_made_readable_and_a_request_shows_no_query_and_no_headers()
    {
        var e = Entry(Obtained);
        Assert.Equal("info", e.Level);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796000010250), e.At);
        Assert.StartsWith("tls.obtain: certificate obtained successfully", e.Text);
        Assert.Contains("identifier=app.example.com", e.Text);
        Assert.Equal("error", Entry(WillRetry).Level);
        Assert.Equal("warn", Entry(AcmeWarn).Level);
        Assert.Equal("debug", Entry(Debug).Level);
        Assert.Equal("error", ProxyLogParser.LevelWord("fatal"));
        var req = Entry(Upstream).Text;
        Assert.Contains("request=GET app.example.com/secret", req);
        Assert.DoesNotContain("abc123", req);        // the query of an address may carry a token
        Assert.DoesNotContain("Cookie", req);
        var plain = Entry("not json at all");
        Assert.Equal(("info", "not json at all", Now), (plain.Level, plain.Text, plain.At));
        Assert.True(Entry("""{"level":"info","msg":"%s"}""".Replace("%s", new string('x', 5000))).Text.Length <= ProxyLogParser.MaxText);
        Assert.DoesNotContain('\n', Entry("{\"level\":\"info\",\"msg\":\"a\",\"note\":\"b\\nc\"}").Text);
    }

    [Fact]
    public void The_chips_of_the_page_are_the_groups()
    {
        Assert.True(ProxyLogParser.TryChip("errors", out var errors) && errors == ProxyLogKind.Error);
        Assert.True(ProxyLogParser.TryChip("certs", out var certs) && certs == ProxyLogKind.Certificate);
        Assert.True(ProxyLogParser.TryChip("config", out var config) && config == ProxyLogKind.Configuration);
        Assert.True(ProxyLogParser.TryChip("all", out var all) && all is null);
        Assert.False(ProxyLogParser.TryChip("requests", out _));   // the requests are the access log's lines
        Assert.False(ProxyLogParser.TryChip("../etc", out _));
    }

    [Fact]
    public void The_last_attempt_per_name_is_kept_with_its_moment_the_result_and_the_message()
    {
        var book = new ProxyLogBook();
        Assert.Null(book.Last("app.example.com"));
        foreach (var l in new[] { Obtaining, Obtained, WillRetry, Renewed, AcmeWarn, Load, Plain }) book.Add(l, Now);

        var ok = book.Last("app.example.com")!;                       // "obtaining" is no end; the success is the last attempt
        Assert.True(ok.Ok);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796000010250), ok.At);
        Assert.Contains("obtained successfully", ok.Message);

        var failed = book.Last("files.example.com")!;                 // no identifier on the line: the name is the [name] the error starts with
        Assert.False(failed.Ok);
        Assert.StartsWith("will retry: [files.example.com] Obtain", failed.Message);
        Assert.True(failed.Message.Length <= ProxyLogParser.MaxMessage);

        Assert.True(book.Last("*.example.com")!.Ok);                  // a wildcard is its own name
        Assert.False(book.Last("wild.example.com")!.Ok);              // a warning of the acme client
        Assert.Equal(book.Last("APP.example.com"), ok);               // names are compared in lower case
        Assert.Null(book.Last("example.com"));                         // a name the proxy did not mention
        Assert.Null(book.Last(new string('a', 300)));

        // a later failure replaces an earlier success, an earlier line that arrives late does not replace a newer one
        book.Add("""{"level":"error","ts":1796009999.0,"logger":"tls.renew","msg":"could not get certificate from issuer","identifier":"app.example.com","error":"boom"}""", Now);
        Assert.False(book.Last("app.example.com")!.Ok);
        book.Add(Obtained, Now);
        Assert.False(book.Last("app.example.com")!.Ok);
    }

    [Fact]
    public void The_ring_keeps_the_last_five_hundred_lines_and_the_names_are_bounded_too()
    {
        var book = new ProxyLogBook();
        for (var i = 0; i < 1200; i++) book.Add($$$"""{"level":"info","ts":{{{1796000000 + i}}},"logger":"admin.api","msg":"line {{{i}}}"}""", Now);
        Assert.Equal(ProxyLogBook.RingSize, book.Count);
        Assert.Equal(1200, book.LastSeq);
        var recent = book.Recent(null, 1000);                          // asked for more than there is: the ring
        Assert.Equal(500, recent.Count);
        Assert.Contains("line 700", recent[0].Text);                    // oldest first
        Assert.Contains("line 1199", recent[^1].Text);
        Assert.Equal(3, book.Recent(null, 3).Count);
        Assert.Contains("line 1199", book.Recent(ProxyLogKind.Configuration, 1)[0].Text);
        Assert.Empty(book.Recent(ProxyLogKind.Error, 10));

        for (var i = 0; i < ProxyLogBook.MaxNames + 50; i++)
            book.Add($$$"""{"level":"info","ts":{{{1796100000 + i}}},"logger":"tls.obtain","msg":"certificate obtained successfully","identifier":"n{{{i}}}.example.com"}""", Now);
        Assert.Null(book.Last("n0.example.com"));                       // the oldest names went first
        Assert.NotNull(book.Last($"n{ProxyLogBook.MaxNames + 49}.example.com"));
        Assert.NotNull(book.Last("n60.example.com"));
    }

    private ProxyLogReader Reader(ProxyLogBook book, LiveHub? hub = null, int start = 2 << 20) =>
        new(book, hub ?? new LiveHub(), TimeProvider.System, NullLogger<ProxyLogReader>.Instance) { File = Path.Combine(_dir, "proxy.json"), StartBytes = start };

    [Fact]
    public void The_reader_reads_only_the_end_of_a_big_file_at_the_start_and_then_what_is_new()
    {
        var path = Path.Combine(_dir, "proxy.json");
        var sb = new StringBuilder();
        for (var i = 0; i < 20000; i++) sb.Append($$"""{"level":"info","ts":{{1796000000 + i}},"logger":"admin.api","msg":"line {{i}}","pad":"{{new string('p', 80)}}"}""").Append('\n');
        File.WriteAllText(path, sb.ToString());
        Assert.True(new FileInfo(path).Length > 3 << 20);

        var book = new ProxyLogBook();
        var reader = Reader(book, start: 1 << 20);
        while (reader.Cycle()) { }
        Assert.InRange(reader.Lines, 1, 12000);                           // at most about the last megabyte, never the 3 MB of the file
        Assert.Equal(500, book.Count);
        Assert.Contains("line 19999", book.Recent(null, 1)[0].Text);       // it starts at a whole line, with the newest at the end

        // nothing new: a cycle reads nothing
        var before = reader.Lines;
        Assert.False(reader.Cycle());
        Assert.Equal(before, reader.Lines);

        // what is appended is read, a half line at the end waits for its newline
        File.AppendAllText(path, """{"level":"error","ts":1796999999,"logger":"tls.obtain","msg":"will retry","error":"[late.example.com] Obtain: x"}""" + "\n" + """{"level":"info","msg":"half""");
        reader.Cycle();
        Assert.Equal(before + 1, reader.Lines);
        Assert.False(book.Last("late.example.com")!.Ok);
        File.AppendAllText(path, "\"}\n");
        reader.Cycle();
        Assert.Equal(before + 2, reader.Lines);
    }

    [Fact]
    public void A_rolled_file_is_read_from_its_start_and_a_file_that_is_not_there_yet_is_waited_for()
    {
        var path = Path.Combine(_dir, "proxy.json");
        var book = new ProxyLogBook();
        var reader = Reader(book);
        Assert.False(reader.Cycle());                                      // no file yet
        File.WriteAllText(path, """{"level":"info","ts":1796000000,"logger":"admin","msg":"first"}""" + "\n");
        reader.Cycle();
        Assert.Equal(1, reader.Lines);

        // Caddy rolled the file: another file under the name, shorter than what was read
        File.Delete(path);
        File.WriteAllText(path, """{"level":"warn","ts":1796000900,"logger":"admin","msg":"second file"}""" + "\n");
        reader.Cycle();
        Assert.Equal(2, reader.Lines);
        Assert.Contains("second file", book.Recent(null, 1)[0].Text);
    }

    [Fact]
    public void New_lines_go_to_the_streams_of_the_chips_they_belong_to_and_only_while_somebody_watches()
    {
        var path = Path.Combine(_dir, "proxy.json");
        File.WriteAllText(path, Plain + "\n");
        var hub = new LiveHub();
        var book = new ProxyLogBook();
        var reader = Reader(book, hub);
        reader.Cycle();                                                    // the start fills the ring and publishes nothing

        using var all = hub.Subscribe(ProxyLogReader.Topic("all"));
        using var errors = hub.Subscribe(ProxyLogReader.Topic("errors"));
        using var config = hub.Subscribe(ProxyLogReader.Topic("config"));
        Assert.True(reader.Watched);
        File.AppendAllText(path, WillRetry + "\n" + Load + "\n");
        reader.Cycle();

        var gotAll = Drain(all); var gotErrors = Drain(errors); var gotConfig = Drain(config);
        Assert.Equal(2, gotAll.Count);
        Assert.Single(gotErrors);
        Assert.Contains("will retry", gotErrors[0].Data);
        Assert.Contains("\"level\":\"error\"", gotErrors[0].Data);
        Assert.Equal("log", gotErrors[0].Name);
        Assert.Single(gotConfig);
        Assert.Contains("received request", gotConfig[0].Data);
    }

    private static List<LiveEvent> Drain(LiveSubscription s)
    {
        var got = new List<LiveEvent>();
        while (s.Reader.TryRead(out var e)) got.Add(e);
        return got;
    }
}
