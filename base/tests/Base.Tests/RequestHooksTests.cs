using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// The order of a call (the input before the step-up press), the news an execute service tells itself, and the hook after the request of a signed-in person. No database: the services here never get a connection.
/// </summary>
public class RequestHooksTests
{
    private static readonly Caller Person = new(Guid.NewGuid(), "member", "Test Person", "de", "auto", null, Guid.NewGuid(), "token", false);

    private sealed class Sessions(Caller? who) : ICallerReader, ISessionGate
    {
        public ValueTask<CallerRead> ReadAsync(SqlScope sql, string sessionToken, bool renew, CancellationToken ct) => ValueTask.FromResult(new CallerRead(who, null));
        public ValueTask<bool> HoldsAsync(SqlTx tx, Caller caller, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask RecordPressAsync(Base.Data.SqlTx? tx, Caller caller, string? ip, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private static RequestScope Scope(Caller? signedIn, WriteNotifier? writes = null, PersonRequestNotifier? requests = null)
    {
        var source = NpgsqlDataSource.Create("Host=192.0.2.1;Database=none;Username=none;Password=none;Timeout=1");
        var sessions = new Sessions(signedIn);
        return new RequestScope(new DataSources(source, source), sessions, sessions, new Permissions(new Dictionary<string, string[]> { ["member"] = ["things.write"] }), writes, requests);
    }

    private sealed class Dangerous : Service<string, string>
    {
        public int Ran;
        public override ServiceInfo Info => new(Op.Execute, "things.write") { StepUp = "things.purge" };
        protected override Error? Validate(string input) => input.Length == 0 ? Error.Invalid("required", "Say what to purge.") : null;
        protected override ValueTask<Result<string>> Run(Call<string> c) { Ran++; return ValueTask.FromResult<Result<string>>("done"); }
    }

    [Fact]
    public async Task A_wrong_input_is_told_as_wrong_and_never_asks_for_a_press_but_a_right_one_does()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = Scope(Person);                      // signed in, no press
        await scope.ResolveCallerAsync("any", ct);
        var service = new Dangerous();

        var wrong = await scope.Run(service, "", ct);
        Assert.Equal("required", wrong.Error!.Code);                // not stepup.needed
        var right = await scope.Run(service, "everything", ct);
        Assert.Equal("stepup.needed", right.Error!.Code);
        Assert.Equal(0, service.Ran);
        // the permission is still asked before the input: a person without it learns nothing from the check
        await using var nobody = Scope(Person with { Role = "viewer" });
        await nobody.ResolveCallerAsync("any", ct);
        Assert.Equal(ErrorKind.Forbidden, (await nobody.Run(service, "", ct)).Error!.Kind);
    }

    private sealed class OwnTransaction : Service<None, string>
    {
        public override ServiceInfo Info => new(Op.Execute, "things.write");
        protected override ValueTask<Result<string>> Run(Call<None> c) { c.Wrote(); c.Wrote(); return ValueTask.FromResult<Result<string>>("wrote"); }
    }

    private sealed class ReadThatTells : Service<None, string>
    {
        public override ServiceInfo Info => new(Op.Read, "things.write");
        protected override ValueTask<Result<string>> Run(Call<None> c) { c.Wrote(); return ValueTask.FromResult<Result<string>>("no"); }
    }

    [Fact]
    public async Task An_execute_service_that_wrote_through_its_own_transaction_publishes_the_news_itself()
    {
        var ct = TestContext.Current.CancellationToken;
        var writes = new WriteNotifier();
        var heard = new List<WriteDone>();
        using var _ = writes.Subscribe(heard.Add);
        await using var scope = Scope(Person, writes);
        await scope.ResolveCallerAsync("any", ct);

        Assert.Equal("wrote", (await scope.Run(new OwnTransaction(), default, ct)).Value);
        Assert.All(heard, d => { Assert.Equal(typeof(OwnTransaction), d.Service); Assert.Equal(Person.UserId, d.UserId); });
        Assert.NotEmpty(heard);
        // a read service changed nothing, so it cannot say so (the framework tells for a write service itself, after the commit)
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Run(new ReadThatTells(), default, ct));
    }

    [Fact]
    public async Task A_call_made_by_hand_has_no_news_to_tell_and_says_so()
    {
        var call = new Call<None>(default, Person, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => call.Wrote());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_hook_after_a_request_of_a_signed_in_person_runs_after_the_scope_ends_and_never_for_nobody()
    {
        var ct = TestContext.Current.CancellationToken;
        var requests = new PersonRequestNotifier();
        var seen = new TaskCompletionSource<PersonRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var _ = requests.Subscribe(r => { seen.TrySetResult(r); return ValueTask.CompletedTask; });
        using var stop = new CancellationTokenSource();
        var pump = requests.RunAsync(stop.Token);

        await using (var anonymous = Scope(null, requests: requests))
        {
            await anonymous.ResolveCallerAsync("", ct);
        }
        await using (var signedIn = Scope(Person, requests: requests))
        {
            signedIn.SetClient(new ClientInfo("192.0.2.9", "agent", "192.0.2.9"));
            await signedIn.ResolveCallerAsync("any", ct);
            Assert.False(seen.Task.IsCompleted);                      // not while the request is still being answered
        }
        var news = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(Person.UserId, news.UserId);
        Assert.Equal("192.0.2.9", news.Client.Ip);
        stop.Cancel();
        await pump;
    }

    [Fact]
    public async Task A_handler_that_throws_or_hangs_or_is_too_slow_never_touches_the_request_and_the_next_news_still_arrives()
    {
        var ct = TestContext.Current.CancellationToken;
        var requests = new PersonRequestNotifier();
        var calls = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var _ = requests.Subscribe(async r =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1) throw new InvalidOperationException("a handler that fails");
            if (n == 2) await Task.Delay(Timeout.Infinite, ct);         // a handler that hangs: given up after its limit
            second.TrySetResult();
        });
        using var stop = new CancellationTokenSource();
        var pump = requests.RunAsync(stop.Token, limit: TimeSpan.FromMilliseconds(100));

        // the request side: publishing is a write into a queue, the call returns at once, whatever the handlers do
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) { await using var scope = Scope(Person, requests: requests); await scope.ResolveCallerAsync("any", ct); }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(2, requests.Failed);
        stop.Cancel();
        await pump;
    }

    [Fact]
    public void A_full_queue_drops_the_news_and_counts_it_and_nothing_is_queued_without_a_handler()
    {
        var requests = new PersonRequestNotifier();
        requests.Publish(new PersonRequest(Person.UserId, default));              // no handler: nothing is kept
        Assert.Equal(0, requests.Dropped);
        using var _ = requests.Subscribe(_ => ValueTask.CompletedTask);           // nobody reads: the queue fills
        for (var i = 0; i < 600; i++) requests.Publish(new PersonRequest(Person.UserId, default));
        Assert.Equal(600 - 512, requests.Dropped);
    }
}
