using Base.Core;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Statistics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The fixes of the review of 13 Dec 2026 to the reader of the access log (R1, R3).</summary>
public sealed class StatsReaderFixTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-srf-" + Guid.NewGuid().ToString("N"));
    public StatsReaderFixTests(TestDb t) { _t = t; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string Line(string ip, string path, int status) =>
        "{\"ts\":" + (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
        + ",\"request\":{\"remote_ip\":\"" + ip + "\",\"host\":\"h\",\"uri\":\"" + path + "\",\"headers\":{\"User-Agent\":[\"Firefox\"]}},\"status\":" + status + "}\n";

    [Fact]
    public async Task A_write_that_fails_does_not_stop_protection_or_the_live_ring_and_the_retry_counts_no_line_twice()   // R1
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate blocks, block_trusted, security_events, log_checkpoints, instance_settings, ddns_jobs, owner_addresses, fixed_addresses, seen_signins", default);
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var settings = new SettingsStore(_t.Db);
        var blocks = new BlockService(_t.Db, settings, clock, NullLogger<BlockService>.Instance) { FilePath = Path.Combine(_dir, "blocklist.txt") };
        var protection = new ProtectionService(_t.Db, blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        var dbFile = Path.Combine(_dir, "stats.duckdb"); var log = Path.Combine(_dir, "access.json");
        using var store = new StatsStore(_t.Db, clock, dbFile);
        var reader = new AccessLogReader(store, protection, settings, clock, NullLogger<AccessLogReader>.Instance) { File = log };

        await File.WriteAllTextAsync(log, Line("198.51.100.9", "/", 200), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // the file and its tables exist now
        Assert.Equal(1, reader.Meters.Lines);

        void Sql(string sql) { using var c = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + dbFile); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Sql("alter table requests rename to requests_away");                                   // the next write fails (not for memory)
        await File.AppendAllTextAsync(log, string.Concat(Enumerable.Range(0, 3).Select(_ => Line("198.51.100.50", "/.env", 404))), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // does not throw
        Assert.Equal(4, reader.Recent().Count);                                                // the ring got the lines anyway
        Assert.Equal(1, reader.Meters.Lines);                                                  // the file did not

        Sql("alter table requests_away rename to requests");
        await File.AppendAllTextAsync(log, string.Concat(Enumerable.Range(0, 2).Select(_ => Line("198.51.100.50", "/.env", 404))), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // the retry: the same 3 lines and 2 new ones
        Assert.Equal(6, reader.Recent().Count);                                                // once each
        Assert.Equal(6, reader.Meters.Lines);
        var hit = Assert.Single(await protection.EvaluateAsync(TestContext.Current.CancellationToken));
        Assert.Equal(5, hit.Hits.Single(h => h.Rule == "scanner").A);                          // five scanner requests, not eight
    }

    [Theory]
    [InlineData("""{"ts":"x","request":{"remote_ip":5,"host":"a"},"status":200}""")]
    [InlineData("""{"ts":1e300,"request":{"remote_ip":"198.51.100.1","host":"a"},"status":200}""")]
    public void A_line_with_a_field_of_the_wrong_kind_or_a_time_out_of_range_is_nothing_and_not_an_exception(string line) => Assert.Null(AccessLine.TryParse(line));

    [Fact]
    public void The_smallest_batch_holds_two_lines_of_the_limit_so_a_long_line_still_passes_after_halving()   // R3
    {
        Assert.True(AccessLogReader.MinBatch >= 2 * LogTail.MaxLine);
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "long.json");
        File.WriteAllText(file, Line("198.51.100.9", "/" + new string('a', 40 << 10), 200));   // a line of 40 KiB, under the limit of 64 KiB
        var r = LogTail.Read(file, null, null, AccessLogReader.MinBatch);
        Assert.Single(r.Lines); Assert.Equal(0, r.Skipped); Assert.True(r.Checkpoint.Offset > 40 << 10);
    }
}
