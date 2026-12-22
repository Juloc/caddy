using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Base.Tests;

/// <summary>
/// The error reports of an app linked to a hub (decision 784) against the small error door of the tests (<see cref="TestNotifyHub"/>): a 500 from a page is ONE grouped report with the route template and nothing personal, an answer
/// of 503 is a report of its own kind, an exception of a worker has a source and no path, nothing is caught, kept or sent without a hub link that holds the right <c>report</c> (or with the switch off), the POST carries the app key and at most
/// 50 groups, a hub that cannot be reached is tried three times and then forgotten, and the connect asks for the right. The hub itself (JulOS) is not under test.
/// </summary>
public class ErrorReportsTests
{
    private static IResult Boom(string thing) => throw new InvalidOperationException($"cannot handle {thing}");

    private sealed class Faulty : IJobHandler
    {
        public string Kind => "faulty";
        public int MaxTries => 1;
        public async Task RunAsync(JobContext job, CancellationToken ct)
        {
            await Task.Yield();
            throw new InvalidOperationException("the job of ada@example.com failed");
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestNotifyHub Hub;
        private static CancellationToken Ct => TestContext.Current.CancellationToken;
        public T Get<T>() where T : notnull => Kit.App.Services.GetRequiredService<T>();
        public ErrorBuffer Buffer => Get<ErrorBuffer>();
        public ErrorSender Sender => Get<ErrorSender>();

        public static async Task<World> CreateAsync(string[]? scopes = null, bool reports = true)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => o with { ErrorReports = reports },
                map: app =>
                {
                    app.MapGet("/boom/{thing}", (Func<string, IResult>)Boom);
                    app.MapGet("/down/{n}", (string n) => Results.StatusCode(503));
                });
            var w = new World { Db = db, Kit = kit, Hub = await TestNotifyHub.StartAsync() };
            if (reports) await w.Sender.FirstLook;     // the look of the host at its start is over: it cannot flip the link under a test (it ran against the empty database and could land after ours)
            w.Sender.Paused = true;                    // the loop of the host stays out of the way: a test sends by hand, at the moment it chooses
            if (scopes is not null) await w.ConnectAsync(scopes);
            await w.Sender.RefreshAsync(Ct);          // what the loop does at its start and at every round
            return w;
        }

        /// <summary>This app holds the hub's key as a connect makes it (the key store and the connection row with the key's hash), with these rights.</summary>
        public async Task ConnectAsync(string[] scopes, string key = TestNotifyHub.Key)
        {
            await Get<HubKeyStore>().SaveAsync(Hub.Url, null, key, Ct);
            await using var tx = await SqlTx.BeginAsync(Get<DataSources>().Write, Ct);
            await Get<AppConnectionStore>().SaveAsync(tx, Hub.Url, "hub", "Test Hub", Hub.Url, null, scopes, "app-1", null, null, null, ConnectRules.Hash(key), null, null, Ct);
            await tx.CommitAsync(Ct);
        }

        public Task<HttpResponseMessage> GetAsync(string path) => Kit.Client.GetAsync(path, Ct);

        public static JsonElement Reports(TestNotifyHub.Call call) => call.Json.GetProperty("reports");

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_500_from_a_page_is_one_grouped_report_with_the_route_template_and_nothing_personal()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        foreach (var thing in new[] { "ada@example.com", "grace-token-eyJhbGciOiJIUzI1NiJ9", "42" })
            Assert.Equal(HttpStatusCode.InternalServerError, (await w.GetAsync("/boom/" + thing)).StatusCode);
        Assert.Equal(1, w.Buffer.Pending);                                                          // three errors, one fingerprint

        Assert.Equal(1, await w.Sender.FlushAsync(Ct));
        var call = Assert.Single(w.Hub.ErrorCalls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("Bearer " + TestNotifyHub.Key, call.Headers["Authorization"]);
        var r = Assert.Single(World.Reports(call).EnumerateArray().ToList());
        Assert.Equal("exception", r.GetProperty("kind").GetString());
        Assert.Equal("System.InvalidOperationException", r.GetProperty("type").GetString());
        Assert.Equal("/boom/{thing}", r.GetProperty("path").GetString());
        Assert.Equal(500, r.GetProperty("status").GetInt32());
        Assert.Equal(3, r.GetProperty("count").GetInt32());
        Assert.Matches("^[0-9a-f]{16}$", r.GetProperty("fingerprint").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("source").ValueKind);
        Assert.False(string.IsNullOrEmpty(r.GetProperty("appVersion").GetString()));
        Assert.False(string.IsNullOrEmpty(r.GetProperty("baseVersion").GetString()));
        Assert.True(DateTimeOffset.TryParse(r.GetProperty("time").GetString(), out var last) && DateTimeOffset.TryParse(r.GetProperty("firstTime").GetString(), out var first) && first <= last);
        var frames = r.GetProperty("frames").EnumerateArray().Select(f => f.GetString()!).ToList();
        Assert.StartsWith("Base.Tests.ErrorReportsTests.Boom:", frames[0]);
        Assert.All(frames, f => Assert.DoesNotMatch(@"^(System|Microsoft|Npgsql)\.", f));

        foreach (var leak in new[] { "ada@example.com", "example.com", "grace-token", "eyJhbGci", "cannot handle", ".cs", "/boom/42" }) Assert.DoesNotContain(leak, call.Body);
        Assert.Equal(0, w.Buffer.Pending);                                                          // taken by the hub: gone
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Single(w.Hub.ErrorCalls);
    }

