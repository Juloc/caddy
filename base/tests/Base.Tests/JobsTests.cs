using System.Collections.Concurrent;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Base.Tests;

/// <summary>
/// The durable job queue (decision 739) against a throwaway PostgreSQL: a job is queued once per (kind, key) inside the caller's transaction, a failing handler is tried again with a back-off and then failed, a job whose lease ran
/// out is taken again, two workers never run the same job (FOR UPDATE SKIP LOCKED), and an app that does not opt in has no worker and no use of the table. The clock is the test's own; the workers are run by hand.
/// </summary>
public class JobsTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TestDb _db = null!;
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));

    public async ValueTask InitializeAsync() => _db = await TestDb.CreateAsync();

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private sealed class Handler(string kind, Func<JobContext, CancellationToken, Task>? run = null, int maxTries = 3, TimeSpan? lease = null) : IJobHandler
    {
        public string Kind => kind;
        public int MaxTries => maxTries;
        public TimeSpan Lease => lease ?? Jobs.DefaultLease;
        public ConcurrentQueue<JobContext> Runs { get; } = new();

        public async Task RunAsync(JobContext job, CancellationToken ct)
        {
            Runs.Enqueue(job);
            if (run is not null) await run(job, ct);
        }
    }

    private Jobs On => new(true, _clock);

    private JobWorker Worker(params IJobHandler[] handlers) => new(_db.Data, handlers, _clock, NullLogger<JobWorker>.Instance);

    private async Task<bool> QueueAsync(string kind, string key, object? payload = null, DateTimeOffset? runAfter = null, bool commit = true, Jobs? jobs = null)
    {
        await using var tx = await SqlTx.BeginAsync(_db.Data, Ct);
        var queued = await (jobs ?? On).QueueAsync(tx, kind, key, payload, runAfter, Ct);
        if (commit) await tx.CommitAsync(Ct); else await tx.RollbackAsync();
        return queued;
    }

    private async Task<JobCounts> CountsAsync()
    {
        await using var read = new SqlScope(_db.Data);
        return await On.CountsAsync(read, "t", Ct);
    }

    private Task<string> StateAsync(string key = "k1", string kind = "t") => _db.ScalarAsync<string>("select state from jobs where kind = $1 and key = $2", kind, key);

    private Task<int> TriesAsync(string key = "k1", string kind = "t") => _db.ScalarAsync<int>("select tries from jobs where kind = $1 and key = $2", kind, key);

    private async Task<DateTimeOffset> RunAfterAsync(string key = "k1") => new(DateTime.SpecifyKind(await _db.ScalarAsync<DateTime>("select run_after from jobs where key = $1", key), DateTimeKind.Utc));

    [Fact]
    public async Task A_job_is_queued_once_per_kind_and_key_and_queued_again_only_after_it_is_over()
    {
        Assert.True(await QueueAsync("t", "k1", new { size = 256 }));
        Assert.False(await QueueAsync("t", "k1", new { size = 999 }));                          // waiting: adds nothing, keeps the first payload
        Assert.True(await QueueAsync("other", "k1"));                                          // the key is unique per kind
        Assert.Equal(2L, await _db.ScalarAsync<long>("select count(*) from jobs"));
        Assert.Equal(256, await _db.ScalarAsync<int>("select (payload->>'size')::int from jobs where kind = 't'"));

        var handler = new Handler("t", async (job, ct) => Assert.False(await QueueAsync("t", job.Key)));       // running: the same job asked for again adds nothing
        var worker = Worker(handler);
        Assert.True(await worker.RunOnceAsync(Ct));
        Assert.Equal("done", await StateAsync());
        Assert.False(await worker.RunOnceAsync(Ct));

        Assert.True(await QueueAsync("t", "k1", new { size = 1600 }));                         // done: the work can be asked for again
        Assert.Equal("waiting", await StateAsync());
        Assert.Equal(0, await TriesAsync());
        Assert.Equal(1600, await _db.ScalarAsync<int>("select (payload->>'size')::int from jobs where kind = 't'"));
        Assert.Equal(2L, await _db.ScalarAsync<long>("select count(*) from jobs"));
    }

    [Fact]
    public async Task A_job_is_part_of_the_callers_transaction_and_a_wrong_call_stores_nothing()
    {
        Assert.True(await QueueAsync("t", "rolled-back", commit: false));
        Assert.Equal(0L, await _db.ScalarAsync<long>("select count(*) from jobs"));
        Assert.True(await QueueAsync("t", "committed"));
        Assert.Equal(1L, await _db.ScalarAsync<long>("select count(*) from jobs"));

        await Assert.ThrowsAsync<ArgumentException>(() => QueueAsync("Bad Kind", "k"));
        await Assert.ThrowsAsync<ArgumentException>(() => QueueAsync("", "k"));
        await Assert.ThrowsAsync<ArgumentException>(() => QueueAsync("t", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => QueueAsync("t", new string('k', 201)));
        await Assert.ThrowsAsync<ArgumentException>(() => QueueAsync("t", "big", new string('x', Jobs.MaxPayloadBytes + 1)));
        Assert.Equal(1L, await _db.ScalarAsync<long>("select count(*) from jobs"));

        // an app that did not opt in cannot queue
        await Assert.ThrowsAsync<InvalidOperationException>(() => QueueAsync("t", "off", jobs: new Jobs(false, _clock)));
        Assert.Equal(1L, await _db.ScalarAsync<long>("select count(*) from jobs"));
    }

    [Fact]
    public async Task A_due_job_runs_with_its_payload_and_one_that_is_not_yet_due_waits_for_its_time()
    {
        await QueueAsync("t", "later", new { name = "x", n = 7 }, runAfter: _clock.GetUtcNow().AddMinutes(10));
        var handler = new Handler("t");
        var worker = Worker(handler);
        Assert.False(await worker.RunOnceAsync(Ct));
        Assert.Empty(handler.Runs);
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(await worker.RunOnceAsync(Ct));
        var job = Assert.Single(handler.Runs);
        Assert.Equal(("t", "later", 1), (job.Kind, job.Key, job.Tries));
        Assert.Equal(7, job.Payload.GetProperty("n").GetInt32());
        Assert.Equal("x", job.PayloadAs<Dictionary<string, JsonElement>>()!["name"].GetString());
        Assert.Equal("done", await StateAsync("later"));
        Assert.Equal(new JobCounts(0, 0, 1, 0), await CountsAsync());
    }

    [Fact]
    public async Task A_failing_handler_is_tried_again_with_a_back_off_and_then_the_job_is_failed()
    {
        await QueueAsync("t", "k1");
        var handler = new Handler("t", (_, _) => throw new InvalidOperationException("the disk is full"));
        var worker = Worker(handler);

        Assert.True(await worker.RunOnceAsync(Ct));                                            // run 1
        Assert.Equal(("waiting", 1), (await StateAsync(), await TriesAsync()));
        Assert.Equal(_clock.GetUtcNow().AddSeconds(30), await RunAfterAsync());
        Assert.Contains("InvalidOperationException: the disk is full", await _db.ScalarAsync<string>("select last_error from jobs"));
        Assert.False(await worker.RunOnceAsync(Ct));                                           // not yet
        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.False(await worker.RunOnceAsync(Ct));
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(await worker.RunOnceAsync(Ct));                                            // run 2
        Assert.Equal(("waiting", 2), (await StateAsync(), await TriesAsync()));
        Assert.Equal(_clock.GetUtcNow().AddMinutes(2), await RunAfterAsync());
        _clock.Advance(TimeSpan.FromMinutes(2));

        Assert.True(await worker.RunOnceAsync(Ct));                                            // run 3 of 3: failed
        Assert.Equal(("failed", 3), (await StateAsync(), await TriesAsync()));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await worker.RunOnceAsync(Ct));
        Assert.Equal(3, handler.Runs.Count);
        Assert.Equal(new JobCounts(0, 0, 0, 1), await CountsAsync());

        Assert.True(await QueueAsync("t", "k1"));                                              // asked for again: a fresh start
        Assert.Equal(("waiting", 0, ""), (await StateAsync(), await TriesAsync(), await _db.ScalarAsync<string>("select coalesce(last_error, '') from jobs")));

        Assert.Equal([30.0, 120.0, 480.0, 1920.0, 3600.0, 3600.0], new[] { 1, 2, 3, 4, 5, 50 }.Select(t => JobWorker.Backoff(t).TotalSeconds));
    }

    [Fact]
    public async Task A_job_that_succeeds_after_a_failure_is_done_and_keeps_no_error()
    {
        await QueueAsync("t", "k1");
        var handler = new Handler("t", (job, _) => job.Tries < 2 ? throw new IOException("busy") : Task.CompletedTask);
        var worker = Worker(handler);
        await worker.RunOnceAsync(Ct);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await worker.RunOnceAsync(Ct);
        Assert.Equal(("done", 2, ""), (await StateAsync(), await TriesAsync(), await _db.ScalarAsync<string>("select coalesce(last_error, '') from jobs")));
    }

    [Fact]
    public async Task A_running_job_whose_lease_ran_out_is_taken_again_and_one_whose_lease_holds_is_left_alone()
    {
        await QueueAsync("t", "died");
        await QueueAsync("t", "busy");
        var now = _clock.GetUtcNow();
        // what a process that was killed in the middle of a run leaves behind: running, with the lease it took
        await _db.ExecAsync("update jobs set state = 'running', tries = 1, leased_until = $2 where key = 'died'", "died", now.AddMinutes(-1));
        await _db.ExecAsync("update jobs set state = 'running', tries = 1, leased_until = $2 where key = 'busy'", "busy", now.AddMinutes(10));
        var handler = new Handler("t");
        var worker = Worker(handler);
        Assert.True(await worker.RunOnceAsync(Ct));
        Assert.False(await worker.RunOnceAsync(Ct));                                           // the other one is still somebody's
        var job = Assert.Single(handler.Runs);
        Assert.Equal(("died", 2), (job.Key, job.Tries));
        Assert.Equal("done", await StateAsync("died"));
        Assert.Equal("running", await StateAsync("busy"));
        _clock.Advance(TimeSpan.FromMinutes(11));                                              // its lease runs out too
        Assert.True(await worker.RunOnceAsync(Ct));
        Assert.Equal("done", await StateAsync("busy"));
    }

    [Fact]
    public async Task A_job_that_was_lost_as_often_as_it_may_be_tried_is_failed_without_running_again()
    {
        await QueueAsync("t", "poison");
        await _db.ExecAsync("update jobs set state = 'running', tries = 3, leased_until = $1", _clock.GetUtcNow().AddMinutes(-1));
        var handler = new Handler("t", maxTries: 3);
        Assert.True(await Worker(handler).RunOnceAsync(Ct));
        Assert.Empty(handler.Runs);
        Assert.Equal("failed", await StateAsync("poison"));
    }

    [Fact]
    public async Task A_run_that_outlasts_its_lease_is_cancelled_and_counts_as_a_failure()
    {
        await QueueAsync("t", "slow");
        var handler = new Handler("t", async (_, ct) => await Task.Delay(Timeout.Infinite, ct), lease: TimeSpan.FromMilliseconds(150));
        Assert.True(await Worker(handler).RunOnceAsync(Ct));
        Assert.Equal(("waiting", 1), (await StateAsync("slow"), await TriesAsync("slow")));
        Assert.Contains("lease ran out", await _db.ScalarAsync<string>("select last_error from jobs"));
    }

    [Fact]
    public async Task When_the_server_stops_the_running_job_goes_back_as_if_it_had_not_been_tried()
    {
        await QueueAsync("t", "k1");
        using var stop = new CancellationTokenSource();
        var handler = new Handler("t", async (_, ct) => { await stop.CancelAsync(); await Task.Delay(Timeout.Infinite, ct); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker(handler).RunOnceAsync(stop.Token));
        Assert.Equal(("waiting", 0), (await StateAsync(), await TriesAsync()));
        Assert.True(await Worker(new Handler("t")).RunOnceAsync(Ct));                           // and the next start runs it
        Assert.Equal("done", await StateAsync());
    }

    [Fact]
    public async Task A_job_of_a_kind_without_a_handler_is_left_alone_and_two_handlers_for_one_kind_stop_the_start()
    {
        await QueueAsync("elsewhere", "k1");
        Assert.False(await Worker(new Handler("t")).RunOnceAsync(Ct));
        Assert.False(await Worker().RunOnceAsync(Ct));
        Assert.Equal("waiting", await StateAsync(kind: "elsewhere"));
        Assert.Throws<ArgumentException>(() => Worker(new Handler("t"), new Handler("t")));
    }

    [Fact]
    public async Task A_job_that_another_worker_has_locked_is_skipped_and_taken_when_it_is_free()
    {
        await QueueAsync("t", "k1");
        var handler = new Handler("t");
        var worker = Worker(handler);
        await using (var other = await SqlTx.BeginAsync(_db.Data, Ct))
        {
            // the other worker is between its select and its update
            var locked = await other.QueryAsync(JobStore.DueSql, static r => r.GetInt64(0), Ct, _clock.GetUtcNow(), new[] { "t" });
            Assert.Single(locked);
            Assert.False(await worker.RunOnceAsync(Ct));                                       // SKIP LOCKED: not waited for, not run
            Assert.Empty(handler.Runs);
            await other.RollbackAsync();
        }
        Assert.True(await worker.RunOnceAsync(Ct));
        Assert.Single(handler.Runs);
    }

    [Fact]
    public async Task Two_workers_at_once_run_every_job_exactly_once()
    {
        const int Count = 60;
        for (var i = 0; i < Count; i++) await QueueAsync("t", $"k{i}");
        var seen = new ConcurrentDictionary<string, int>();
        var finished = 0;
        Handler Make() => new("t", async (job, _) =>
        {
            seen.AddOrUpdate(job.Key, 1, (_, n) => n + 1);
            await Task.Delay(2);
            Interlocked.Increment(ref finished);
        });
        var (a, b) = (Make(), Make());
        async Task Loop(JobWorker w) { while (await w.RunOnceAsync(Ct)) { } }
        await Task.WhenAll(Loop(Worker(a)), Loop(Worker(b)), Loop(Worker(a)));
        Assert.Equal(Count, seen.Count);
        Assert.All(seen, kv => Assert.Equal(1, kv.Value));
        Assert.Equal(Count, Volatile.Read(ref finished));
        Assert.Equal(new JobCounts(0, 0, Count, 0), await CountsAsync());
    }

    [Fact]
    public async Task Done_jobs_are_deleted_after_a_week_and_failed_ones_after_a_month()
    {
        foreach (var key in new[] { "d-old", "d-new", "f-old", "f-mid" }) await QueueAsync("t", key);
        var now = _clock.GetUtcNow();
        await _db.ExecAsync("update jobs set state = 'done', updated_at = $1 where key = 'd-old'", now.AddDays(-8));
        await _db.ExecAsync("update jobs set state = 'done', updated_at = $1 where key = 'd-new'", now.AddDays(-6));
        await _db.ExecAsync("update jobs set state = 'failed', updated_at = $1 where key = 'f-old'", now.AddDays(-31));
        await _db.ExecAsync("update jobs set state = 'failed', updated_at = $1 where key = 'f-mid'", now.AddDays(-20));
        Assert.Equal(2, await Worker().PurgeAsync(Ct));
        Assert.Equal(["d-new", "f-mid"], (await _db.Data.QueryAsync("select key from jobs order by key", r => r.GetString(0), Ct)).ToArray());
    }

    [Fact]
    public async Task An_app_that_does_not_ask_for_the_queue_has_no_worker_and_one_that_does_has_one()
    {
        await using (var off = await StartAppKit.StartAsync(_db))
        {
            Assert.Empty(off.App.Services.GetServices<IHostedService>().OfType<JobWorker>());
            var jobs = off.App.Services.GetRequiredService<Jobs>();
            await using var tx = await SqlTx.BeginAsync(_db.Data, Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await jobs.QueueAsync(tx, "t", "k1", ct: Ct));
        }
        Assert.Equal(0L, await _db.ScalarAsync<long>("select count(*) from jobs"));
        await using var on = await StartAppKit.StartAsync(_db, options: o => o with { UsesJobs = true });
        Assert.Single(on.App.Services.GetServices<IHostedService>().OfType<JobWorker>());
        var queue = on.App.Services.GetRequiredService<Jobs>();
        await using var tx2 = await SqlTx.BeginAsync(_db.Data, Ct);
        Assert.True(await queue.QueueAsync(tx2, "t", "k1", ct: Ct));
        await tx2.CommitAsync(Ct);
    }
}
