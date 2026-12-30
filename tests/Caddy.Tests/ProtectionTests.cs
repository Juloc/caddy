using System.Text;
using Caddy.Protection;

namespace Caddy.Tests;

/// <summary>The rating, the counters, the access-log line, the block list file and the log tail (TEST-01): all pure or on a temp folder, no network.</summary>
public class ProtectionRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 30, 20, TimeSpan.Zero);
    private static long M(int minutesAgo) => Now.ToUnixTimeSeconds() / 60 - minutesAgo;
    private static ClientWindow W(params (int Ago, int Req, int Err, int Scan, int Bad)[] b) =>
        new("203.0.113.5", [.. b.OrderByDescending(x => x.Ago).Select(x => new MinuteBucket(M(x.Ago), x.Req, x.Err, x.Scan, x.Bad))]);
    private static readonly Thresholds T = new();
    private static string[] Rules(ClientWindow w, Thresholds? t = null) => [.. ProtectionRules.Evaluate(w, t ?? T, Now).Select(h => h.Rule)];

    [Fact]
    public void An_ordinary_client_fires_no_rule()
    {
        Assert.Empty(Rules(W((3, 20, 1, 0, 0), (2, 25, 2, 0, 0), (1, 18, 0, 0, 0), (0, 5, 0, 0, 0))));
        Assert.Empty(Rules(W((0, 1, 1, 0, 0))));                                      // a single request, even a 404 or a scanner path, never fires
        Assert.Empty(Rules(W((0, 1, 1, 1, 1))));
    }

    [Fact]
    public void The_rate_rule_needs_the_average_over_whole_minutes_and_ignores_a_flood_that_stopped()
    {
        var flood = W((3, 400, 0, 0, 0), (2, 400, 0, 0, 0), (1, 400, 0, 0, 0), (0, 10, 0, 0, 0));
        var hit = ProtectionRules.Evaluate(flood, T, Now).Single();
        Assert.Equal(("rate", 400, 3), (hit.Rule, hit.A, hit.B));
        Assert.Empty(Rules(W((3, 400, 0, 0, 0), (2, 400, 0, 0, 0), (1, 399, 0, 0, 0))));      // just below
        Assert.Empty(Rules(W((8, 900, 0, 0, 0), (7, 900, 0, 0, 0), (6, 900, 0, 0, 0))));      // a flood that ended five minutes ago
        Assert.Empty(Rules(W((0, 5000, 0, 0, 0))));                                           // the current minute is not complete: not counted
        Assert.Equal(["rate"], Rules(W((1, 4000, 0, 0, 0))));                                  // one very fat minute is a flood as well: the average over three minutes is 1333
        Assert.Empty(Rules(W((1, 1199, 0, 0, 0))));
        Assert.Empty(Rules(flood, T with { RateOn = false }));
        Assert.Single(Rules(flood, T with { RatePerMinute = 300 }));
    }

    [Fact]
    public void The_errors_rule_needs_enough_requests_and_a_high_share_of_404_401_403()
    {
        Assert.Equal(["errors"], Rules(W((2, 40, 33, 0, 0))));                                // 82 % of 40
        var hit = ProtectionRules.Evaluate(W((5, 100, 80, 0, 0), (1, 30, 30, 0, 0)), T, Now).Single();
        Assert.Equal(("errors", 130, 84), (hit.Rule, hit.A, hit.B));
        Assert.Empty(Rules(W((2, 39, 39, 0, 0))));                                            // all errors, but too few requests
        Assert.Empty(Rules(W((2, 40, 31, 0, 0))));                                            // 77 %
        Assert.Empty(Rules(W((2, 400, 100, 0, 0)), T with { RateOn = false }));
        Assert.Empty(Rules(W((2, 40, 40, 0, 0)), T with { ErrorsOn = false }));
    }

    [Fact]
    public void The_scanner_rule_needs_several_hits_on_scanner_paths()
    {
        Assert.Equal(["scanner"], Rules(W((1, 5, 5, 5, 0)), T with { ErrorsOn = false }));
        Assert.Empty(Rules(W((1, 50, 0, 4, 0))));
        Assert.Equal(["scanner"], Rules(W((1, 6, 0, 3, 0)), T with { ScannerHits = 3 }));
    }

    [Fact]
    public void The_agent_rule_needs_many_requests_from_an_empty_or_attack_tool_user_agent()
    {
        Assert.Equal(["agent"], Rules(W((1, 20, 0, 0, 20))));
        Assert.Empty(Rules(W((1, 19, 0, 0, 19))));
        Assert.Empty(Rules(W((1, 20, 0, 0, 20)), T with { AgentOn = false }));
    }

    [Fact]
    public void Each_rule_can_fire_alone_and_several_can_fire_together()
    {
        Assert.Equal(["errors", "scanner"], Rules(W((1, 50, 45, 8, 0))));
        Assert.Equal(["rate", "errors", "scanner", "agent"], Rules(W((3, 500, 450, 10, 500), (2, 500, 450, 10, 500), (1, 500, 450, 10, 500))));
    }

    [Theory]
    [InlineData("/.env", true)] [InlineData("/WP-LOGIN.PHP", true)] [InlineData("/a/.git/config", true)] [InlineData("/x?f=../etc/passwd", true)] [InlineData("/a/..%2f..%2fb", true)] [InlineData("/phpmyadmin/index.php", true)]
    [InlineData("/.github/workflows/x.yml", false)] [InlineData("/.gitignore", false)] [InlineData("/.envrc", false)] [InlineData("/.env.example", false)] [InlineData("/wp-login.php.bak", false)] [InlineData("/cgi-bin/x", true)] [InlineData("/cgi-binary", false)]
    [InlineData("/", false)] [InlineData("/api/items", false)] [InlineData("/environment", false)] [InlineData("/admin", false)]
    public void Scanner_paths_are_a_named_list(string path, bool scanner) => Assert.Equal(scanner, ProtectionRules.IsScannerPath(path));

    [Fact]
    public void The_owner_may_add_scanner_paths()
    {
        Assert.False(ProtectionRules.IsScannerPath("/secret-probe"));
        Assert.True(ProtectionRules.IsScannerPath("/secret-probe", ["/Secret-Probe"]));
        Assert.False(ProtectionRules.IsScannerPath("/x", [""]));
    }

    [Theory]
    [InlineData("", true)] [InlineData("   ", true)] [InlineData("sqlmap/1.7", true)] [InlineData("Mozilla/5.0 (compatible; Nikto/2.1)", true)] [InlineData("masscan/1.3", true)]
    [InlineData("curl/8.0", false)] [InlineData("python-requests/2.31", false)] [InlineData("Mozilla/5.0 (X11; Linux x86_64) Firefox/120.0", false)] [InlineData("Go-http-client/2.0", false)]
    public void Only_an_empty_agent_or_an_attack_tool_is_a_bad_agent(string ua, bool bad) => Assert.Equal(bad, ProtectionRules.IsBadAgent(ua));

    [Fact]
    public void A_client_that_stopped_is_not_active_for_an_automatic_block()
    {
        Assert.True(ProtectionRules.IsActive(W((4, 1, 0, 0, 0)), Now));
        Assert.False(ProtectionRules.IsActive(W((5, 1, 0, 0, 0)), Now));
    }

    [Fact]
    public void The_counters_count_per_client_and_per_minute_and_forget_the_old()
    {
        var c = new ClientCounters();
        LogEvent E(string client, int agoSeconds, string path = "/", int status = 200, string ua = "Firefox") => new(Now.AddSeconds(-agoSeconds), client, "h", path, status, ua);
        c.Add(E("a", 5)); c.Add(E("a", 6, "/.env", 404)); c.Add(E("a", 7, "/x", 403, "")); c.Add(E("b", 8)); c.Add(E("a", 30 * 60));   // the last one is half an hour old
        var snap = c.Snapshot(Now);
        var a = snap.Single(x => x.Client == "a");
        Assert.Equal((3, 2, 1, 1), (a.Requests, a.Errors, a.Scanner, a.BadAgent));
        Assert.Equal(1, snap.Single(x => x.Client == "b").Requests);
        Assert.Empty(c.Snapshot(Now.AddMinutes(20)));
    }

    [Fact]
    public void The_counters_are_bounded()
    {
        var c = new ClientCounters();
        for (var i = 0; i < ClientCounters.MaxClients + 50; i++) c.Add(new LogEvent(Now, "10.9." + i, "h", "/", 200, "x"));
        Assert.InRange(c.Snapshot(Now).Count, ClientCounters.MaxClients - ClientCounters.MaxClients / 10, ClientCounters.MaxClients);   // never above the cap
        Assert.True(c.Overflow >= 50);                                                                                              // the least recently seen made room
    }

    [Fact]
    public void An_access_log_line_is_reduced_to_what_the_live_reader_keeps()
    {
        const string line = """{"level":"info","ts":1795558532.25,"logger":"http.log.access.main","msg":"handled request","request":{"remote_ip":"198.51.100.9","client_ip":"198.51.100.10","proto":"HTTP/2.0","method":"GET","host":"app.example.com","uri":"/.env?x=1","headers":{"User-Agent":["sqlmap/1.7"]}},"status":404}""";
        var e = Caddy.Statistics.AccessLine.TryParse(line)!;
        Assert.Equal(("198.51.100.10", "app.example.com", "/.env?x=1", 404, "sqlmap/1.7"), (e.Client, e.Host, e.RawPath, e.Status, e.UserAgent));
        Assert.Equal(1795558532, e.At.ToUnixTimeSeconds());
        Assert.Null(Caddy.Statistics.AccessLine.TryParse("""{"msg":"x"}"""));
        Assert.Null(Caddy.Statistics.AccessLine.TryParse("not json")); Assert.Null(Caddy.Statistics.AccessLine.TryParse("""{"request":{"host":"h"},"status":200}"""));
        Assert.Equal(Caddy.Statistics.AccessLine.AgentNotLogged, Caddy.Statistics.AccessLine.TryParse("""{"request":{"remote_ip":"203.0.113.1","uri":"/"},"status":200}""")!.UserAgent);   // neither the field nor headers: nothing is known
        Assert.Equal("203.0.113.1", Caddy.Statistics.AccessLine.TryParse("""{"request":{"remote_ip":"203.0.113.1","uri":"/"},"status":200}""")!.Client);
    }
}

