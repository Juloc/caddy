using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// The jobs with steps (decision 785), security side only: the door <c>GET /api/jobs/v1</c> needs a key that holds the scope <c>jobs</c> (no key, a wrong one, a key of another scope and a session cookie are all 401), a <c>since</c> and a <c>job</c> never
/// bring the events of another run, and everything a run reported is still there for a new store on the same database (a restart). Throwaway values only, a throwaway database.
/// </summary>
public sealed class JobRunTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(TestDb Db, StartAppKit Kit, string Key)> StartAsync()
    {
        var db = await TestDb.CreateAsync();
        var kit = await StartAppKit.StartAsync(db, options: o => o with { Connect = new ConnectOptions { Scopes = [ConnectScope.Tools, ConnectScope.Jobs] } });
        var key = ConnectRules.NewKey();
        await db.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://hub.example', 'The hub', 'https://hub.example/back', $2, $3, now(), 'ai', 'https://app.example')",
            Guid.NewGuid(), new[] { "jobs" }, ConnectRules.Hash(key));
        return (db, kit, key);
    }

    private static HttpRequestMessage Get(string url, string? bearer, string? cookie = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        if (bearer is not null) r.Headers.TryAddWithoutValidation("Authorization", bearer);
        if (cookie is not null) r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + cookie);
        return r;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> AskAsync(StartAppKit kit, string url, string? bearer)
    {
        var res = await kit.Client.SendAsync(Get(url, bearer), Ct);
        var text = await res.Content.ReadAsStringAsync(Ct);
        return (res.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    [Fact]
    public async Task The_door_needs_a_key_with_the_scope_jobs_and_nothing_else_opens_it()
    {
        var (db, kit, key) = await StartAsync();
        await using var kitScope = kit; await using var dbScope = db;
        var runs = kit.App.Services.GetRequiredService<JobRuns>();
        var id = await runs.StartAsync("update", "Update Calendar", [new("pull", 3)], ct: Ct);
        var person = await kit.AddPersonAsync("root", "admin");
        var url = JobPaths.Events + "?job=" + id;

        Assert.Equal(HttpStatusCode.OK, (await AskAsync(kit, url, "Bearer " + key)).Status);
        foreach (var bad in new string?[] { null, "Bearer", "Bearer wrong", "Bearer " + key + "x", "Basic " + key, key })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(kit, url, bad)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(kit, JobPaths.Events, bad)).Status);       // the list too
        }
        // a session alone, even an admin's, opens nothing here
        var asCookie = await kit.Client.SendAsync(Get(url, null, person.Token), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, asCookie.StatusCode);
        // a valid key of ANOTHER scope is refused (and says nothing of the job)
        var other = ConnectRules.NewKey();
        await db.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://other.example', 'Other', 'https://other.example/back', $2, $3, now(), 'ai', 'https://app.example')",
            Guid.NewGuid(), new[] { "tools" }, ConnectRules.Hash(other));
        var refused = await kit.Client.SendAsync(Get(url, "Bearer " + other), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.DoesNotContain("Update Calendar", await refused.Content.ReadAsStringAsync(Ct));
        // it only reads: no other method is a way in
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            var r = new HttpRequestMessage(method, url);
            r.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            Assert.NotEqual(HttpStatusCode.OK, (await kit.Client.SendAsync(r, Ct)).StatusCode);
        }
        // a revoked key stops at once
        await db.ExecAsync("update connected_apps set revoked_at = now()");
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(kit, url, "Bearer " + key)).Status);
    }

    [Fact]
    public async Task The_door_is_not_a_tool_of_the_ai_door()
    {
        Assert.Equal(DoorProof.Key, RawDoors.All.Single(d => d.Path == JobPaths.Events).Proof);
        Assert.DoesNotContain(typeof(JobRuns).GetMethods(), m => m.GetCustomAttributes(typeof(ToolAttribute), false).Length > 0);
    }

    [Fact]
    public async Task A_job_and_a_since_never_bring_the_events_of_another_run()
    {
        var (db, kit, key) = await StartAsync();
        await using var kitScope = kit; await using var dbScope = db;
        var runs = kit.App.Services.GetRequiredService<JobRuns>();
        var a = await runs.StartAsync("update", "Run A", [new("alpha-step")], ct: Ct);
        var b = await runs.StartAsync("update", "Run B", [new("beta-step")], ct: Ct);
        await runs.StepAsync(a, "alpha-step", "running", Ct);
        await runs.StepAsync(b, "beta-step", "running", Ct);
        await runs.ProgressAsync(b, "beta-step", 5, 10, "MB", Ct);
        Assert.False(await runs.StepAsync(a, "beta-step", "done", Ct));           // a step of another run is no step of this one: nothing is written
        Assert.Single(await runs.ReadAsync(a, 0, Ct));
        Assert.Equal(2, (await runs.ReadAsync(b, 0, Ct)).Count);

        var (status, forA) = await AskAsync(kit, JobPaths.Events + "?job=" + a + "&since=0", "Bearer " + key);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.All(forA.GetProperty("events").EnumerateArray(), e => Assert.Equal("alpha-step", e.GetProperty("step").GetString()));
        Assert.Equal(1, forA.GetProperty("events").GetArrayLength());
        // a seq of the other run (2 exists for B only) asks nothing of A
        var (_, past) = await AskAsync(kit, JobPaths.Events + "?job=" + a + "&since=1", "Bearer " + key);
        Assert.Equal(0, past.GetProperty("events").GetArrayLength());
        var (_, forB) = await AskAsync(kit, JobPaths.Events + "?job=" + b + "&since=1", "Bearer " + key);
        Assert.Equal(1, forB.GetProperty("events").GetArrayLength());
        Assert.Equal("progress", forB.GetProperty("events")[0].GetProperty("kind").GetString());
        // the list holds the runs, never their events
        var (listStatus, list) = await AskAsync(kit, JobPaths.Events + "?since=0", "Bearer " + key);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.Equal(2, list.GetProperty("jobs").GetArrayLength());
        Assert.False(list.TryGetProperty("events", out _));
        // the numbers are numbers: nothing else reaches the statement, and an unknown run is a plain 404
        foreach (var bad in new[] { "since=-1", "since=1;drop", "since=x", "since=1&since=2", "job=abc", "job=-1", "job=1&job=2", "wait=x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(kit, JobPaths.Events + "?" + bad, "Bearer " + key)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(kit, JobPaths.Events + "?job=999999", "Bearer " + key)).Status);
        // the events of a run are numbered from 1 within the run
        Assert.Equal(1, (await runs.ReadAsync(a, 0, Ct))[0].Seq);
        Assert.Equal(1, (await runs.ReadAsync(b, 0, Ct))[0].Seq);
    }

    [Fact]
    public async Task What_a_run_reported_is_still_there_for_a_new_store_after_a_restart()
    {
        await using var db = await TestDb.CreateAsync();
        var clock = TimeProvider.System;
        var first = new JobRuns(db.Data, clock);
        var id = await first.StartAsync("update", "Update Calendar", [new("pull", 3), new("restart", 1)], "calendar", "someone", Ct);
        await first.StepAsync(id, "pull", "running", Ct);
        await first.ProgressAsync(id, "pull", 60, 100, "MB", Ct);
        await first.StepAsync(id, "pull", "done", Ct);
        await first.StepAsync(id, "restart", "running", Ct);
        await first.GapAsync(id, "Calendar restarts", 20, Ct);
        var other = await first.StartAsync("import", "Import", [], ct: Ct);                  // running, no gap: the app stopped under it
        var done = await first.StartAsync("import", "Old import", [], ct: Ct);
        await first.EndAsync(done, "ok", Ct);

        var second = new JobRuns(db.Data, clock);                                            // the process is new, the database is the same
        var (run, view) = (await second.ReadViewAsync(id, Ct))!.Value;
        Assert.Equal("Update Calendar", run.Title);
        Assert.Equal("calendar", run.Subject);
        Assert.Equal(5, run.LastSeq);
        Assert.Equal(["pull", "restart"], run.Steps.Select(s => s.Key));
        Assert.Equal(5, view.Seq);
        Assert.Equal("Calendar restarts", view.Gap!.What);
        Assert.Equal(20, view.Gap.Seconds);
        Assert.Equal("restart", view.Current!.Key);
        Assert.Equal(0.75, view.Fraction, 3);                                                // pull whole (weight 3 of 4)
        Assert.Equal(["step", "progress", "step", "step", "gap"], (await second.ReadAsync(id, 0, Ct)).Select(e => e.Kind));
        Assert.Equal(2, (await second.ReadAsync(id, 3, Ct)).Count);                          // from its last seq it gets exactly the rest

        // the start of the new process: a run that announced its gap is continued, any other is ended as interrupted
        Assert.Equal(1, await second.MarkInterruptedAsync(ct: Ct));
        Assert.Equal("running", (await second.FindAsync(id, Ct))!.State);
        Assert.Equal("failed", (await second.FindAsync(other, Ct))!.State);
        Assert.Equal("interrupted", (await second.FindAsync(other, Ct))!.Outcome);
        Assert.True(await second.StepAsync(id, "restart", "done", Ct));
        Assert.True(await second.EndAsync(id, "ok", Ct));
        Assert.False(await second.StepAsync(id, "restart", "done", Ct));                     // an ended run takes nothing more
        Assert.False(await second.EndAsync(id, "failed", Ct));
        var (_, ended) = (await second.ReadViewAsync(id, Ct))!.Value;
        Assert.Equal("ok", ended.State);
        Assert.Null(ended.Gap);
        Assert.Equal(1.0, ended.Fraction);
        // the list moves with every event: a cursor sees only what changed after it
        var all = await second.ListAsync(0, Ct);
        Assert.Equal(3, all.Runs.Count);
        Assert.Empty((await second.ListAsync(all.Cursor, Ct)).Runs);
    }

    [Fact]
    public async Task A_run_feeds_the_activity_ring_and_a_wait_returns_when_news_comes()
    {
        await using var db = await TestDb.CreateAsync();
        var activity = new ActivityList();
        var runs = new JobRuns(db.Data, TimeProvider.System, activity);
        var person = Guid.NewGuid();
        var id = await runs.StartAsync("update", "Update Calendar", [new("pull", 1), new("restart", 1)], actor: person.ToString(), ct: Ct);
        Assert.Equal("Update Calendar", activity.For(person).Single().Label);
        Assert.Empty(activity.For(Guid.NewGuid()));                                           // the person's own run is not shown to others
        await runs.StartAsync("update", "Update Notes", [new("pull", 1)], null, "docker-app", Ct);
        Assert.DoesNotContain(activity.For(Guid.NewGuid()), a => a.Label == "Update Notes");   // a run of the app itself is not in anybody's ring
        await runs.ProgressAsync(id, "pull", 1, 2, null, Ct);
        Assert.Equal(25, activity.For(person).Single().Percent);
        var wait = runs.WaitAsync(async c => (await runs.ReadAsync(id, 1, c)) is { Count: > 0 } l ? l : null, TimeSpan.FromSeconds(10), Ct);
        await Task.Delay(100, Ct);
        Assert.False(wait.IsCompleted);
        await runs.StepAsync(id, "pull", "done", Ct);
        Assert.Single((await wait.WaitAsync(TimeSpan.FromSeconds(5), Ct))!);
        await runs.EndAsync(id, "ok", Ct);
        Assert.Empty(activity.For(person));
    }

    [Fact]
    public async Task The_cursor_never_skips_a_change_that_is_still_in_flight()
    {
        await using var db = await TestDb.CreateAsync();
        var runs = new JobRuns(db.Data, TimeProvider.System);
        var one = await runs.StartAsync("update", "One", [new("a")], ct: Ct);
        var two = await runs.StartAsync("update", "Two", [new("b")], ct: Ct);
        var before = await runs.ListAsync(0, Ct);
        Assert.Equal(2, before.Runs.Count);

        // transaction A writes run one (its change number is taken) and does not commit yet
        await using var a = await db.Data.OpenConnectionAsync(Ct);
        await using var tx = await a.BeginTransactionAsync(Ct);
        await using (var cmd = new NpgsqlCommand("update job_runs set last_seq = last_seq + 1 where id = $1", a, tx) { Parameters = { new() { Value = one } } })
            await cmd.ExecuteNonQueryAsync(Ct);
        // B (another connection) wants to write run two and would get the next number: it has to wait for A, so no later change is visible before A's
        var b = runs.StepAsync(two, "b", "running", Ct);
        await Task.Delay(500, Ct);
        Assert.False(b.IsCompleted);
        Assert.Empty((await runs.ListAsync(before.Cursor, Ct)).Runs);

        await tx.CommitAsync(Ct);
        Assert.True(await b.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        var after = await runs.ListAsync(before.Cursor, Ct);
        Assert.Equal([one, two], after.Runs.Select(r => r.Id));                              // A's change first, B's after it, none lost
        Assert.True(after.Runs[0].Change < after.Runs[1].Change);
    }

    [Fact]
    public async Task A_gap_nobody_came_back_to_ends_as_interrupted_at_the_start_and_on_read()
    {
        await using var db = await TestDb.CreateAsync();
        var t = new ManualTime(new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        var runs = new JobRuns(db.Data, t);
        var old = await runs.StartAsync("update", "Old gap", [new("a")], ct: Ct);
        await runs.GapAsync(old, "Calendar restarts", 20, Ct);
        var old2 = await runs.StartAsync("update", "Old gap too", [new("a")], ct: Ct);
        await runs.GapAsync(old2, "Calendar restarts", 20, Ct);
        t.Advance(TimeSpan.FromMinutes(9));
        var fresh = await runs.StartAsync("update", "Fresh gap", [new("a")], ct: Ct);
        await runs.GapAsync(fresh, "Notes restarts", 20, Ct);
        t.Advance(TimeSpan.FromMinutes(2));                                                   // old: 11 minutes, fresh: 2

        // on read: a second store (a new process) that reads the old run sees it ended; the fresh one is kept
        var reader = new JobRuns(db.Data, t);
        Assert.Equal("interrupted", (await reader.FindAsync(old, Ct))!.Outcome);
        Assert.Equal("failed", (await reader.FindAsync(old, Ct))!.State);
        Assert.Equal("running", (await reader.FindAsync(fresh, Ct))!.State);
        // at the start: the other old gap is not continued either, the fresh one is
        var started = new JobRuns(db.Data, t);
        Assert.Equal(0, await started.MarkInterruptedAsync(ct: Ct));                         // old2 was already ended by the read of reader (same database)
        Assert.Equal("interrupted", (await started.FindAsync(old2, Ct))!.Outcome);
        Assert.Equal("running", (await started.FindAsync(fresh, Ct))!.State);
        // the start itself, without a read before it
        var start2 = await runs.StartAsync("update", "Gap at start", [new("a")], ct: Ct);
        await runs.GapAsync(start2, "Calendar restarts", 20, Ct);
        t.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(2, await new JobRuns(db.Data, t).MarkInterruptedAsync(ct: Ct));         // this one and the fresh one of before, now 13 minutes old; none is continued
        Assert.Equal("interrupted", (await new JobRuns(db.Data, t).FindAsync(start2, Ct))!.Outcome);
    }

    [Fact]
    public async Task The_cleanup_removes_old_ended_runs_but_keeps_the_newest_200_and_every_running_one()
    {
        await using var db = await TestDb.CreateAsync();
        var t = new ManualTime(new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        var runs = new JobRuns(db.Data, t);
        var running = await runs.StartAsync("update", "Still running", [], ct: Ct);
        await db.ExecAsync("insert into job_runs (kind, title, state, outcome, created_at, finished_at) select 'import', 'Old ' || g, 'ok', 'ok', $1, $1 from generate_series(1, 250) g", t.GetUtcNow());
        t.Advance(TimeSpan.FromDays(10));
        Assert.Equal(0, await runs.CleanupAsync(Ct));                                          // nothing is older than 30 days
        t.Advance(TimeSpan.FromDays(25));
        Assert.Equal(50, await runs.CleanupAsync(Ct));                                         // 250 ended, 200 are kept
        Assert.Equal(200, await db.Data.ScalarAsync<long>("select count(*) from job_runs where state = 'ok'", Ct));
        Assert.Equal("Old 250", (await db.Data.ScalarAsync<string>("select title from job_runs where state = 'ok' order by id desc limit 1", Ct)));
        Assert.Equal("Old 51", (await db.Data.ScalarAsync<string>("select title from job_runs where state = 'ok' order by id limit 1", Ct)));
        Assert.Equal("running", (await runs.FindAsync(running, Ct))!.State);
        Assert.Equal(0, await runs.CleanupAsync(Ct));
    }

    [Fact]
    public async Task The_door_waits_at_most_8_at_a_time_for_one_key_and_16_in_all_and_the_pages_have_their_own_48()
    {
        await using var db = await TestDb.CreateAsync();
        var runs = new JobRuns(db.Data, TimeProvider.System);
        Task<string?> Wait(string? key, int seconds = 20) => runs.WaitAsync<string>(_ => Task.FromResult<string?>(null), TimeSpan.FromSeconds(seconds), Ct, key);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<string?> Held(string? key) => runs.WaitAsync<string>(_ => Task.FromResult<string?>(null), TimeSpan.FromSeconds(20), stop.Token, key);
        var mine = Enumerable.Range(0, JobRuns.DoorKeyWaiters).Select(_ => Held("caller-1")).ToList();
        await Task.Delay(300, Ct);
        Assert.All(mine, w => Assert.False(w.IsCompleted));
        var ninth = Held("caller-1");
        Assert.True(await Task.WhenAny(ninth, Task.Delay(3000, Ct)) == ninth);                // refused at once, empty
        Assert.Null(await ninth);
        var other = Enumerable.Range(0, JobRuns.DoorWaiters - JobRuns.DoorKeyWaiters).Select(_ => Held("caller-2")).ToList();
        await Task.Delay(300, Ct);
        Assert.All(other, w => Assert.False(w.IsCompleted));
        var seventeenth = Held("caller-3");                                                    // 16 door waits are in use by all callers
        Assert.True(await Task.WhenAny(seventeenth, Task.Delay(3000, Ct)) == seventeenth);
        // the pages are not touched by the door's waiters
        var page = Wait(null, 20);
        await Task.Delay(300, Ct);
        Assert.False(page.IsCompleted);
        await stop.CancelAsync();
        await Task.WhenAll(mine.Concat(other).Append(page));
    }

    [Fact]
    public async Task The_door_lists_only_the_runs_of_the_app_itself_and_never_names_an_actor()
    {
        var (db, kit, key) = await StartAsync();
        await using var kitScope = kit; await using var dbScope = db;
        var runs = kit.App.Services.GetRequiredService<JobRuns>();
        var person = Guid.NewGuid();
        var mine = await runs.StartAsync("update", "Update by a person", [new("a")], actor: person.ToString("N"), ct: Ct);
        var app = await runs.StartAsync("update", "Update of the app", [new("a")], actor: "docker-app", ct: Ct);
        var none = await runs.StartAsync("import", "Import", [new("a")], ct: Ct);
        await runs.StepAsync(mine, "a", "running", Ct);

        var (status, list) = await AskAsync(kit, JobPaths.Events + "?since=0", "Bearer " + key);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([app, none], list.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("id").GetInt64()));
        Assert.All(list.GetProperty("jobs").EnumerateArray(), j => Assert.False(j.TryGetProperty("actor", out _)));
        Assert.DoesNotContain(person.ToString(), list.ToString());
        // a run of a person is no job for the door, also when it is asked for by its number
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(kit, JobPaths.Events + "?job=" + mine, "Bearer " + key)).Status);
        var (st, one) = await AskAsync(kit, JobPaths.Events + "?job=" + app, "Bearer " + key);
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.False(one.GetProperty("job").TryGetProperty("actor", out _));
        // the app's own page still sees the actor
        Assert.Equal(person.ToString(), (await runs.FindAsync(mine, Ct))!.Actor);
        Assert.Equal(3, (await runs.ListAsync(0, Ct)).Runs.Count);
        Assert.Equal(2, (await runs.ListAppRunsAsync(0, Ct)).Runs.Count);
    }
}