    [Fact]
    public async Task An_answer_of_503_without_an_exception_is_a_report_of_its_own_kind_and_a_4xx_is_none()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await w.GetAsync("/down/1")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await w.GetAsync("/down/2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync("/nothing/here")).StatusCode);
        Assert.Equal(1, w.Buffer.Pending);

        await w.Sender.FlushAsync(Ct);
        var r = Assert.Single(World.Reports(Assert.Single(w.Hub.ErrorCalls)).EnumerateArray().ToList());
        Assert.Equal("status", r.GetProperty("kind").GetString());
        Assert.Equal("http.503", r.GetProperty("type").GetString());
        Assert.Equal("/down/{n}", r.GetProperty("path").GetString());
        Assert.Equal(503, r.GetProperty("status").GetInt32());
        Assert.Equal(2, r.GetProperty("count").GetInt32());
        Assert.Equal(0, r.GetProperty("frames").GetArrayLength());
    }

    [Fact]
    public async Task An_exception_of_a_worker_has_a_source_and_no_path_and_a_failing_job_is_one()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        w.Buffer.Worker("SomeWorker", new InvalidOperationException("ada@example.com"));
        w.Buffer.Worker("SomeWorker", new OperationCanceledException());                       // a stop of the server is no error

        // the job queue's worker: a handler that throws is reported with the frames of the handler
        var worker = new JobWorker(w.Get<DataSources>().Write, [new Faulty()], w.Kit.Accounts.Clock, NullLogger<JobWorker>.Instance, w.Buffer);
        await using (var tx = await SqlTx.BeginAsync(w.Get<DataSources>().Write, Ct))
        {
            await new Jobs(true, w.Kit.Accounts.Clock).QueueAsync(tx, "faulty", "k1", null, null, Ct);
            await tx.CommitAsync(Ct);
        }
        Assert.True(await worker.RunOnceAsync(Ct));