public sealed class BlockListFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-bl-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "blocklist.txt");
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_format_is_address_expiry_reason_one_per_line_and_the_module_s_rules_read_it_back()
    {
        var lines = new[] { new BlockLine("203.0.113.5", Now.AddHours(1), "scanner"), new BlockLine("2001:db8::7", Now.AddMinutes(5), "manual: noisy") };
        var text = BlockList.Format(lines);
        Assert.Equal(2, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("203.0.113.5|2026-11-25T13:00:00.0000000Z|scanner\n", text);
        var back = BlockList.Parse(text, Now);
        Assert.Equal(["2001:db8::/64", "203.0.113.5"], back.Keys.Order().ToArray());          // an IPv6 address is written and read as its /64 key (P3)
        Assert.Equal("manual: noisy", back["2001:db8::/64"].Reason);
    }

    [Fact]
    public void A_reason_cannot_start_another_entry_and_is_never_empty_or_long()
    {
        Assert.DoesNotContain('\n', BlockList.CleanReason("a\nb\r\nc"));
        var text = BlockList.Format([new BlockLine("203.0.113.5", Now.AddHours(1), "x\n198.51.100.1|2099-01-01T00:00:00Z|injected")]);
        Assert.Single(BlockList.Parse(text, Now));                                              // one entry, not two
        Assert.Equal("blocked by the owner", BlockList.CleanReason("  "));
        Assert.Equal(200, BlockList.CleanReason(new string('a', 500)).Length);
        Assert.Equal("a | b", BlockList.CleanReason("a | b"));
    }

    [Fact]
    public void Parsing_skips_what_the_module_skips()
    {
        var text = "not-an-ip|2099-01-01T00:00:00Z|x\n203.0.113.1|2000-01-01T00:00:00Z|expired\n203.0.113.2|garbage|x\n203.0.113.3\n\n203.0.113.4|2099-01-01T00:00:00Z|\n";
        var parsed = BlockList.Parse(text, Now);
        Assert.Equal(["203.0.113.4"], parsed.Keys.ToArray());
        Assert.Equal("blocked by the owner", parsed["203.0.113.4"].Reason);
    }

    [Fact]
    public void The_file_is_written_by_a_temp_file_renamed_over_the_old_one_and_checked_by_parsing_it_back()
    {
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.5", Now.AddHours(1), "a")], Now));
        Assert.False(File.Exists(File_ + ".tmp"));
        Assert.Contains("203.0.113.5", File.ReadAllText(File_));
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.6", Now.AddHours(1), "b")], Now));   // replaced, not appended
        Assert.DoesNotContain("203.0.113.5", File.ReadAllText(File_)); Assert.Contains("203.0.113.6", File.ReadAllText(File_));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite, File.GetUnixFileMode(File_));   // the proxy reads it through the group
    }

    [Fact]
    public void An_empty_list_is_an_empty_file_and_an_expired_entry_is_not_a_block()
    {
        Assert.Null(BlockList.Write(File_, [], Now)); Assert.Equal("", File.ReadAllText(File_));
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.5", Now.AddMinutes(-1), "gone")], Now));   // the module ignores it, the check does too
        Assert.Empty(BlockList.Parse(File.ReadAllText(File_), Now));
    }

    [Fact]
    public void Always_lines_come_after_the_blocks_are_not_blocks_and_only_take_what_the_module_takes()
    {
        var text = BlockList.Format([new BlockLine("203.0.113.5", Now.AddHours(1), "a")], ["203.0.113.9", "2001:db8:0:1::/64", "2001:db8::/48", "203.0.113.0/24", "2001:db8:0:1::5/64", "203.0.113.9"]);
        Assert.Equal("203.0.113.5|2026-11-25T13:00:00.0000000Z|a\n2001:db8:0:1::/64|always\n203.0.113.9|always\n", text);   // a /48, an IPv4 network, a /64 that is not one and a repeat are left out
        Assert.Equal(["203.0.113.5"], BlockList.Parse(text, Now).Keys.ToArray());                                                 // the reader of blocks (and a guard before 1.0) skips them
        Assert.Equal(["2001:db8:0:1::/64", "203.0.113.9"], BlockList.ParseAlways(text).Order(StringComparer.Ordinal).ToArray());
        Assert.Null(BlockList.Write(File_, [], Now, ["203.0.113.9"]));
        Assert.Equal("203.0.113.9|always\n", File.ReadAllText(File_));
    }

    [Fact]
    public void A_leftover_temp_file_does_not_block_the_next_write()
    {
        Directory.CreateDirectory(_dir); File.WriteAllText(File_ + ".tmp", "stale");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(File_ + ".tmp", UnixFileMode.UserRead);
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.5", Now.AddHours(1), "a")], Now));
    }

    [Fact]
    public void Two_rows_for_one_address_are_one_line_the_later_end_wins_and_writers_do_not_share_a_temporary_file()
    {
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.5", Now.AddHours(1), "short"), new BlockLine("203.0.113.5", Now.AddHours(5), "long"), new BlockLine("203.0.113.6", Now.AddHours(1), "b")], Now));
        var back = BlockList.Parse(File.ReadAllText(File_), Now);
        Assert.Equal(2, back.Count); Assert.Equal(Now.AddHours(5), back["203.0.113.5"].ExpiresAt);
        // concurrent writers: every write ends in a file that reads back as meant, and no temporary file is left
        // (on Windows another writer's rename can lock the file for the read-back of this one: a sharing violation there is the platform's, the file still ends as one writer meant it; the server runs on Linux)
        Parallel.For(0, 8, i =>
        {
            try { BlockList.Write(File_, [new BlockLine("203.0.113." + (10 + i), Now.AddHours(1), "r" + i)], Now); }
            catch (IOException) when (OperatingSystem.IsWindows()) { }
        });
        Assert.Single(BlockList.Parse(File.ReadAllText(File_), Now));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void A_file_that_does_not_read_back_as_meant_is_reported_and_the_previous_one_stays()
    {
        Assert.Null(BlockList.Write(File_, [new BlockLine("203.0.113.5", Now.AddHours(1), "a")], Now));
        var before = File.ReadAllText(File_);
        // an address the module would not read cannot be written as a block: the entry is lost on the way back, which the check must notice
        var bad = BlockList.Write(File_, [new BlockLine("not-an-ip", Now.AddHours(1), "x")], Now);
        Assert.Equal("parse-back differs", bad);
        Assert.Equal(before, File.ReadAllText(File_));
    }
}

