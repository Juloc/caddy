using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// The scrubber that makes an error report from an exception (decision 784): pure, so every case is a plain call. What must never get out: the message (an e-mail address, a token), a file path, a frame of System or Microsoft;
/// what must hold: the same mistake in the same place has the same fingerprint, whatever its line, and the frames are at most twenty.
/// </summary>
public class ErrorScrubTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static class Thrower
    {
        public static void Fail(string message) => throw new InvalidOperationException(message);                  // line A
        public static void FailAgain(string message) => throw new InvalidOperationException(message);             // line B (another method)
        public static void Deep(int n) { if (n == 0) throw new InvalidOperationException("deep"); Deep(n - 1); }
        public static void Parse() => int.Parse("not a number");

        public static async Task Later()
        {
            await Task.Yield();
            throw new InvalidOperationException("later");
        }

        public static void WithLocal()
        {
            void Local() => throw new InvalidOperationException("local");
            Local();
        }

        public static void InLambda() => new Action(() => throw new InvalidOperationException("lambda"))();
    }

    private static Exception Caught(Action act)
    {
        try { act(); }
        catch (Exception e) { return e; }
        throw new InvalidOperationException("nothing was thrown");
    }

    private static ErrorReport Report(Exception e, string? route = "/store/{app}/install", int? status = 500, string? source = null) => ErrorScrub.FromException(e, route, status, source, Now);

    [Fact]
    public void The_message_of_an_exception_never_appears_in_a_report_whatever_it_holds()
    {
        const string Mail = "ada.lovelace@example.com", Token = "eyJhbGciOiJIUzI1NiJ9.SECRET-PAYLOAD.signature-0123", Name = "Ada Lovelace";
        var e = Caught(() => Thrower.Fail($"cannot send to {Mail} with {Token} for {Name}"));
        e.Data["user"] = Name;
        var json = JsonSerializer.Serialize(Report(e));
        Assert.DoesNotContain(Mail, json);
        Assert.DoesNotContain("example.com", json);
        Assert.DoesNotContain(Token, json);
        Assert.DoesNotContain("SECRET-PAYLOAD", json);
        Assert.DoesNotContain("Lovelace", json);
        Assert.DoesNotContain("cannot send", json);
    }

    [Fact]
    public void The_message_of_an_inner_exception_does_not_appear_either()
    {
        var e = new InvalidOperationException("outer a@example.com", Caught(() => Thrower.Fail("inner b@example.com")));
        var json = JsonSerializer.Serialize(Report(e));
        Assert.DoesNotContain("example.com", json);
    }

    [Fact]
    public void A_file_path_never_appears_in_a_report() => FilePathCase();

    private static void FilePathCase([CallerFilePath] string thisFile = "")
    {
        var report = Report(Caught(() => Thrower.Fail("x")));
        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain(thisFile, json);
        Assert.DoesNotContain(Path.GetFileName(thisFile), json);
        Assert.DoesNotContain(".cs", json);
        Assert.DoesNotContain(Directory.GetCurrentDirectory(), json);
        Assert.All(report.Frames, f => Assert.DoesNotMatch(@"[\\/]|\.cs\b|:\\", f));
    }

    [Fact]
    public void Frames_of_System_and_Microsoft_are_dropped_and_only_the_own_code_is_left()
    {
        var report = Report(Caught(Thrower.Parse));       // the exception is made deep inside System.Number
        Assert.Equal("System.FormatException", report.Type);
        Assert.NotEmpty(report.Frames);
        Assert.All(report.Frames, f => Assert.StartsWith("Base.Tests.", f));
        Assert.DoesNotContain(report.Frames, f => f.StartsWith("System.") || f.StartsWith("Microsoft.") || f.StartsWith("Npgsql."));
    }

    [Theory]
    [InlineData("System.Number", "Parse", null)]
    [InlineData("System.Threading.Tasks.Task", "Wait", null)]
    [InlineData("Microsoft.AspNetCore.Http.HttpContext", "Next", null)]
    [InlineData("Npgsql.NpgsqlCommand", "ExecuteReader", null)]
    [InlineData("Base.Data.Db", "QueryAsync", "Base.Data.Db.QueryAsync")]
    [InlineData("Systematic.Thing", "Run", "Systematic.Thing.Run")]          // only the namespace System, not a name that starts with it
    [InlineData("Base.Data.Db", "", null)]
    public void The_rule_of_the_foreign_frames_is_by_namespace(string type, string method, string? expected) => Assert.Equal(expected, ErrorScrub.Keep(type, method));

    [Fact]
    public void The_frames_are_the_type_and_the_method_with_the_line_and_the_names_the_person_wrote_not_the_compiler_made_ones()
    {
        var later = Report(Caught(() => Thrower.Later().GetAwaiter().GetResult()));
        Assert.Contains(later.Frames, f => f.StartsWith("Base.Tests.ErrorScrubTests.Thrower.Later:") || f == "Base.Tests.ErrorScrubTests.Thrower.Later");
        var lambda = Report(Caught(Thrower.InLambda));
        Assert.Contains(lambda.Frames, f => f.StartsWith("Base.Tests.ErrorScrubTests.Thrower.InLambda"));
        Assert.All(later.Frames.Concat(lambda.Frames), f => { Assert.DoesNotContain("<", f); Assert.DoesNotContain("DisplayClass", f); Assert.DoesNotContain("MoveNext", f); });
    }

    [Theory]
    [InlineData("<Run>d__5", "Run")]
    [InlineData("<<Run>b__0>d", "Run")]
    [InlineData("<Run>b__3_0", "Run")]
    [InlineData("<Run>g__Local|3_0", "Run.Local")]
    [InlineData("<.ctor>b__0", ".ctor")]
    [InlineData("Plain", "Plain")]
    public void Compiler_made_names_are_given_back_as_the_name_in_the_source(string raw, string expected) => Assert.Equal(expected, ErrorScrub.Unmangle(raw));

    [Fact]
    public void The_same_mistake_in_the_same_place_has_the_same_fingerprint_whatever_the_message_the_line_or_the_time()
    {
        var a = Report(Caught(() => Thrower.Fail("first message")));
        var b = ErrorScrub.FromException(Caught(() => Thrower.Fail("another message, with 42 in it")), "/other/{route}", 503, "SomeWorker", Now.AddHours(5));
        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.Matches("^[0-9a-f]{16}$", a.Fingerprint);

        // frames without their lines make the fingerprint: the same method called from another line of the caller is the same mistake
        var lines = new HashSet<string>();
        for (var i = 0; i < 2; i++) lines.Add(Report(Caught(() => Thrower.Fail("x"))).Frames.First());      // the same lambda, the same lines
        Assert.Single(lines);
    }

    [Fact]
    public void A_mistake_in_another_method_or_of_another_type_has_another_fingerprint()
    {
        var fail = Report(Caught(() => Thrower.Fail("x")));
        Assert.NotEqual(fail.Fingerprint, Report(Caught(() => Thrower.FailAgain("x"))).Fingerprint);
        Assert.NotEqual(fail.Fingerprint, Report(Caught(() => throw new ArgumentException("x"))).Fingerprint);
    }

    [Fact]
    public void The_fingerprint_does_not_depend_on_the_lines_of_the_frames()
    {
        Assert.Equal(ErrorScrub.Fingerprint("T", ["A.B.C", "A.B.D"]), ErrorScrub.Fingerprint("T", ["A.B.C", "A.B.D"]));
        Assert.NotEqual(ErrorScrub.Fingerprint("T", ["A.B.C", "A.B.D"]), ErrorScrub.Fingerprint("T", ["A.B.D", "A.B.C"]));
        Assert.NotEqual(ErrorScrub.Fingerprint("T", ["A.B.C"]), ErrorScrub.Fingerprint("U", ["A.B.C"]));
        // the report's own frames carry the line, but the hash is made of the names: the line is cut off the frame before it is hashed
        var report = Report(Caught(() => Thrower.Fail("x")));
        var names = report.Frames.Select(f => f.Contains(':') ? f[..f.LastIndexOf(':')] : f);
        Assert.Equal(report.Fingerprint, ErrorScrub.Fingerprint(report.Type, names));
    }

    [Fact]
    public void A_deep_stack_gives_at_most_twenty_frames_from_the_top()
    {
        var report = Report(Caught(() => Thrower.Deep(60)));
        Assert.Equal(ErrorScrub.MaxFrames, report.Frames.Count);
        Assert.StartsWith("Base.Tests.ErrorScrubTests.Thrower.Deep", report.Frames[0]);
    }

    [Fact]
    public void A_wrapper_is_unwrapped_to_the_exception_it_carries()
    {
        var inner = Caught(() => Thrower.Fail("x"));
        Assert.Equal("System.InvalidOperationException", Report(new AggregateException(inner)).Type);
        Assert.Equal("System.InvalidOperationException", Report(new TargetInvocationException(inner)).Type);
        Assert.Equal(Report(inner).Fingerprint, Report(new AggregateException(inner)).Fingerprint);
        // a wrapper without a frame of ours takes the frames of what it holds
        Assert.NotEmpty(Report(new InvalidProgramException("wrapper", inner)).Frames);
    }

    [Fact]
    public void The_type_of_a_generic_exception_has_no_arguments_and_no_assembly()
    {
        var type = ErrorScrub.TypeName(typeof(List<string>));
        Assert.Equal("System.Collections.Generic.List`1", type);
    }

    [Theory]
    [InlineData("/store/{app}/install", "/store/{app}/install")]
    [InlineData("/", "/")]
    [InlineData("/files/{id:guid}", "/files/{id:guid}")]
    [InlineData("/items/{id?}", "/items/{id?}")]                       // an optional marker is part of a template, not a query
    [InlineData("/files/{**rest}", "/files/{**rest}")]
    [InlineData("/x/{id:regex(^a?b$)}", "/x/{id:regex(^a?b$)}")]
    [InlineData("store/install", "/store/install")]                    // a missing leading slash is added
    [InlineData("items/{id?}", "/items/{id?}")]
    [InlineData("", "/")]
    [InlineData("/search?q=ada@example.com", null)]                    // a real query string is a raw address
    [InlineData("/items/{id?}?x=1", null)]
    [InlineData("/a#frag", null)]
    [InlineData(null, null)]
    public void The_path_is_the_route_template_and_nothing_else(string? route, string? expected) => Assert.Equal(expected, Report(Caught(() => Thrower.Fail("x")), route).Path);

    [Fact]
    public void A_local_function_is_named_as_written_without_the_numbers_of_the_build()
    {
        var report = Report(Caught(Thrower.WithLocal));
        Assert.Contains(report.Frames, f => f.StartsWith("Base.Tests.ErrorScrubTests.Thrower.WithLocal.Local:"));
        Assert.All(report.Frames, f => { Assert.DoesNotContain("|", f); Assert.DoesNotContain("g__", f); Assert.DoesNotContain("<", f); });
    }

    [Theory]
    [InlineData("<Run>g__Local|3_0", "Run.Local")]
    [InlineData("<<Run>g__Local|3_0>d", "Run.Local")]
    [InlineData("<Run>g__Local|12_34", "Run.Local")]
    public void A_local_function_name_has_no_build_numbers(string raw, string expected) => Assert.Equal(expected, ErrorScrub.Unmangle(raw));

    [Fact]
    public void The_same_throw_site_is_scrubbed_once_and_answered_from_the_cache_with_the_same_report()
    {
        static void Site() => throw new InvalidOperationException("one site only used here");
        var first = Caught(Site);
        Assert.False(ErrorScrub.IsCached(first));
        var a = Report(first);
        var second = Caught(Site);
        Assert.True(ErrorScrub.IsCached(second));
        var b = Report(second);
        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.Equal(a.Frames, b.Frames);                                       // the lines too: the same IL offset is the same line
        Assert.Contains(a.Frames, f => f.Contains(':'));
        // another type from the same place is another mistake
        Assert.NotEqual(a.Fingerprint, Report(Caught(() => throw new ArgumentException("x"))).Fingerprint);
    }

    [Fact]
    public void A_broken_connection_with_no_frame_of_ours_is_no_mistake_of_the_app_but_one_of_our_own_is()
    {
        var abort = new IOException("The client reset the request stream.");
        Assert.True(ErrorScrub.IsClientAbort(abort, Report(abort)));
        var kestrel = new Microsoft.AspNetCore.Connections.ConnectionAbortedException("The connection was aborted.");
        Assert.True(ErrorScrub.IsClientAbort(kestrel, Report(kestrel)));
        var wrapped = new AggregateException(new IOException("x"));
        Assert.True(ErrorScrub.IsClientAbort(wrapped, Report(wrapped)));
        var own = Caught(() => throw new IOException("our own file"));          // thrown here: a frame of the test
        Assert.False(ErrorScrub.IsClientAbort(own, Report(own)));
        var other = new InvalidOperationException("x");
        Assert.False(ErrorScrub.IsClientAbort(other, Report(other)));
    }

    [Fact]
    public void A_worker_has_no_path_and_names_itself_in_source()
    {
        var report = Report(Caught(() => Thrower.Fail("x")), route: null, status: null, source: "JobWorker");
        Assert.Null(report.Path);
        Assert.Null(report.Status);
        Assert.Equal("JobWorker", report.Source);
        Assert.Equal(ReportKind.Exception, report.Kind);
    }

    [Fact]
    public void A_status_report_has_no_frames_and_a_fingerprint_that_tells_the_routes_apart()
    {
        var a = ErrorScrub.FromStatus(500, "/items/{id}", Now);
        var b = ErrorScrub.FromStatus(500, "/items/{id}", Now.AddMinutes(1));
        var other = ErrorScrub.FromStatus(500, "/people/{id}", Now);
        var other2 = ErrorScrub.FromStatus(503, "/items/{id}", Now);
        Assert.Equal((ReportKind.Status, "http.500", 500, "/items/{id}"), (a.Kind, a.Type, a.Status, a.Path));
        Assert.Empty(a.Frames);
        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.NotEqual(a.Fingerprint, other.Fingerprint);
        Assert.NotEqual(a.Fingerprint, other2.Fingerprint);
    }
}