        await w.Sender.FlushAsync(Ct);
        var call = Assert.Single(w.Hub.ErrorCalls);
        var reports = World.Reports(call).EnumerateArray().ToList();
        Assert.Equal(2, reports.Count);
        var some = reports.Single(r => r.GetProperty("source").GetString() == "SomeWorker");
        Assert.Equal(JsonValueKind.Null, some.GetProperty("path").ValueKind);
        Assert.Equal(JsonValueKind.Null, some.GetProperty("status").ValueKind);
        var job = reports.Single(r => r.GetProperty("source").GetString() == "JobWorker");
        Assert.Contains(job.GetProperty("frames").EnumerateArray(), f => f.GetString()!.StartsWith("Base.Tests.ErrorReportsTests.Faulty.RunAsync"));
        Assert.DoesNotContain("example.com", call.Body);
    }

    [Fact]
    public async Task Without_a_hub_link_nothing_is_caught_kept_or_sent()
    {
        await using var w = await World.CreateAsync();                                              // no connection at all
        Assert.Equal(HttpStatusCode.InternalServerError, (await w.GetAsync("/boom/x")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await w.GetAsync("/down/1")).StatusCode);
        w.Buffer.Worker("SomeWorker", new InvalidOperationException("x"));
        Assert.False(w.Buffer.On);
        Assert.Equal(0, w.Buffer.Pending);
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Empty(w.Hub.ErrorCalls);
        Assert.Empty(w.Hub.Calls);
    }

    [Fact]
    public async Task A_hub_link_without_the_right_report_or_with_a_key_typed_by_hand_sends_nothing()
    {
        await using var w = await World.CreateAsync(["signin", "notify"]);                          // linked, but the right was not given
        await w.GetAsync("/boom/x");
        Assert.Equal(0, w.Buffer.Pending);
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));

        await w.ConnectAsync(["signin", "report"]);                                                 // now it is given
        await w.Sender.RefreshAsync(Ct);
        await w.GetAsync("/boom/x");
        Assert.Equal(1, w.Buffer.Pending);

        await w.Get<HubKeyStore>().SaveAsync(w.Hub.Url, null, "a-key-typed-by-hand-0000", Ct);      // not the key this connect stored: not ours to use
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Equal(0, w.Buffer.Pending);                                                          // and what waited is forgotten, not kept
        Assert.Empty(w.Hub.ErrorCalls);
    }

    [Fact]
    public async Task The_link_going_away_drops_what_waits_and_the_switch_off_catches_nothing()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        await w.GetAsync("/boom/x");
        Assert.Equal(1, w.Buffer.Pending);
        await w.Db.ExecAsync("delete from app_connections");
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Equal(0, w.Buffer.Pending);
        Assert.Empty(w.Hub.ErrorCalls);

        await using var off = await World.CreateAsync(["signin", "report"], reports: false);
        await off.GetAsync("/boom/x");
        Assert.Equal(0, off.Buffer.Pending);
        Assert.Equal(0, await off.Sender.FlushAsync(Ct));
        Assert.Empty(off.Hub.ErrorCalls);
        Assert.DoesNotContain(off.Kit.App.Services.GetServices<IHostedService>(), s => s is ErrorSender);        // no loop at all
    }

    [Fact]
    public async Task At_most_fifty_groups_go_in_one_send_the_rest_in_the_next()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 60; i++) w.Buffer.Add(ErrorScrub.FromStatus(500, "/r/" + i, now));
        w.Buffer.Add(ErrorScrub.FromStatus(500, "/r/0", now.AddSeconds(5)));                        // the same fingerprint again: a count, not a group
        Assert.Equal(60, w.Buffer.Pending);

        Assert.Equal(50, await w.Sender.FlushAsync(Ct));
        Assert.Equal(10, await w.Sender.FlushAsync(Ct));
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Equal(2, w.Hub.ErrorCalls.Count);
        Assert.Equal(50, World.Reports(w.Hub.ErrorCalls[0]).GetArrayLength());
        Assert.Equal(10, World.Reports(w.Hub.ErrorCalls[1]).GetArrayLength());
        var all = w.Hub.ErrorCalls.SelectMany(c => World.Reports(c).EnumerateArray()).ToList();
        Assert.Equal(60, all.Select(r => r.GetProperty("fingerprint").GetString()).Distinct().Count());
        Assert.Equal(2, all.Single(r => r.GetProperty("path").GetString() == "/r/0").GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_hub_that_cannot_take_them_is_tried_three_times_and_then_forgotten_and_nothing_goes_to_a_disk()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        w.Hub.ErrorAnswer = (_, _) => Task.FromResult(Results.StatusCode(503));
        await w.GetAsync("/boom/x");
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(1, w.Buffer.Pending);
            Assert.Equal(0, await w.Sender.FlushAsync(Ct));
            Assert.Equal(i, w.Hub.ErrorCalls.Count);
        }
        Assert.Equal(0, w.Buffer.Pending);                                                          // the third failure drops it
        await w.Sender.FlushAsync(Ct);
        Assert.Equal(3, w.Hub.ErrorCalls.Count);

        // a hub that is away altogether: the same
        await using var gone = await World.CreateAsync(["signin", "report"]);
        await gone.GetAsync("/boom/x");
        await gone.Hub.StopAsync();
        for (var i = 0; i < 3; i++) Assert.Equal(0, await gone.Sender.FlushAsync(Ct));
        Assert.Equal(0, gone.Buffer.Pending);
    }

    [Fact]
    public async Task A_try_that_fails_once_keeps_the_groups_and_what_came_meanwhile_and_a_redirect_is_not_followed()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        w.Hub.ErrorAnswer = (_, n) => Task.FromResult(n == 1 ? Results.Redirect("/elsewhere") : n == 2 ? Results.StatusCode(429) : Results.Json(new { taken = 1 }));
        await w.GetAsync("/boom/a");
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));                                             // redirect: not followed, counts as a failed try
        await w.GetAsync("/boom/b");
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));                                             // 429: a failed try
        await w.GetAsync("/boom/c");
        Assert.Equal(1, await w.Sender.FlushAsync(Ct));                                             // taken with the count of all three
        Assert.Equal(0, w.Hub.Elsewhere);
        Assert.Equal(3, World.Reports(w.Hub.ErrorCalls[2])[0].GetProperty("count").GetInt32());
        Assert.Equal(0, w.Buffer.Pending);
    }

    [Fact]
    public async Task A_refusal_of_the_hub_drops_the_groups_at_once()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        w.Hub.ErrorAnswer = (_, _) => Task.FromResult(TestNotifyHub.Error(403, "no_right"));
        await w.GetAsync("/boom/x");
        Assert.Equal(0, await w.Sender.FlushAsync(Ct));
        Assert.Equal(0, w.Buffer.Pending);
        Assert.Single(w.Hub.ErrorCalls);
        Assert.DoesNotContain(TestNotifyHub.HubMessage, string.Join('\n', w.Kit.Logs.Lines));      // the hub's text never reaches the log
    }

    [Fact]
    public async Task A_full_buffer_gives_the_place_of_its_oldest_group_to_a_new_mistake_and_never_throws()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < ErrorBuffer.MaxGroups + 20; i++) w.Buffer.Add(ErrorScrub.FromStatus(500, "/g/" + i, now));
        Assert.Equal(ErrorBuffer.MaxGroups, w.Buffer.Pending);
        w.Buffer.Request(new InvalidOperationException(), null);                                    // one more new mistake
        Assert.Equal(ErrorBuffer.MaxGroups, w.Buffer.Pending);

        while (w.Buffer.Pending > 0) await w.Sender.FlushAsync(Ct);
        var all = w.Hub.ErrorCalls.SelectMany(c => World.Reports(c).EnumerateArray()).ToList();
        var paths = all.Select(r => r.GetProperty("path").GetString()).ToList();
        Assert.Equal(ErrorBuffer.MaxGroups, all.Count);
        Assert.DoesNotContain("/g/0", paths);                                                       // the oldest 21 went: 20 for the flood, one for the exception
        Assert.DoesNotContain("/g/20", paths);
        Assert.Contains("/g/21", paths);
        Assert.Contains("/g/519", paths);                                                           // the newest of the flood is there
        Assert.Contains(all, r => r.GetProperty("kind").GetString() == "exception");                // and so is the new mistake
    }

    [Fact]
    public async Task Nothing_is_added_after_the_link_went_and_a_broken_connection_is_not_reported()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        w.Buffer.Request(new IOException("The client reset the request stream."), "/boom/{thing}");
        w.Buffer.Request(new Microsoft.AspNetCore.Connections.ConnectionAbortedException("aborted"), "/boom/{thing}");
        w.Buffer.Worker("SomeWorker", new IOException("closed"));
        Assert.Equal(0, w.Buffer.Pending);

        w.Buffer.Add(ErrorScrub.FromStatus(500, "/x", DateTimeOffset.UtcNow));
        Assert.Equal(1, w.Buffer.Pending);
        w.Buffer.Linked = false;                                                                    // the link went: what waits is cleared
        Assert.Equal(0, w.Buffer.Pending);
        w.Buffer.Add(ErrorScrub.FromStatus(500, "/y", DateTimeOffset.UtcNow));                      // an add that was on its way is refused under the same lock
        Assert.Equal(0, w.Buffer.Pending);
    }

    [Fact]
    public async Task A_look_at_the_link_that_throws_is_a_failed_try_so_the_groups_do_not_wait_for_ever()
    {
        await using var w = await World.CreateAsync(["signin", "report"]);
        await w.GetAsync("/boom/x");
        Assert.Equal(1, w.Buffer.Pending);
        await w.Db.ExecAsync("drop table app_connections");                                         // the database cannot be read
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(1, w.Buffer.Pending);
            await Assert.ThrowsAnyAsync<Exception>(() => w.Sender.FlushAsync(Ct));
        }
        Assert.Equal(0, w.Buffer.Pending);                                                          // the third failure drops it
        Assert.Empty(w.Hub.ErrorCalls);
    }

    [Theory]
    [InlineData(true, "ai,report")]
    [InlineData(false, "ai")]
    public async Task The_hub_ask_names_the_right_report_unless_the_app_switched_reports_off(bool reports, string wanted)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, https: true, options: o => o with { ErrorReports = reports });
        var admin = await kit.AddPersonAsync("root", "admin");
        Assert.Equal(wanted, await AskTheHubAsync(kit, admin));
    }

    /// <summary>Starts a connect to a hub and returns what it asks for (the <c>want</c> of the address the person goes on to).</summary>
    private static async Task<string> AskTheHubAsync(StartAppKit kit, TestPerson admin)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<Base.Service.RequestScope>();
        await request.ResolveCallerAsync(admin.Token, Ct);
        var begin = scope.ServiceProvider.GetRequiredService<BeginConnectAsk>();
        request.ConfirmByButton(begin.Info.StepUp!);
        var result = await request.Run(begin, new ConnectStartInput("https://hub.example", ConnectionKind.Hub, ["ai"], kit.Origin), Ct);
        Assert.True(result.Ok, result.Error?.Message);
        return System.Web.HttpUtility.ParseQueryString(new Uri(result.Value.Url).Query)["want"]!;
    }
}