public sealed class LogTailTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-tail-" + Guid.NewGuid().ToString("N"));
    private string P => Path.Combine(_dir, "log");
    public LogTailTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    private void Append(string s) => File.AppendAllText(P, s);

    [Fact]
    public void Only_complete_lines_are_taken_and_a_partial_last_line_waits()
    {
        Append("one\ntwo\npart");
        var r = LogTail.Read(P, null);
        Assert.Equal(["one", "two"], r.Lines.ToArray());
        Append("ial\nthree\n");
        var r2 = LogTail.Read(P, r.Checkpoint);
        Assert.Equal(["partial", "three"], r2.Lines.ToArray()); Assert.False(r2.Gap);
        Assert.Empty(LogTail.Read(P, r2.Checkpoint).Lines);                                      // nothing new: nothing read
    }

    [Fact]
    public void A_rotated_or_truncated_file_starts_again_and_says_there_was_a_gap()
    {
        Append("aaaa\nbbbb\n");
        var r = LogTail.Read(P, null);
        File.Delete(P); Append("zzzzzzzz\n");                                                   // another file under the same name
        var again = LogTail.Read(P, r.Checkpoint);
        Assert.Equal(["zzzzzzzz"], again.Lines.ToArray()); Assert.True(again.Gap);
        File.WriteAllText(P, "q\n");                                                            // truncated and shorter than the offset
        Assert.Equal(["q"], LogTail.Read(P, again.Checkpoint).Lines.ToArray());
    }

    [Fact]
    public void A_line_that_is_too_long_is_kept_as_its_beginning_and_end_and_counted_and_the_cycle_is_bounded()
    {
        Append(new string('x', LogTail.MaxLine + 10) + "\nshort\n");
        var r = LogTail.Read(P, null);
        Assert.Equal(2, r.Lines.Count); Assert.Equal("short", r.Lines[1]); Assert.Equal(1, r.Skipped);
        Assert.Contains(LogTail.TruncatedMarker, r.Lines[0]); Assert.True(r.Lines[0].Length < 7000);   // not the whole line
        File.Delete(P);
        for (var i = 0; i < 50; i++) Append(i + "\n");
        var small = LogTail.Read(P, null, maxBytes: 20);
        Assert.True(small.Lines.Count is > 0 and < 50); Assert.True(small.More);
        var rest = new List<string>(small.Lines); var cp = small.Checkpoint;
        for (var i = 0; i < 20 && rest.Count < 50; i++) { var next = LogTail.Read(P, cp, maxBytes: 20); rest.AddRange(next.Lines); cp = next.Checkpoint; }
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i.ToString()), rest);                    // nothing lost, nothing twice
    }

    [Fact]
    public void Without_a_checkpoint_it_may_begin_near_the_end_at_a_line()
    {
        Append(string.Concat(Enumerable.Range(0, 100).Select(i => $"line{i:000}\n")));
        var r = LogTail.Read(P, null, startFromEnd: 30);
        Assert.True(r.Lines.Count is >= 3 and <= 4); Assert.Equal("line099", r.Lines[^1]); Assert.StartsWith("line", r.Lines[0]);
        Assert.Empty(LogTail.Read(Path.Combine(_dir, "missing"), null).Lines);
    }

}

