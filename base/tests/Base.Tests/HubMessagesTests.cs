using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Base.Tests;

/// <summary>
/// The base's client for the hub's message door (CONTRACT-04, decision 404, contract stage 3 "Push", step H5) against the small door of the tests (<see cref="TestNotifyHub"/>): what is queued in the caller's own transaction
/// and what is checked there, what is sent (the app key, exactly the fields of the contract) and only when the app holds the right, the answers of the hub (done, wait and try again, dropped, never followed), the caps, the status
/// on the connections page, the tick that asks for the right, and a log that never holds a text. The hub itself (JulOS) is not under test: a run against the real hub is a manual check.
/// </summary>
public class HubMessagesTests
{
    private const string Title = "TITLE-OF-THE-MESSAGE", Body = "BODY-OF-THE-MESSAGE", Href = "/stacks/web-1", Dedupe = "DEDUPE-KEY-1", Person = "11111111-2222-3333-4444-555555555555";

    private static HubMessage Message(string? dedupe = Dedupe, HubAudience? to = null, string? href = Href, string title = Title) =>
        new("event.crash", title, Body, to ?? HubAudience.OfPerson(Person), href, dedupe);

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestNotifyHub Hub;
        public required RealPerson Admin;
        public ManualTime Clock => Kit.Accounts.Clock;
        public HubMessages Messages => Get<HubMessages>();
        public HubMessageFlusher Flusher => Get<HubMessageFlusher>();
        public T Get<T>() where T : notnull => Kit.App.Services.GetRequiredService<T>();
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        public static async Task<World> CreateAsync(bool sends = true, string[]? scopes = null)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => o with { SendsHubMessages = sends });
            var hub = await TestNotifyHub.StartAsync();
            var w = new World { Db = db, Kit = kit, Hub = hub, Admin = await kit.AddRealPersonAsync("root", "admin") };
            if (sends) w.Flusher.Paused = true;           // the loop of the host stays out of the way: a test flushes by hand, at the moment it chooses
            if (scopes is not null) await w.ConnectAsync(scopes);
            return w;
        }

        /// <summary>This app holds the hub's key as a connect makes it (the key store and the connection row with the key's hash), with these rights.</summary>
        public async Task ConnectAsync(string[]? scopes = null, string key = TestNotifyHub.Key)
        {
            await Get<HubKeyStore>().SaveAsync(Hub.Url, null, key, Ct);
            await using var tx = await SqlTx.BeginAsync(Get<DataSources>().Write, Ct);
            await Get<AppConnectionStore>().SaveAsync(tx, Hub.Url, "hub", "Test Hub", Hub.Url, null, scopes ?? ["signin", "notify"], "app-1", null, null, null, ConnectRules.Hash(key), null, null, Ct);
            await tx.CommitAsync(Ct);
        }

        /// <summary>The write of the app that causes a message: it queues in ITS transaction, which the caller commits or not.</summary>
        public async Task<bool> QueueAsync(HubMessage message, bool commit = true)
        {
            await using var tx = await SqlTx.BeginAsync(Get<DataSources>().Write, Ct);
            var queued = await Messages.QueueAsync(tx, message, Ct);
            if (commit) await tx.CommitAsync(Ct); else await tx.RollbackAsync();
            return queued;
        }

        public Task<int> FlushAsync() => Flusher.FlushAsync(Ct);

        public Task<long> CountAsync(string? state = null) => Db.ScalarAsync<long>("select count(*) from hub_messages where $1::text is null or state = $1", state!);

        /// <summary>A moment of the table (read as the UTC time the driver gives, never a local one).</summary>
        public async Task<DateTimeOffset> MomentAsync(string sql) => new(DateTime.SpecifyKind(await Db.ScalarAsync<DateTime>(sql), DateTimeKind.Utc));

        public Task<string> OneAsync(string column, string where = "true") => Db.ScalarAsync<string>($"select coalesce((select {column}::text from hub_messages where {where} order by id limit 1), '')");

        /// <summary>A critical step runs as after the press of its button (AUTH-15).</summary>
        public async Task<Result<TOut>> RunAsync<TIn, TOut>(Service<TIn, TOut> service, TIn input, TestPerson? who = null)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            await request.ResolveCallerAsync((who ?? Admin.Who).Token, Ct);
            if (service.Info.StepUp is { } purpose) request.ConfirmByButton(purpose);
            return await request.Run(service, input, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- what is queued, and what is checked there ----

    [Fact]
    public async Task A_message_is_queued_in_the_callers_transaction_so_it_is_gone_with_a_write_that_is_undone()
    {
        await using var w = await World.CreateAsync();
        Assert.True(await w.QueueAsync(Message(), commit: false));        // queued in the transaction, which is then undone
        Assert.Equal(0, await w.CountAsync());

        // a write that fails after the message was queued takes it back with everything else
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var tx = await SqlTx.BeginAsync(w.Get<DataSources>().Write, TestContext.Current.CancellationToken);
            await w.Messages.QueueAsync(tx, Message(), TestContext.Current.CancellationToken);
            throw new InvalidOperationException("the write failed");
        });
        Assert.Equal(0, await w.CountAsync());

        Assert.True(await w.QueueAsync(Message()));
        Assert.Equal(1, await w.CountAsync("waiting"));
        Assert.Equal("event.crash", await w.OneAsync("kind"));
        Assert.Equal(Person, await w.OneAsync("audience_person"));
        Assert.Equal(Href, await w.OneAsync("href"));
    }

    [Fact]
    public async Task A_message_that_the_hub_would_refuse_for_its_shape_fails_at_the_caller_and_nothing_is_stored()
    {
        await using var w = await World.CreateAsync();
        var bad = new (string What, HubMessage M)[]
        {
            ("no title", Message(title: "  ")),
            ("title of 61 characters", Message(title: new string('t', 61))),
            ("title with a line break", Message(title: "a\nb")),
            ("body of 201 characters", Message() with { Body = new string('b', 201) }),
            ("body with a control character", Message() with { Body = "a\u0007b" }),
            ("kind in capitals", Message() with { Kind = "Crash" }),
            ("kind of 41 characters", Message() with { Kind = new string('k', 41) }),
            ("empty kind", Message() with { Kind = "" }),
            ("href with two slashes", Message(href: "//elsewhere.example/x")),
            ("href with a scheme", Message(href: "https://elsewhere.example/x")),
            ("href without a slash", Message(href: "stacks/web-1")),
            ("href with a space", Message(href: "/stacks/web 1")),
            ("href with a backslash", Message(href: "/\\elsewhere")),
            ("href with a control character", Message(href: "/a\u0001b")),
            ("href of 201 characters", Message(href: "/" + new string('h', 200))),
            ("dedupe of 101 characters", Message(dedupe: new string('d', 101))),
            ("audience of nobody", Message(to: new HubAudience())),
            ("audience of both", Message(to: new HubAudience(Person, "admin"))),
            ("empty person", Message(to: HubAudience.OfPerson(""))),
            ("person with a space", Message(to: HubAudience.OfPerson("a b"))),
            ("role with a space", Message(to: HubAudience.OfRole("a b"))),
            ("role of 65 characters", Message(to: HubAudience.OfRole(new string('r', 65)))),
        };
        foreach (var (what, message) in bad)
        {
            Assert.NotNull(message.Problem());
            await Assert.ThrowsAsync<ArgumentException>(() => w.QueueAsync(message));
            Assert.True(await w.CountAsync() == 0, what);
        }

        // the limits themselves are fine, a role is an audience, and a message needs neither a link nor a key
        var longest = new HubMessage(new string('k', 40), new string('t', 60), new string('b', 200), HubAudience.OfRole("admin"), "/" + new string('h', 199), new string('d', 100));
        Assert.Null(longest.Problem());
        Assert.True(await w.QueueAsync(longest));
        Assert.True(await w.QueueAsync(new HubMessage("a", "t", "", HubAudience.OfPerson(Person))));
        Assert.Equal(2, await w.CountAsync("waiting"));
    }

    [Fact]
    public async Task An_app_that_did_not_say_it_sends_messages_cannot_queue_one()
    {
        await using var w = await World.CreateAsync(sends: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.QueueAsync(Message()));
        Assert.Equal(0, await w.CountAsync());
        Assert.DoesNotContain(w.Kit.App.Services.GetServices<IHostedService>(), s => s is HubMessageFlusher);
    }

    [Fact]
    public async Task The_same_message_that_still_waits_is_not_queued_twice_but_another_audience_or_a_sent_one_is()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        Assert.True(await w.QueueAsync(Message()));
        Assert.False(await w.QueueAsync(Message()));
        Assert.True(await w.QueueAsync(Message(to: HubAudience.OfRole("admin"))));
        Assert.True(await w.QueueAsync(Message(dedupe: null)));
        Assert.True(await w.QueueAsync(Message(dedupe: null)));          // no key: every call is a message
        Assert.Equal(4, await w.CountAsync("waiting"));
        Assert.Equal(4, await w.FlushAsync());
        Assert.True(await w.QueueAsync(Message()));                     // the first one was sent: the hub's own window of 30 minutes decides now
    }

    // ---- what is sent ----

    [Fact]
    public async Task A_message_is_sent_with_the_app_key_and_exactly_the_fields_of_the_contract_and_marked_done_with_the_results()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        await w.QueueAsync(Message());
        await w.QueueAsync(new HubMessage("event.oom", "Second", "", HubAudience.OfRole("admin")));
        Assert.Equal(2, await w.FlushAsync());

        var first = w.Hub.Calls[0];
        Assert.Equal("POST", first.Method);
        Assert.Equal("Bearer " + TestNotifyHub.Key, first.Headers["Authorization"]);
        Assert.StartsWith("application/json", first.Headers["Content-Type"]);
        Assert.False(first.Headers.ContainsKey("Cookie"));
        Assert.False(first.Headers.ContainsKey("X-Hub-Token"));
        var json = first.Json;
        Assert.Equal(["audience", "body", "dedupe", "href", "kind", "title"], json.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal("event.crash", json.GetProperty("kind").GetString());
        Assert.Equal(Title, json.GetProperty("title").GetString());
        Assert.Equal(Body, json.GetProperty("body").GetString());
        Assert.Equal(Href, json.GetProperty("href").GetString());
        Assert.Equal(Dedupe, json.GetProperty("dedupe").GetString());
        Assert.Equal([ "person" ], json.GetProperty("audience").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(Person, json.GetProperty("audience").GetProperty("person").GetString());

        // a role audience, and no link and no key: those fields are not in the body at all
        var second = w.Hub.Calls[1].Json;
        Assert.Equal(["audience", "body", "kind", "title"], second.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal("admin", second.GetProperty("audience").GetProperty("role").GetString());

        Assert.Equal(2, await w.CountAsync("done"));
        Assert.Equal(0, await w.CountAsync("waiting"));
        var result = JsonDocument.Parse(await w.OneAsync("result")).RootElement;
        Assert.Equal(Person, result.GetProperty("results")[0].GetProperty("person").GetString());
        Assert.Equal("hub", result.GetProperty("results")[0].GetProperty("delivered").GetString());
        Assert.Equal("", await w.OneAsync("last_code"));
    }

    [Fact]
    public async Task What_the_hub_says_about_each_person_is_kept_in_a_fixed_set_of_words_and_a_dropped_message_is_done()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (_, n) => Task.FromResult(n == 1
            ? Results.Json(new { results = new object[] { new { person = Person, delivered = "quiet" }, new { person = "p2", delivered = "<script>" } } })
            : Results.Json(new { results = Array.Empty<object>(), dropped = "duplicate" }));
        await w.QueueAsync(Message());
        await w.QueueAsync(Message(to: HubAudience.OfRole("admin")));
        Assert.Equal(2, await w.FlushAsync());
        var first = JsonDocument.Parse(await w.OneAsync("result", "true")).RootElement.GetProperty("results");
        Assert.Equal("quiet", first[0].GetProperty("delivered").GetString());
        Assert.Equal("other", first[1].GetProperty("delivered").GetString());
        Assert.Equal("duplicate", JsonDocument.Parse(await w.Db.ScalarAsync<string>("select result::text from hub_messages order by id desc limit 1")).RootElement.GetProperty("dropped").GetString());
        Assert.Equal(2, await w.CountAsync("done"));
    }

    [Fact]
    public async Task Nothing_is_sent_while_the_app_does_not_hold_the_right_for_messages_with_the_key_it_was_given()
    {
        await using var w = await World.CreateAsync();
        await w.QueueAsync(Message());

        Assert.Equal(0, await w.FlushAsync());                          // not connected at all
        await w.ConnectAsync(["signin", "ai"]);
        Assert.Equal(0, await w.FlushAsync());                          // connected, but the right for messages was not given
        await w.ConnectAsync(["signin", "notify"], key: "another-key-set-by-hand-0000");
        await w.Get<HubKeyStore>().SaveKeyAsync("a-key-pasted-by-hand-0000", TestContext.Current.CancellationToken);
        Assert.Equal(0, await w.FlushAsync());                          // the key is not the one the connect stored: it was not granted this right
        Assert.Empty(w.Hub.Calls);
        Assert.Equal(1, await w.CountAsync("waiting"));

        await w.ConnectAsync(["signin", "notify"]);
        Assert.Equal(1, await w.FlushAsync());
        Assert.Single(w.Hub.Calls);
        Assert.Equal(1, await w.CountAsync("done"));
    }

    [Fact]
    public async Task The_call_goes_to_the_inner_address_when_there_is_one()
    {
        await using var w = await World.CreateAsync();
        await w.Get<HubKeyStore>().SaveAsync("https://hub.example", w.Hub.Url, TestNotifyHub.Key, TestContext.Current.CancellationToken);
        await using (var tx = await SqlTx.BeginAsync(w.Get<DataSources>().Write, TestContext.Current.CancellationToken))
        {
            await w.Get<AppConnectionStore>().SaveAsync(tx, "https://hub.example", "hub", "Test Hub", "https://hub.example", null, ["signin", "notify"], "app-1", null, null, null, ConnectRules.Hash(TestNotifyHub.Key), null, null, TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }
        await w.QueueAsync(Message());
        Assert.Equal(1, await w.FlushAsync());
        Assert.Single(w.Hub.Calls);
    }

    // ---- what the hub answers ----

    [Fact]
    public async Task A_429_makes_everything_wait_for_the_time_it_names_and_the_message_is_sent_then()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (ctx, n) => { if (n == 1) ctx.Response.Headers.RetryAfter = "120"; return Task.FromResult(n == 1 ? TestNotifyHub.Error(429, "rate_limited") : Results.Json(new { results = Array.Empty<object>() })); };
        await w.QueueAsync(Message());
        await w.QueueAsync(Message(dedupe: "other"));
        Assert.Equal(0, await w.FlushAsync());
        Assert.Single(w.Hub.Calls);                                     // the limit is the app's: the rest waits, it is not tried to be sent into the same wall
        Assert.Equal(2, await w.CountAsync("waiting"));
        Assert.Equal("1", await w.OneAsync("attempts"));
        Assert.Equal("rate_limited", await w.OneAsync("last_code"));
        var due = await w.MomentAsync("select min(next_at) from hub_messages");
        Assert.True(due >= w.Clock.GetUtcNow().AddSeconds(119.9), $"due {due:O}, now {w.Clock.GetUtcNow():O}");

        w.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(0, await w.FlushAsync());
        Assert.Single(w.Hub.Calls);                                     // not yet: nothing is asked of the hub before its time

        w.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(2, await w.FlushAsync());
        Assert.Equal(3, w.Hub.Calls.Count);
        Assert.Equal(2, await w.CountAsync("done"));
    }

    [Fact]
    public async Task A_server_fault_a_missing_hub_and_a_slow_hub_are_tried_again_later_with_a_growing_wait()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (_, n) => Task.FromResult(n <= 2 ? TestNotifyHub.Error(503, "provider_down") : Results.Json(new { results = Array.Empty<object>() }));
        await w.QueueAsync(Message());
        Assert.Equal(0, await w.FlushAsync());
        Assert.Equal("provider_down", await w.OneAsync("last_code"));
        var first = await w.MomentAsync("select next_at from hub_messages") - w.Clock.GetUtcNow();
        w.Clock.Advance(first + TimeSpan.FromSeconds(1));
        Assert.Equal(0, await w.FlushAsync());
        Assert.Equal("2", await w.OneAsync("attempts"));
        var second = await w.MomentAsync("select next_at from hub_messages") - w.Clock.GetUtcNow();
        Assert.True(second > first, $"{first} then {second}");
        Assert.Equal(1, await w.CountAsync("waiting"));
        w.Clock.Advance(second + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await w.FlushAsync());

        // the hub is gone: the same, with a word of ours
        await w.QueueAsync(Message(dedupe: "again"));
        await w.Hub.StopAsync();
        Assert.Equal(0, await w.FlushAsync());
        Assert.Equal("unreachable", await w.OneAsync("last_code", "state = 'waiting'"));
        Assert.Equal(1, await w.CountAsync("waiting"));

        // a hub that does not answer in time
        await using var slow = await World.CreateAsync(scopes: ["signin", "notify"]);
        slow.Hub.Answer = async (ctx, _) => { await Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted); return Results.Json(new { results = Array.Empty<object>() }); };
        slow.Flusher.Timeout = TimeSpan.FromMilliseconds(300);
        await slow.QueueAsync(Message());
        Assert.Equal(0, await slow.FlushAsync());
        Assert.Equal("unreachable", await slow.OneAsync("last_code"));
        Assert.Equal(1, await slow.CountAsync("waiting"));
    }

    [Fact]
    public async Task A_refusal_of_the_hub_other_than_429_drops_the_message_and_keeps_its_code_and_the_next_one_goes_on()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (_, n) => Task.FromResult(n switch
        {
            1 => TestNotifyHub.Error(400, "bad_href"),
            2 => TestNotifyHub.Error(403, "scope_missing"),
            3 => TestNotifyHub.Error(400, "Not A Code <b>"),
            _ => Results.Json(new { results = Array.Empty<object>() }),
        });
        for (var i = 0; i < 4; i++) await w.QueueAsync(Message(dedupe: "d" + i));
        Assert.Equal(1, await w.FlushAsync());
        Assert.Equal(3, await w.CountAsync("dropped"));
        Assert.Equal(1, await w.CountAsync("done"));
        Assert.Equal(["bad_href", "refused", "scope_missing"], (await w.Db.Data.QueryAsync("select last_code from hub_messages where state = 'dropped'", r => r.GetString(0), TestContext.Current.CancellationToken)).Order().ToArray());
        Assert.Equal(4, w.Hub.Calls.Count);                             // each message once: a dropped one is never sent again
        Assert.Equal(0, await w.FlushAsync());
        Assert.Equal(4, w.Hub.Calls.Count);
    }

    [Fact]
    public async Task A_redirect_is_never_followed_and_the_key_goes_nowhere_else()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (_, _) => Task.FromResult(Results.Redirect("/elsewhere", permanent: false, preserveMethod: true));
        await w.QueueAsync(Message());
        Assert.Equal(0, await w.FlushAsync());
        Assert.Equal(0, w.Hub.Elsewhere);
        Assert.Single(w.Hub.Calls);
        Assert.Equal("redirect", await w.OneAsync("last_code"));
        Assert.Equal(1, await w.CountAsync("waiting"));
    }

    // ---- the caps ----

    [Fact]
    public async Task At_most_500_messages_wait_and_the_oldest_are_dropped_first_with_a_log_line_that_holds_no_text()
    {
        await using var w = await World.CreateAsync();
        await using (var tx = await SqlTx.BeginAsync(w.Get<DataSources>().Write, TestContext.Current.CancellationToken))
        {
            for (var i = 0; i < HubMessages.MaxWaiting + 5; i++) await w.Messages.QueueAsync(tx, Message(dedupe: null, title: "SECRET-" + i), TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }
        Assert.Equal(HubMessages.MaxWaiting, await w.CountAsync("waiting"));
        Assert.Equal(5, await w.CountAsync("dropped"));
        Assert.Equal(["SECRET-0", "SECRET-1", "SECRET-2", "SECRET-3", "SECRET-4"], (await w.Db.Data.QueryAsync("select title from hub_messages where state = 'dropped'", r => r.GetString(0), TestContext.Current.CancellationToken)).Order().ToArray());
        Assert.Equal("queue_full", await w.OneAsync("last_code", "state = 'dropped'"));
        Assert.Contains("dropped", w.Kit.Logs.All);
        Assert.DoesNotContain("SECRET-", w.Kit.Logs.All);
    }

    [Fact]
    public async Task A_message_that_waited_longer_than_a_day_is_dropped_and_never_sent_and_old_rows_are_purged()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        await w.QueueAsync(Message());
        w.Clock.Advance(HubMessages.MaxAge + TimeSpan.FromMinutes(1));
        await w.QueueAsync(Message(dedupe: "fresh"));
        Assert.Equal(1, await w.FlushAsync());                         // only the fresh one
        Assert.Single(w.Hub.Calls);
        Assert.Equal(1, await w.CountAsync("dropped"));
        Assert.Equal("expired", await w.OneAsync("last_code", "state = 'dropped'"));

        w.Clock.Advance(HubMessages.KeepSent + TimeSpan.FromMinutes(1));
        await w.Flusher.PurgeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await w.CountAsync());
    }

    // ---- the person and the log ----

    [Fact]
    public async Task No_text_of_a_message_no_person_no_key_and_no_text_of_the_hub_is_ever_logged()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        w.Hub.Answer = (_, n) => Task.FromResult(n switch { 1 => TestNotifyHub.Error(400, "bad_title"), 2 => TestNotifyHub.Error(503, "x"), _ => Results.Json(new { results = Array.Empty<object>() }) });
        await w.QueueAsync(Message(dedupe: "a"));
        await w.QueueAsync(Message(dedupe: "b"));
        await w.FlushAsync();
        await w.Hub.StopAsync();
        w.Clock.Advance(TimeSpan.FromHours(1));
        await w.FlushAsync();
        var log = w.Kit.Logs.All;
        Assert.Contains("HubMessage", log);                              // it does say what happened
        foreach (var secret in new[] { Title, Body, Href, Dedupe, "DEDUPE-KEY", Person, TestNotifyHub.Key, TestNotifyHub.HubMessage })
            Assert.DoesNotContain(secret, log);
    }

    // ---- the status and its page ----

    [Fact]
    public async Task The_status_says_whether_the_right_is_held_how_many_wait_and_the_last_problem()
    {
        await using var w = await World.CreateAsync();
        var none = (await w.RunAsync(w.Get<ReadHubMessages>(), default(None))).Value;
        Assert.Equal(new HubMessagesState(false, 0, null), none);

        await w.QueueAsync(Message());
        await w.ConnectAsync(["signin", "notify"]);
        w.Hub.Answer = (_, _) => Task.FromResult(TestNotifyHub.Error(503, "provider_down"));
        await w.FlushAsync();
        var failing = (await w.RunAsync(w.Get<ReadHubMessages>(), default(None))).Value;
        Assert.Equal(new HubMessagesState(true, 1, "provider_down"), failing);

        w.Hub.Answer = null;
        w.Clock.Advance(TimeSpan.FromHours(1));
        await w.FlushAsync();
        Assert.Equal(new HubMessagesState(true, 0, null), (await w.RunAsync(w.Get<ReadHubMessages>(), default(None))).Value);

        var member = await w.Kit.AddPersonAsync("mia", "member");
        Assert.False((await w.RunAsync(w.Get<ReadHubMessages>(), default(None), member)).Ok);
    }

    [Fact]
    public async Task The_connections_page_shows_the_state_of_the_messages_without_script_and_only_for_an_app_that_sends_them()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        await w.QueueAsync(Message());
        w.Hub.Answer = (_, _) => Task.FromResult(TestNotifyHub.Error(503, "provider_down"));
        await w.FlushAsync();
        var (response, html) = await w.Kit.VisitAsync("/settings/connections", w.Admin.Who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = StartAppKit.Plain(html);
        Assert.Contains("Messages through the centre", text);
        Assert.Contains("Waiting to be sent: 1", text);
        Assert.Contains("Last problem: provider_down", text);
        Assert.DoesNotContain(TestNotifyHub.HubMessage, text);
        Assert.DoesNotContain(Title, text);
        Assert.Equal(5, Regex.Matches(html, "<script").Count);          // the page's own script modules only: the card needs none

        await using var off = await World.CreateAsync(sends: false);
        var (_, plain) = await off.Kit.VisitAsync("/settings/connections", off.Admin.Who);
        Assert.DoesNotContain("Messages through the centre", StartAppKit.Plain(plain));
    }

    // ---- asking for the right ----

    private static async Task<string> StartAsync(World w, params string[] want)
    {
        var (response, html) = await w.Kit.SendFormAsync("/settings/connect", w.Admin.Who, [("do", "start"), ("kind", "hub"), ("granter", "http://localhost:5001"), ("_confirms", "connect.ask"), .. want.Select(x => ("want_" + x, "1"))]);
        var m = Regex.Match(html, "<a[^>]*href=\"([^\"]+)\"");
        Assert.True(m.Success, html);
        return QueryHelpers.ParseQuery(new Uri(new Uri("http://localhost"), WebUtility.HtmlDecode(m.Groups[1].Value)).Query)["want"].ToString();
    }

    [Fact]
    public async Task The_tick_for_messages_is_on_the_connect_page_only_for_an_app_that_sends_them_and_brings_the_sign_in_with_it()
    {
        await using var w = await World.CreateAsync();
        var (_, page) = await w.Kit.VisitAsync("/settings/connect", w.Admin.Who);
        Assert.Contains("name=\"want_notify\"", page);
        Assert.Equal("signin,notify,report", await StartAsync(w, "notify"));        // the hub gives the right only to people who sign in through it: it is asked for together
        Assert.Equal("ai,signin,notify,report", await StartAsync(w, "signin", "ai", "notify"));

        await using var off = await World.CreateAsync(sends: false);
        var (_, plain) = await off.Kit.VisitAsync("/settings/connect", off.Admin.Who);
        Assert.DoesNotContain("want_notify", plain);
        var (_, refused) = await off.Kit.SendFormAsync("/settings/connect", off.Admin.Who, ("do", "start"), ("kind", "hub"), ("granter", "http://localhost:5001"), ("_confirms", "connect.ask"), ("want_notify", "1"));
        Assert.DoesNotContain("connect?app=", refused);
    }

    [Fact]
    public async Task The_service_refuses_the_right_for_messages_without_the_sign_in_and_for_an_app_that_does_not_send()
    {
        await using var w = await World.CreateAsync();
        var begin = w.Get<BeginConnectAsk>();
        var alone = await w.RunAsync(begin, new ConnectStartInput("http://localhost:5001", "hub", ["notify"], "http://localhost"));
        Assert.False(alone.Ok);
        var together = await w.RunAsync(begin, new ConnectStartInput("http://localhost:5001", "hub", ["signin", "notify"], "http://localhost"));
        Assert.True(together.Ok, together.Error?.Message);

        await using var off = await World.CreateAsync(sends: false);
        Assert.False((await off.RunAsync(off.Get<BeginConnectAsk>(), new ConnectStartInput("http://localhost:5001", "hub", ["signin", "notify"], "http://localhost"))).Ok);
    }

    [Fact]
    public async Task Forgetting_the_hub_drops_what_still_waits_for_it()
    {
        await using var w = await World.CreateAsync(scopes: ["signin", "notify"]);
        await w.QueueAsync(Message());
        var id = await w.Db.ScalarAsync<Guid>("select id from app_connections");
        Assert.True((await w.RunAsync(w.Get<ForgetConnection>(), id)).Ok);
        Assert.Equal(0, await w.CountAsync("waiting"));
        Assert.Equal("unlinked", await w.OneAsync("last_code"));
        Assert.Equal(0, await w.FlushAsync());
        Assert.Empty(w.Hub.Calls);
    }
}