public class ClientCounterTests
{
    private static LogEvent E(string client, DateTimeOffset at, string path = "/x", int status = 200) => new(at, client, "h", path, status, "Mozilla/5.0");

    [Fact]
    public void Addresses_inside_one_ipv6_subnet_are_one_client_and_an_ipv4_address_is_itself()
    {
        var now = DateTimeOffset.UtcNow; var c = new ClientCounters();
        for (var i = 0; i < 50; i++) c.Add(E("2001:db8:0:1::" + (i + 1).ToString("x"), now));
        c.Add(E("2001:db8:0:2::1", now)); c.Add(E("203.0.113.5", now)); c.Add(E("::ffff:203.0.113.5", now));
        var w = c.Snapshot(now);
        Assert.Equal(3, w.Count);
        Assert.Equal(50, w.Single(x => x.Client == "2001:db8:0:1::/64").Requests);
        Assert.Equal("2001:db8:0:1::32", w.Single(x => x.Client == "2001:db8:0:1::/64").Address);     // the exact address last seen, for a block
        Assert.Equal(2, w.Single(x => x.Client == "203.0.113.5").Requests);                           // the mapped form is the same address
    }

    [Fact]
    public void A_full_table_forgets_the_least_recently_seen_and_never_drops_the_newcomer()
    {
        var now = DateTimeOffset.UtcNow; var c = new ClientCounters();
        for (var i = 0; i < ClientCounters.MaxClients; i++) c.Add(E("2001:db8:" + i.ToString("x") + "::1", now.AddMinutes(-10).AddSeconds(i % 60)));
        c.Add(E("203.0.113.77", now));                                                                // a newcomer into a full table
        c.Add(E("203.0.113.77", now));
        Assert.True(c.Overflow >= ClientCounters.MaxClients / 10);
        Assert.Equal(2, c.Snapshot(now).Single(x => x.Client == "203.0.113.77").Requests);            // it is counted, the old ones made room
    }
}
