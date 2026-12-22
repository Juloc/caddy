using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Base.Tests.ToolDoorTests;

namespace Base.Tests;

/// <summary>
/// The hub's signed statement at the tool door (1.3, SEC-07, TOOL-02, TOOL-03): the connect key of the <c>ai</c> app and a statement the hub signed for exactly this call make the call run as the one person the statement names. The hub here is <see cref="TestHub"/>, which signs
/// statements with a key made for the test and can sign them wrongly on purpose. Every check has its test: the key, the type, the signature, the issuer, the audience, the lifetime, <c>azp</c>, the tool, the arguments, the single use, the person and the mode; the history line
/// has the client and the mode and no value. Through the start app, throwaway values only.
/// </summary>
public sealed class ToolStatementTests
{
    private const string AzpOfTheAiApp = "ai";

    internal sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestHub Hub;
        public required string Key;
        public required Guid AppId;
        public required UserRow Mia, Bea;

        public static async Task<World> CreateAsync(Func<BaseAppOptions, BaseAppOptions>? options = null, bool configureHub = true, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null)
        {
            var ct = TestContext.Current.CancellationToken;
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: options, configure: configure);
            var hub = await TestHub.StartAsync();
            var key = ConnectRules.NewKey();
            var appId = Guid.NewGuid();
            await db.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://ai.example', 'The AI app', 'https://ai.example/connect/back', $2, $3, now(), $4, 'http://localhost')",
                appId, new[] { "tools" }, ConnectRules.Hash(key), AzpOfTheAiApp);
            var w = new World
            {
                Db = db, Kit = kit, Hub = hub, Key = key, AppId = appId,
                Mia = (await kit.Accounts.Users.CreateHubPersonAsync("mia", "member", "sub-mia", ct))!,
                Bea = (await kit.Accounts.Users.CreateHubPersonAsync("bea", "member", "sub-bea", ct))!,
            };
            if (configureHub) await w.ConfigureHubAsync();
            return w;
        }

        public async Task ConfigureHubAsync(bool enabled = true)
        {
            var ct = TestContext.Current.CancellationToken;
            await Kit.App.Services.GetRequiredService<HubSettingsStore>().SaveAsync(Hub.Url, TestHub.ClientId, TestHub.Secret, enabled, ct);
            Kit.App.Services.GetRequiredService<HubDirectory>().Forget();
        }

        /// <summary>A request as the ai app sends it: the connect key as the bearer and the statement in its header.</summary>
        public async Task<Reply> SendAsync(string body, string? statement, string? bearer = null, bool noBearer = false, params string[] moreStatements)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (!noBearer) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (bearer ?? Key));
            if (statement is not null) req.Headers.TryAddWithoutValidation(ToolPaths.StatementHeader, statement);
            foreach (var more in moreStatements) req.Headers.TryAddWithoutValidation(ToolPaths.StatementHeader, more);
            var response = await Kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return new Reply(response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        /// <summary>A call of a tool with a statement the hub signed for it (the test changes nothing unless it says so).</summary>
        public Task<Reply> CallAsync(string tool, object arguments, string sub = "sub-mia", string mode = "read", Action<Dictionary<string, object>>? tamper = null, string? bearer = null, string? statement = null, object? sentArguments = null, bool stp = false)
        {
            var args = JsonSerializer.Serialize(arguments);
            statement ??= Hub.Statement(sub, tool, args, mode, tamper: stp ? c => { c["stp"] = true; tamper?.Invoke(c); } : tamper);
            return SendAsync(Rpc("tools/call", new { name = tool, arguments = sentArguments ?? arguments }), statement, bearer);
        }

        public static (bool IsError, string Text) Result(Reply reply)
        {
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return (reply.Result.GetProperty("isError").GetBoolean(), reply.Result.GetProperty("content")[0].GetProperty("text").GetString()!);
        }

        public Task<long> ItemsAsync(Guid user) => Db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", user);

        public async Task FreeAsync(Guid user, string tool, string mode) =>
            await Db.ExecAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, $3, now())", user, tool, mode);

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    private static string Reason(Reply r) => r.Error.GetProperty("data").GetProperty("reason").GetString()!;

    // ---- a right statement ----

    [Fact]
    public async Task A_right_statement_runs_a_read_as_its_person_only_and_the_line_names_the_client_and_the_mode()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 3);
        await w.Kit.SeedItemsAsync(w.Bea.Id, 1);

        var reply = await w.CallAsync("read_items", new { });
        var (error, text) = World.Result(reply);
        Assert.False(error);
        var items = Parse(text)["items"]!["items"]!.AsArray();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal(w.Mia.Id, w.Db.ScalarAsync<Guid>("select user_id from sk_items where id = $1", Guid.Parse(i!["id"]!.GetValue<string>())).Result));
        Assert.Equal("mia | via=hub client=Claude_Code cli=claude-code tool=read_items result=ok mode=read", (await HistoryAsync(w.Db)).Single());

        // person B's sub is person B: never A's rows, and A's entry by its id is not found for B
        var bea = Parse(World.Result(await w.CallAsync("read_items", new { }, sub: "sub-bea")).Text)["items"]!["items"]!.AsArray();
        Assert.Single(bea);
        var miaItem = await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 limit 1", w.Mia.Id);
        var (peek, peekText) = World.Result(await w.CallAsync("read_item", new { id = miaItem }, sub: "sub-bea"));
        Assert.True(peek);
        Assert.DoesNotContain("Item <", peekText);
        Assert.False(World.Result(await w.CallAsync("read_item", new { id = miaItem })).IsError);

        // the list of tools is the person's, with a statement for that very request (the method is the tool; the arguments are the params)
        var list = await w.SendAsync(Rpc("tools/list"), w.Hub.Statement("sub-mia", "tools/list"));
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Contains("read_items", list.Result.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal("invalid_statement", (await w.SendAsync(Rpc("tools/list"), w.Hub.Statement("sub-mia", "ping"))).ErrorCode);
        // the counts of a call are told, as for every call of this door
        Assert.Contains("wtrips=0", reply.Counts);
    }

    [Fact]
    public async Task An_approved_statement_writes_exactly_the_approved_values_once_and_a_dangerous_tool_too_and_the_line_has_no_value()
    {
        await using var w = await World.CreateAsync();
        var created = await w.CallAsync("create_item", new { title = "Buy plutonium", note = "secret note" }, mode: "approved");
        var (error, text) = World.Result(created);
        Assert.False(error);
        var made = Guid.Parse(Parse(text).GetValue<string>());
        Assert.Equal(w.Mia.Id, await w.Db.ScalarAsync<Guid>("select user_id from sk_items where id = $1", made));
        Assert.Equal("Buy plutonium", await w.Db.ScalarAsync<string>("select title from sk_items where id = $1", made));
        Assert.Contains($"mia | via=hub client=Claude_Code cli=claude-code tool=create_item result=ok mode=approved id={made:D}", await HistoryAsync(w.Db));
        Assert.DoesNotContain("plutonium", await w.Db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));
        Assert.DoesNotContain("secret", await w.Db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));

        // a dangerous tool runs when approved with a fresh second factor (stp, decision 353; never freed), and then the entry is gone
        var (gone, _) = World.Result(await w.CallAsync("delete_item", new { id = made }, mode: "approved", stp: true));
        Assert.False(gone);
        Assert.Equal(0, await w.ItemsAsync(w.Mia.Id));

        // the statement is for exactly these values: other values are refused before anything runs, and so is a replay of the very same statement
        var args = JsonSerializer.Serialize(new { title = "Buy tea", note = "" });
        var statement = w.Hub.Statement("sub-mia", "create_item", args, "approved");
        var other = await w.SendAsync(Rpc("tools/call", new { name = "create_item", arguments = new { title = "Buy plutonium", note = "" } }), statement);
        Assert.Equal(HttpStatusCode.Unauthorized, other.Status);
        Assert.Equal("args", Reason(other));
        Assert.Equal(0, await w.ItemsAsync(w.Mia.Id));
        var first = await w.SendAsync(Rpc("tools/call", new { name = "create_item", arguments = new { title = "Buy tea", note = "" } }), statement);
        Assert.False(World.Result(first).IsError);
        var again = await w.SendAsync(Rpc("tools/call", new { name = "create_item", arguments = new { title = "Buy tea", note = "" } }), statement);
        Assert.Equal(HttpStatusCode.Unauthorized, again.Status);
        Assert.Equal("replay", Reason(again));
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        // the same values written another way (order of the members, white space) are the same values (RFC 8785)
        var reordered = await w.SendAsync("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"create_item","arguments":{ "note": "", "title":"Buy tea" }}}""", w.Hub.Statement("sub-mia", "create_item", args, "approved"));
        Assert.False(World.Result(reordered).IsError);
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
    }

    [Fact]
    public async Task A_dangerous_tool_runs_on_the_approved_press_alone_and_stp_is_no_longer_asked()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 2);
        Guid[] items = [await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 order by id limit 1", w.Mia.Id), await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 order by id offset 1 limit 1", w.Mia.Id)];
        static string Code(string text) => Parse(text)["error"]!.GetValue<string>();

        // approved without stp: the person's press on the card is the confirmation (decision 610), the dangerous tool runs once
        Assert.False(World.Result(await w.CallAsync("delete_item", new { id = items[0] }, mode: "approved")).IsError);
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        // a hub that still sends stp: false or true is read as before, and it changes nothing
        Assert.False(World.Result(await w.CallAsync("delete_item", new { id = items[1] }, mode: "approved", tamper: c => c["stp"] = false)).IsError);
        Assert.Equal(0, await w.ItemsAsync(w.Mia.Id));
        // stp never frees a dangerous tool: a freed statement still asks
        Assert.Equal("approval_needed", Code(World.Result(await w.CallAsync("delete_item", new { id = items[1] }, mode: "freed", stp: true)).Text));
        Assert.Contains("tool=delete_item result=ok mode=approved", string.Join('\n', await HistoryAsync(w.Db)));
    }

    [Fact]
    public async Task A_yes_from_a_card_in_another_app_runs_a_routine_tool_but_never_a_dangerous_one()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 1);
        var item = await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", w.Mia.Id);
        static string Code(string text) => Parse(text)["error"]!.GetValue<string>();

        // decision 612: the danger mark the card's app sends is not trusted, so a press on a card never approves a dangerous tool; it asks, with the preview, and nothing is done
        var (error, text) = World.Result(await w.CallAsync("delete_item", new { id = item }, mode: "approved", tamper: c => c["via"] = "card"));
        Assert.True(error);
        Assert.Equal("approval_needed", Code(text));
        Assert.NotNull(Parse(text)["preview"]);
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        // a routine tool runs on the card's yes; the hub's own sheet ("sheet", or no via) approves the dangerous one
        Assert.False(World.Result(await w.CallAsync("create_item", new { title = "Buy tea", note = "" }, mode: "approved", tamper: c => c["via"] = "card")).IsError);
        Assert.False(World.Result(await w.CallAsync("delete_item", new { id = item }, mode: "approved", tamper: c => c["via"] = "sheet")).IsError);
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
    }

    [Fact]
    public async Task The_mode_of_the_statement_decides_what_may_run_a_read_mode_never_writes_and_freed_only_when_the_apps_own_list_says_so()
    {
        await using var w = await World.CreateAsync();
        var item = Guid.Empty;
        await w.Kit.SeedItemsAsync(w.Mia.Id, 1);
        item = await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", w.Mia.Id);
        static string Code(string text) => Parse(text)["error"]!.GetValue<string>();

        // mode read on a write, and mode freed for a tool the person did not free: asks first, nothing is done
        var asked = World.Result(await w.CallAsync("create_item", new { title = "x", note = "" }, mode: "read"));
        Assert.True(asked.IsError);
        Assert.Equal("approval_needed", Code(asked.Text));
        Assert.Equal("approval_needed", Code(World.Result(await w.CallAsync("create_item", new { title = "x", note = "" }, mode: "freed")).Text));
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        // the statement's word is not enough: freed counts only when the person freed it in this app, and only for that person
        await w.FreeAsync(w.Mia.Id, "create_item", "free");
        Assert.False(World.Result(await w.CallAsync("create_item", new { title = "freed", note = "" }, mode: "freed")).IsError);
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        Assert.Equal("approval_needed", Code(World.Result(await w.CallAsync("create_item", new { title = "other", note = "" }, sub: "sub-bea", mode: "freed")).Text));
        Assert.Equal(0, await w.ItemsAsync(w.Bea.Id));
        // freed is not approved: a tool that is only freed does not run on a claim of "approved" with a mismatch, and a dangerous one is never freed
        await w.FreeAsync(w.Mia.Id, "delete_item", "free");
        var (denied, deniedText) = World.Result(await w.CallAsync("delete_item", new { id = item }, mode: "freed"));
        Assert.True(denied);
        Assert.Equal("approval_needed", Code(deniedText));
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        // the history says what was claimed when it did not run, and how it came to run when it did
        var lines = await HistoryAsync(w.Db);
        Assert.Contains("mia | via=hub client=Claude_Code cli=claude-code tool=create_item result=approval_needed mode=read", lines);
        Assert.Contains("mia | via=hub client=Claude_Code cli=claude-code tool=delete_item result=approval_needed mode=freed", lines);
        Assert.Single(lines, l => l.Contains("tool=create_item result=ok mode=freed"));
        // a read runs whatever the mode says
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, mode: "freed")).IsError);
    }

    // ---- every check has its refusal ----

    private static readonly (string Name, string Reason, Action<Dictionary<string, object>>? Tamper, string? Typ, bool WrongKey)[] Broken =
    [
        ("typ is JWT (an ID token's)", "typ", null, "JWT", false),
        ("typ is logout+jwt", "typ", null, "logout+jwt", false),
        ("typ is in other case", "typ", null, "TOOL+JWT", false),
        ("signed with another key", "signature", null, null, true),
        ("issuer is another hub", "issuer", c => c["iss"] = "https://other-hub.example", null, false),
        ("issuer is missing", "issuer", c => c.Remove("iss"), null, false),
        ("audience is another app", "audience", c => c["aud"] = "https://notes.example", null, false),
        ("audience is a list that holds this app", "audience", c => c["aud"] = new[] { "http://localhost" }, null, false),
        ("audience is missing", "audience", c => c.Remove("aud"), null, false),
        ("it has expired", "expired", c => { c["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 200; c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 140; }, null, false),
        ("it was issued in the future", "not_yet", c => { c["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 100; c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 160; }, null, false),
        ("it lives longer than a minute", "lifetime", c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 400, null, false),
        ("it ends before it began", "lifetime", c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5, null, false),
        ("exp is missing", "claims", c => c.Remove("exp"), null, false),
        ("iat is missing", "claims", c => c.Remove("iat"), null, false),
        ("azp is another app", "azp", c => c["azp"] = "notes", null, false),
        ("azp is the app itself", "azp", c => c["azp"] = "startapp", null, false),
        ("azp is missing", "claims", c => c.Remove("azp"), null, false),
        ("the tool is another one", "tool", c => c["tool"] = "read_item", null, false),
        ("the tool is missing", "claims", c => c.Remove("tool"), null, false),
        ("the arguments are other ones", "args", c => c["args"] = Base.Web.ToolArgs.Fingerprint("""{"limit":1}"""), null, false),
        ("the arguments are not a fingerprint", "claims", c => c["args"] = "short", null, false),
        ("the jti is too short", "claims", c => c["jti"] = "short", null, false),
        ("the jti is missing", "claims", c => c.Remove("jti"), null, false),
        ("the mode is unknown", "claims", c => c["mode"] = "root", null, false),
        ("the mode is missing", "claims", c => c.Remove("mode"), null, false),
        ("the client is missing", "claims", c => c.Remove("cli"), null, false),
        ("the client has no name", "claims", c => c["cli"] = new Dictionary<string, object> { ["id"] = "claude-code" }, null, false),
        ("the person is missing", "claims", c => c.Remove("sub"), null, false),
        ("stp is a string", "claims", c => c["stp"] = "true", null, false),
        ("stp is a number", "claims", c => c["stp"] = 1, null, false),
        ("stp is null", "claims", c => c["stp"] = null!, null, false),
        ("via is another word", "claims", c => c["via"] = "button", null, false),
        ("via is not a text", "claims", c => c["via"] = 1, null, false),
    ];

    [Fact]
    public async Task Every_check_of_the_statement_has_its_own_refusal_and_nothing_runs_and_no_line_is_written()
    {
        await using var w = await World.CreateAsync();
        var args = new { title = "x", note = "" };
        var json = JsonSerializer.Serialize(args);
        var body = Rpc("tools/call", new { name = "create_item", arguments = args });

        foreach (var (name, reason, tamper, typ, wrongKey) in Broken)
        {
            var statement = w.Hub.Statement("sub-mia", "create_item", json, "approved", tamper: tamper, typ: typ ?? "tool+jwt", signWith: wrongKey ? w.Hub.OtherKey : null);
            var reply = await w.SendAsync(body, statement);
            Assert.True(HttpStatusCode.Unauthorized == reply.Status, $"{name}: {reply.Status}");
            Assert.Equal("invalid_statement", reply.ErrorCode);
            Assert.True(reason == Reason(reply), $"{name}: the word was '{Reason(reply)}'");
            Assert.Equal("Bearer", reply.Response.Headers.WwwAuthenticate.ToString());
        }
        Assert.Equal(0, await w.ItemsAsync(w.Mia.Id));
        Assert.Empty(await HistoryAsync(w.Db));          // a refused statement has no person yet: no line, as for a wrong token

        // the same arguments with the right statement run: the refusals above were about the statements, not the call
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "approved")).IsError);
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));

        // a statement that is not a JWT, an empty one, a very long one, a signature that was changed, and an unsigned one
        var good = w.Hub.Statement("sub-mia", "create_item", json, "approved");
        var parts = good.Split('.');
        var flipped = parts[0] + "." + parts[1] + "." + (parts[2][0] == 'A' ? "B" : "A") + parts[2][1..];
        var swapped = parts[0] + "." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"sub-bea"}""")).TrimEnd('=') + "." + parts[2];
        foreach (var junk in new[] { "not-a-jwt", "a.b.c", new string('x', 5000), flipped, swapped, parts[0] + "." + parts[1] + "." })
        {
            var reply = await w.SendAsync(body, junk);
            Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
            Assert.Equal("invalid_statement", reply.ErrorCode);
            Assert.Contains(Reason(reply), new[] { "malformed", "signature", "typ" });
        }
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
    }

    [Fact]
    public async Task A_statement_for_another_person_than_the_one_who_exists_is_not_found_and_a_blocked_person_is_the_same()
    {
        await using var w = await World.CreateAsync();
        var local = await w.Kit.AddPersonAsync("dora", "member");              // a person of this app with no link to the hub
        var args = new { title = "x", note = "" };
        foreach (var sub in new[] { "sub-nobody", "dora", local.Id.ToString("D") })
        {
            var reply = await w.CallAsync("create_item", args, sub: sub, mode: "approved");
            Assert.Equal(HttpStatusCode.NotFound, reply.Status);
            Assert.Equal("not_found", reply.ErrorCode);
        }
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Bea.Id);
        var blocked = await w.CallAsync("create_item", args, sub: "sub-bea", mode: "approved");
        Assert.Equal(HttpStatusCode.NotFound, blocked.Status);
        Assert.Equal("not_found", blocked.ErrorCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items"));
        Assert.Empty(await HistoryAsync(w.Db));
        // the statement was used up by it, as every statement that reached the person
        var statement = w.Hub.Statement("sub-nobody", "read_items");
        Assert.Equal("not_found", (await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), statement)).ErrorCode);
        Assert.Equal("replay", Reason(await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), statement)));
    }

    [Fact]
    public async Task The_write_check_holds_a_hub_caller_only_while_the_key_the_scope_the_person_and_the_role_stand()
    {
        await using var w = await World.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var gate = w.Kit.App.Services.GetRequiredService<ISessionGate>();
        var caller = new Caller(w.Mia.Id, "member", "mia", "system", "auto", null, w.AppId, "", false, Via: Via.Hub, Client: "c", Approved: true);
        async Task<bool> Holds(Caller c) { await using var tx = await SqlTx.BeginAsync(w.Db.Data, ct); try { return await gate.HoldsAsync(tx, c, ct); } finally { await tx.RollbackAsync(); } }

        Assert.True(await Holds(caller));
        Assert.False(await Holds(caller with { Role = "admin" }));                              // the role changed under the call
        Assert.False(await Holds(caller with { UserId = Guid.NewGuid() }));                     // a person that is not there
        Assert.False(await Holds(caller with { Via = Via.Token }));                             // as a token or a session it is none
        Assert.False(await Holds(caller with { Via = Via.Browser }));
        Assert.False(await Holds(caller with { SessionId = Guid.NewGuid() }));                  // another key
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Mia.Id);
        Assert.False(await Holds(caller));                                                      // blocked inside the write: nothing is written
        await w.Db.ExecAsync("update users set state = 'active' where id = $1", w.Mia.Id);
        Assert.True(await Holds(caller));
        await w.Db.ExecAsync("update users set hub_sub = null where id = $1", w.Mia.Id);
        Assert.False(await Holds(caller));                                                      // no longer linked to the hub
        await w.Db.ExecAsync("update users set hub_sub = 'sub-mia' where id = $1", w.Mia.Id);
        await w.Db.ExecAsync("update connected_apps set scopes = array['demo.read'] where id = $1", w.AppId);
        Assert.False(await Holds(caller));                                                      // the app lost the scope
        await w.Db.ExecAsync("update connected_apps set scopes = array['tools'] where id = $1", w.AppId);
        Assert.True(await Holds(caller));
        await w.Db.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where id = $1", w.AppId);
        Assert.False(await Holds(caller));                                                      // the key was taken back

        // and in the door: the key taken back is a wrong key at once, and a blocked person is not found
        Assert.Equal("invalid_token", (await w.CallAsync("read_items", new { })).ErrorCode);
    }

    // ---- the statement alone (no connect key, the owner's one-click order) ----

    /// <summary>The address this app holds for itself (<c>site.address</c>), which the hub's statement must name as its audience when no key brings it.</summary>
    private static void OwnAddress(World w, string origin = "http://localhost") => w.Kit.App.Services.GetRequiredService<PasskeySite>().Apply(JsonSerializer.Serialize(origin));

    private Task<Reply> Alone(World w, string tool, object args, string? statement = null, string sub = "sub-mia", string mode = "read") =>
        w.SendAsync(Rpc("tools/call", new { name = tool, arguments = args }), statement ?? w.Hub.Statement(sub, tool, JsonSerializer.Serialize(args), mode), noBearer: true);

    [Fact]
    public async Task A_statement_alone_runs_as_its_person_through_every_gate_and_the_hub_stand_in_counts_it()
    {
        await using var w = await World.CreateAsync();
        OwnAddress(w);
        await w.Kit.SeedItemsAsync(w.Mia.Id, 2);
        var (error, text) = World.Result(await Alone(w, "read_items", new { }));
        Assert.False(error);
        Assert.Equal(2, Parse(text)["items"]!["items"]!.AsArray().Count);
        Assert.Equal("mia | via=hub client=Claude_Code cli=claude-code tool=read_items result=ok mode=read", (await HistoryAsync(w.Db)).Single());
        // initialize and tools/list go through the same check
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(Rpc("tools/list"), w.Hub.Statement("sub-mia", "tools/list"), noBearer: true)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(Rpc("initialize"), w.Hub.Statement("sub-mia", "initialize"), noBearer: true)).Status);
        // the other gates stay: a read-mode statement never writes, an unknown person is not found
        Assert.Equal("approval_needed", Parse(World.Result(await Alone(w, "create_item", new { title = "x", note = "" })).Text)["error"]!.GetValue<string>());
        Assert.Equal(0, await w.ItemsAsync(w.Bea.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await Alone(w, "read_items", new { }, sub: "sub-nobody")).Status);
        // an approved write runs, with its line inside the write's transaction, and the check of the write holds through the hub's link (no key's row)
        var made = await Alone(w, "create_item", new { title = "Tea", note = "" }, mode: "approved");
        Assert.False(World.Result(made).IsError);
        Assert.Equal(3, await w.ItemsAsync(w.Mia.Id));
        var gate = w.Kit.App.Services.GetRequiredService<ISessionGate>();
        var caller = new Caller(w.Mia.Id, "member", "mia", "system", "auto", null, HubCallerReader.HubAiApp, "", false, Via: Via.Hub, Client: "c", Approved: true) { HubIssuer = w.Hub.Url };
        async Task<bool> Holds(Caller c) { await using var tx = await SqlTx.BeginAsync(w.Db.Data, TestContext.Current.CancellationToken); try { return await gate.HoldsAsync(tx, c, TestContext.Current.CancellationToken); } finally { await tx.RollbackAsync(); } }
        Assert.True(await Holds(caller));
        Assert.False(await Holds(caller with { Role = "admin" }));
        Assert.False(await Holds(caller with { HubIssuer = "https://other.example" }));          // the hub of the statement is not the one this app is linked to
        Assert.False(await Holds(caller with { HubIssuer = null }));
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Mia.Id);
        Assert.False(await Holds(caller));
        await w.Db.ExecAsync("update users set state = 'active' where id = $1", w.Mia.Id);
        await w.Db.ExecAsync("update instance_settings set value = 'false'::jsonb where key = 'hub.enabled'");
        Assert.False(await Holds(caller));                                                       // the hub's link was switched off
    }

    [Fact]
    public async Task A_statement_alone_is_refused_when_replayed_for_another_audience_changed_arguments_expired_or_of_another_hub_or_with_no_hub_and_a_key_only_call_is_unchanged()
    {
        await using var w = await World.CreateAsync();
        OwnAddress(w);
        var args = new { };
        // replayed: the same statement twice
        var s = w.Hub.Statement("sub-mia", "read_items");
        Assert.Equal(HttpStatusCode.OK, (await Alone(w, "read_items", args, s)).Status);
        var again = await Alone(w, "read_items", args, s);
        Assert.Equal(HttpStatusCode.Unauthorized, again.Status);
        Assert.Equal("replay", Reason(again));
        // another audience
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args, w.Hub.Statement("sub-mia", "read_items", audience: "https://other.example"))).Status);
        // changed arguments
        var changed = await w.SendAsync(Rpc("tools/call", new { name = "read_item", arguments = new { id = Guid.NewGuid() } }), w.Hub.Statement("sub-mia", "read_item", JsonSerializer.Serialize(new { id = Guid.NewGuid() })), noBearer: true);
        Assert.Equal("args", Reason(changed));
        // expired (past the life and the skew)
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args, w.Hub.Statement("sub-mia", "read_items", tamper: c => { c["iat"] = (long)c["iat"] - 600; c["exp"] = (long)c["exp"] - 600; }))).Status);
        // a statement of a hub that is not this app's (another signing key under the same address)
        using var stranger = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args, w.Hub.Statement("sub-mia", "read_items", signWith: stranger))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args, w.Hub.Statement("sub-mia", "read_items", tamper: c => c["iss"] = "https://hub.example"))).Status);
        // none of them wrote a line or ran
        Assert.Single(await HistoryAsync(w.Db));
        // an app with no address of its own has no audience to match; an app with no hub linked trusts no statement
        OwnAddress(w, "https://elsewhere.example");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args)).Status);
        OwnAddress(w);
        Assert.Equal(HttpStatusCode.OK, (await Alone(w, "read_items", args)).Status);
        await w.Db.ExecAsync("update instance_settings set value = 'false'::jsonb where key = 'hub.enabled'");
        await w.Kit.App.Services.GetRequiredService<HubSettingsStore>().RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args)).Status);
        // a key only call without a statement is what it was; a key with a statement runs as before
        Assert.Equal("statement_required", (await w.SendAsync(Rpc("ping"), statement: null)).ErrorCode);
    }

    [Fact]
    public async Task A_statement_alone_must_be_for_the_hubs_ai_app_and_junk_costs_no_discovery_and_a_flood_is_told_to_wait()
    {
        await using var w = await World.CreateAsync();
        OwnAddress(w);
        var args = new { };
        // another azp than the one the hub publishes
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args, w.Hub.Statement("sub-mia", "read_items", azp: "other-app"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Alone(w, "read_items", args)).Status);
        // a hub that publishes no id for its AI app: no statement alone (and the key path is not affected)
        w.Hub.AiAzp = null;
        w.Kit.App.Services.GetRequiredService<HubDirectory>().Forget();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Alone(w, "read_items", args)).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.CallAsync("read_items", args)).Status);
        w.Hub.AiAzp = "ai";
        // junk: refused at the shape, without one request to the hub; after ten failures the address waits (429)
        w.Kit.App.Services.GetRequiredService<HubDirectory>().Forget();
        var before = w.Hub.DiscoveryRequests;
        HttpStatusCode last = default;
        for (var i = 0; i < 14; i++) last = (await w.SendAsync(Rpc("ping"), "not.a.statement" + i, noBearer: true)).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.Equal(before, w.Hub.DiscoveryRequests);
        // the address that waits is refused even with a right statement, still without a request to the hub
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Alone(w, "read_items", args)).Status);
        Assert.Equal(before, w.Hub.DiscoveryRequests);
    }

    // ---- the key and the header ----

    [Fact]
    public async Task A_connect_key_without_a_statement_is_refused_and_is_never_a_person_by_itself_and_a_header_without_a_key_is_missing_credentials()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 1);
        foreach (var body in new[] { Rpc("tools/list"), Rpc("ping"), Rpc("initialize"), Rpc("tools/call", new { name = "read_items", arguments = new { } }) })
        {
            var reply = await w.SendAsync(body, statement: null);
            Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
            Assert.Equal("statement_required", reply.ErrorCode);
            Assert.False(reply.Json.TryGetProperty("result", out _));
        }
        // it was no wrong token: the count of wrong tokens of this address did not move, so a right token still passes after many such calls
        for (var i = 0; i < 15; i++) Assert.Equal("statement_required", (await w.SendAsync(Rpc("ping"), statement: null)).ErrorCode);
        var (token, _) = await TokenAsync(w.Db, w.Mia.Id);
        Assert.Equal(HttpStatusCode.OK, (await AsAsync(w.Kit, token, "ping")).Status);
        // a statement without a key
        Assert.Equal("missing_token", (await w.SendAsync(Rpc("ping"), w.Hub.Statement("sub-mia", "ping"), noBearer: true)).ErrorCode);        // this app holds no address of its own here: a statement alone has no audience to match (see the tests of the statement alone)
        // two statements in two headers are not one statement
        var s1 = w.Hub.Statement("sub-mia", "ping");
        var s2 = w.Hub.Statement("sub-mia", "ping");
        var two = await w.SendAsync(Rpc("ping"), s1, moreStatements: s2);
        Assert.Equal("invalid_statement", two.ErrorCode);
        Assert.Equal("malformed", Reason(two));
        Assert.Empty(await HistoryAsync(w.Db));
    }

    [Fact]
    public async Task An_access_token_with_a_stray_header_is_refused_and_a_token_without_it_still_runs_as_its_own_person()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 2);
        await w.Kit.SeedItemsAsync(w.Bea.Id, 1);
        var (beaToken, _) = await TokenAsync(w.Db, w.Bea.Id);
        // a token with a statement for somebody else: refused, never the statement's person and never the token's
        var stray = await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), w.Hub.Statement("sub-mia", "read_items"), bearer: beaToken);
        Assert.Equal(HttpStatusCode.Unauthorized, stray.Status);
        Assert.Equal("invalid_token", stray.ErrorCode);
        Assert.Empty(await HistoryAsync(w.Db));
        // the same token without the header: the token's own person
        var own = await AsAsync(w.Kit, beaToken, "tools/call", new { name = "read_items", arguments = new { } });
        Assert.Single(Parse(own.Result.GetProperty("content")[0].GetProperty("text").GetString()!)["items"]!["items"]!.AsArray());
        Assert.Contains("via=token", (await HistoryAsync(w.Db)).Single());
        // the session value of a person as the key does not make a statement work either, and neither does the key of another scope, a revoked key or a made-up one
        foreach (var bearer in new[] { w.Mia.Id.ToString(), "cak_" + new string('x', 43), "bat_" + new string('x', 43) })
            Assert.Equal("invalid_token", (await w.CallAsync("read_items", new { }, bearer: bearer)).ErrorCode);
        await w.Db.ExecAsync("update connected_apps set scopes = array['demo.read']");
        Assert.Equal("invalid_token", (await w.CallAsync("read_items", new { })).ErrorCode);                     // a key that does not hold the scope tools
        await w.Db.ExecAsync("update connected_apps set scopes = array['tools']");
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
    }

    [Fact]
    public async Task A_key_that_gave_no_id_at_connect_can_never_use_a_statement_and_the_statement_is_compared_with_the_stored_id()
    {
        await using var w = await World.CreateAsync();
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
        await w.Db.ExecAsync("update connected_apps set client_id = null");
        var none = await w.CallAsync("read_items", new { });
        Assert.Equal("azp", Reason(none));
        await w.Db.ExecAsync("update connected_apps set client_id = 'ai2'");
        Assert.Equal("azp", Reason(await w.CallAsync("read_items", new { })));                                       // not a prefix, not a case: exactly the stored id
        Assert.Equal("azp", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["azp"] = "AI2")));
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, tamper: c => c["azp"] = "ai2")).IsError);
    }

    [Fact]
    public async Task M2_the_audience_is_the_address_the_grant_named_and_a_forged_Host_or_forwarded_host_does_not_make_a_statement_for_another_app_pass()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 2);
        var body = Rpc("tools/call", new { name = "read_items", arguments = new { } });
        var forged = w.Hub.Statement("sub-mia", "read_items", "{}", "read", audience: "http://evil.example");       // made for the app at evil.example; this app was connected as http://localhost

        // the request says it was sent to evil.example, by Host and by the forwarding headers: the statement is still not for this app
        foreach (var (name, value) in new[] { ("Host", "evil.example"), ("X-Forwarded-Host", "evil.example") })
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + w.Key);
            req.Headers.TryAddWithoutValidation(ToolPaths.StatementHeader, forged);
            req.Headers.TryAddWithoutValidation(name, value);
            if (name == "X-Forwarded-Host") req.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "http");
            var response = await w.Kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains("audience", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        // the statement for the address the grant named passes, whatever Host the request carries
        var right = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        right.Headers.TryAddWithoutValidation("Authorization", "Bearer " + w.Key);
        right.Headers.TryAddWithoutValidation(ToolPaths.StatementHeader, w.Hub.Statement("sub-mia", "read_items", "{}", "read"));
        right.Headers.TryAddWithoutValidation("X-Forwarded-Host", "evil.example");
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.Client.SendAsync(right, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task L4_a_write_stores_the_used_statement_in_its_own_transaction_so_a_restart_does_not_let_it_write_twice()
    {
        await using var w = await World.CreateAsync();
        await w.Db.ExecAsync("insert into used_statements (jti, expires_at) values ('long-gone-statement', '2000-01-01T00:00:00Z')");
        var args = JsonSerializer.Serialize(new { title = "Buy tea", note = "" });
        var statement = w.Hub.Statement("sub-mia", "create_item", args, "approved");
        var body = Rpc("tools/call", new { name = "create_item", arguments = new { title = "Buy tea", note = "" } });

        var first = await w.SendAsync(body, statement);
        Assert.False(World.Result(first).IsError);
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from used_statements where expires_at > now()"));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from used_statements where jti = 'long-gone-statement'"));          // the ones that ran out go with the next use

        // the process starts again: the memory is empty, the database is not
        w.Kit.App.Services.GetRequiredService<StatementReplays>().Forget();
        var again = await w.SendAsync(body, statement);
        Assert.Equal(HttpStatusCode.Unauthorized, again.Status);
        Assert.Equal("replay", Reason(again));
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));                                                                                   // nothing was written a second time
        Assert.Single(await HistoryAsync(w.Db), l => l.Contains("tool=create_item result=ok"));

        // a statement refused before the write (other values than approved) uses nothing up, and another statement is another statement
        var missing = w.Hub.Statement("sub-mia", "delete_item", JsonSerializer.Serialize(new { id = Guid.NewGuid() }), "approved");
        var failed = await w.SendAsync(Rpc("tools/call", new { name = "delete_item", arguments = new { id = Guid.NewGuid() } }), missing);
        Assert.Equal(HttpStatusCode.Unauthorized, failed.Status);                                                                        // other values than approved: refused before anything ran
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from used_statements"));
        var third = w.Hub.Statement("sub-mia", "create_item", args, "approved");
        Assert.False(World.Result(await w.SendAsync(body, third)).IsError);
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        Assert.Equal(2, await w.Db.ScalarAsync<long>("select count(*) from used_statements"));
        // a read keeps the memory only: after a restart a statement for a read may be shown again (nothing is changed by it)
        var read = w.Hub.Statement("sub-mia", "read_items", "{}", "read");
        var readBody = Rpc("tools/call", new { name = "read_items", arguments = new { } });
        Assert.False(World.Result(await w.SendAsync(readBody, read)).IsError);
        Assert.Equal("replay", Reason(await w.SendAsync(readBody, read)));
        Assert.Equal(2, await w.Db.ScalarAsync<long>("select count(*) from used_statements"));
    }

    [Fact]
    public async Task The_hub_must_be_connected_and_switched_on_and_this_app_the_audience_and_a_hub_that_is_gone_is_unavailable_not_trusted()
    {
        await using var w = await World.CreateAsync(configureHub: false);
        var none = await w.CallAsync("read_items", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, none.Status);                                                  // no hub: no statement can be checked
        Assert.Equal("statement_unavailable", none.ErrorCode);
        await w.ConfigureHubAsync(enabled: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await w.CallAsync("read_items", new { })).Status);
        await w.ConfigureHubAsync();
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);

        // the audience is the origin the request reached this app at, in its one form: the same host in other case is the same, another port is another app
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, tamper: c => c["aud"] = "http://localhost")).IsError);
        Assert.Equal("audience", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["aud"] = "http://localhost:8080")));
        Assert.Equal("audience", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["aud"] = "http://localhost/")));
        Assert.Equal("audience", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["aud"] = "https://localhost")));
        // the audience is compared with the address the grant named, never with what the request says (decision 352)
        Assert.Equal("audience", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["aud"] = "http://evil.example")));
        await w.Db.ExecAsync("update connected_apps set base_url = null where id = $1", w.AppId);
        Assert.Equal("audience", Reason(await w.CallAsync("read_items", new { })));                                   // a key connected before the address was kept cannot use a statement
        await w.Db.ExecAsync("update connected_apps set base_url = 'http://localhost' where id = $1", w.AppId);
        // the issuer is exactly the hub's address (a trailing slash is another issuer)
        Assert.Equal("issuer", Reason(await w.CallAsync("read_items", new { }, tamper: c => c["iss"] = w.Hub.Url + "/")));
        // the hub goes away: its keys are known for a while, a hub that never was reachable gives no trust
        await using var cold = await World.CreateAsync();
        await cold.Hub.StopAsync();
        var unreachable = await cold.CallAsync("read_items", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unreachable.Status);
        Assert.Equal("hub_unreachable", Reason(unreachable));
    }

    // ---- the keys of the hub ----

    [Fact]
    public async Task A_new_key_of_the_hub_is_found_by_its_kid_and_the_old_one_stops_working()
    {
        await using var w = await World.CreateAsync();
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);                                  // the keys are read and kept
        var read = w.Hub.JwksRequests;

        w.Hub.Rotated = true;
        // within a minute the keys are not read again (the directory allows it once a minute): the new key is not known yet
        Assert.Equal("signature", Reason(await w.CallAsync("read_items", new { })));
        Assert.Equal(read, w.Hub.JwksRequests);
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);                                  // the unknown kid reads the keys once more, and finds it
        Assert.Equal(read + 1, w.Hub.JwksRequests);
        // the statement signed with the old key (and the old kid) is not the hub's any more
        var old = w.Hub.Statement("sub-mia", "read_items", "{}", signWith: w.Hub.Key, kid: TestHub.Kid);
        Assert.Equal("signature", Reason(await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), old)));
    }

    // ---- not an ID token, not a logout token ----

    [Fact]
    public async Task An_ID_token_is_no_statement_and_a_statement_is_no_ID_token_and_no_logout_token()
    {
        await using var w = await World.CreateAsync();
        var tokens = w.Kit.App.Services.GetRequiredService<HubTokens>();
        var directory = w.Kit.App.Services.GetRequiredService<HubDirectory>();
        var ct = TestContext.Current.CancellationToken;
        var meta = (await directory.DiscoverAsync(w.Hub.Url, ct)).Value;

        // an ID token the hub signed, in the place of a statement: refused for its type, before its claims are looked at
        var id = w.Hub.IdTokenFor("sub-mia", "http://localhost");
        var asStatement = await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), id);
        Assert.Equal("typ", Reason(asStatement));
        // even one that carries every claim of a statement (the signer's mistake): the type is the hub's word for what a token is
        var cheat = w.Hub.Statement("sub-mia", "read_items", "{}", typ: "JWT");
        Assert.Equal("typ", Reason(await w.SendAsync(Rpc("tools/call", new { name = "read_items", arguments = new { } }), cheat)));

        // a statement as an ID token: it has the issuer, the audience (made the sign-in client's), a nonce, a sid and a lifetime, and only its type is wrong
        var asId = w.Hub.Statement("sub-mia", "read_items", tamper: c => { c["aud"] = TestHub.ClientId; c["nonce"] = "n-1"; c["sid"] = "sid-1"; });
        Assert.False((await tokens.ValidateIdTokenAsync(asId, meta, TestHub.ClientId, "n-1", ct)).Ok);
        // ... while the same claims with the type of an ID token are one (so the type, and nothing else, is what refuses it)
        var real = w.Hub.Statement("sub-mia", "read_items", typ: "JWT", tamper: c => { c["aud"] = TestHub.ClientId; c["nonce"] = "n-1"; c["sid"] = "sid-1"; });
        Assert.True((await tokens.ValidateIdTokenAsync(real, meta, TestHub.ClientId, "n-1", ct)).Ok);
        // as a logout token
        var event_ = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = new Dictionary<string, object>() };
        var asLogout = w.Hub.Statement("sub-mia", "read_items", tamper: c => { c["aud"] = TestHub.ClientId; c["events"] = event_; });
        Assert.False((await tokens.ValidateLogoutTokenAsync(asLogout, meta, TestHub.ClientId, ct)).Ok);
        var realLogout = w.Hub.Statement("sub-mia", "read_items", typ: "logout+jwt", tamper: c => { c["aud"] = TestHub.ClientId; c["events"] = event_; });
        Assert.True((await tokens.ValidateLogoutTokenAsync(realLogout, meta, TestHub.ClientId, ct)).Ok);
        // the type in other spellings is a statement's too
        foreach (var typ in new[] { "tool+jwt", "TOOL+JWT", "application/tool+jwt" })
        {
            var spelled = w.Hub.Statement("sub-mia", "read_items", typ: typ, tamper: c => { c["aud"] = TestHub.ClientId; c["nonce"] = "n-1"; c["sid"] = "sid-1"; });
            Assert.False((await tokens.ValidateIdTokenAsync(spelled, meta, TestHub.ClientId, "n-1", ct)).Ok, typ);
        }
    }

    // ---- limits ----

    [Fact]
    public async Task The_calls_of_a_minute_are_counted_per_person_through_a_key_and_a_used_statement_is_remembered_only_until_it_cannot_pass()
    {
        await using var w = await World.CreateAsync(o => o with { Tools = new ToolDoorOptions(CallsPerMinute: 2) });
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
        var third = await w.CallAsync("read_items", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, third.Status);
        Assert.Equal("rate_limited", third.ErrorCode);
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, sub: "sub-bea")).IsError);                  // another person is another count

        // the memory of used statements: kept until exp plus the skew, then dropped; full means refused, never forgotten
        var replays = new StatementReplays(w.Kit.Accounts.Clock);
        var now = w.Kit.Accounts.Clock.GetUtcNow();
        Assert.Equal(ReplayOutcome.Fresh, replays.TryUse("ai", "j1", now + TimeSpan.FromSeconds(30)));
        Assert.Equal(ReplayOutcome.Replayed, replays.TryUse("ai", "j1", now + TimeSpan.FromSeconds(30)));
        Assert.Equal(ReplayOutcome.Fresh, replays.TryUse("other", "j1", now + TimeSpan.FromSeconds(30)));              // the same jti of another caller is another statement
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(30 + 31));
        Assert.Equal(ReplayOutcome.Fresh, replays.TryUse("ai", "j1", w.Kit.Accounts.Clock.GetUtcNow() + TimeSpan.FromSeconds(30)));      // past exp + 30 s it can no longer pass, so it may be forgotten
        Assert.Equal(1, replays.Count);                                                                                // the dropped ones are gone, not kept
        for (var i = 0; i < StatementReplays.MaxEntries - 1; i++) Assert.Equal(ReplayOutcome.Fresh, replays.TryUse("ai", "k" + i, w.Kit.Accounts.Clock.GetUtcNow() + TimeSpan.FromSeconds(60)));
        Assert.Equal(StatementReplays.MaxEntries, replays.Count);
        Assert.Equal(ReplayOutcome.Full, replays.TryUse("ai", "one-too-many", w.Kit.Accounts.Clock.GetUtcNow() + TimeSpan.FromSeconds(60)));
        Assert.Equal(ReplayOutcome.Replayed, replays.TryUse("ai", "k0", w.Kit.Accounts.Clock.GetUtcNow() + TimeSpan.FromSeconds(60)));    // nothing used was forgotten to make room
    }

    // ---- the mode chat (decision 394) ----

    /// <summary>The claims of a statement of the mode chat: the chat, the app, and the end of the chat's yes (<paramref name="endsAfter"/> seconds after <c>iat</c>). Any of them can be made wrong or left out.</summary>
    private static Action<Dictionary<string, object>> Chat(string? chat = "chat_01-A", string? app = "startapp", long? endsAfter = 3600, Action<Dictionary<string, object>>? more = null) => c =>
    {
        if (chat is not null) c["chat"] = chat;
        if (app is not null) c["app"] = app;
        if (endsAfter is { } after) c["cex"] = (long)c["iat"] + after;
        more?.Invoke(c);
    };

    [Fact]
    public async Task Chat_a_statement_of_the_mode_chat_runs_a_read_and_a_routine_write_asks_for_a_dangerous_one_and_the_line_names_the_chat_and_no_value()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Mia.Id, 1);
        var item = await w.Db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", w.Mia.Id);
        static string Code(string text) => Parse(text)["error"]!.GetValue<string>();

        // a routine write runs although the person freed nothing in this app: the chat's yes is the right
        var created = World.Result(await w.CallAsync("create_item", new { title = "Buy plutonium", note = "secret note" }, mode: "chat", tamper: Chat()));
        Assert.False(created.IsError);
        var made = Guid.Parse(Parse(created.Text).GetValue<string>());
        Assert.Equal(w.Mia.Id, await w.Db.ScalarAsync<Guid>("select user_id from sk_items where id = $1", made));
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        // a routine tool that names its undo runs too, and a read
        Assert.False(World.Result(await w.CallAsync("set_item_done", new { id = item, done = true }, mode: "chat", tamper: Chat())).IsError);
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, mode: "chat", tamper: Chat())).IsError);

        // a dangerous tool always asks: nothing is done, and the refusal carries the preview; stp does not change it (the statement may not carry it, see the refusals)
        var asked = World.Result(await w.CallAsync("delete_item", new { id = made }, mode: "chat", tamper: Chat()));
        Assert.True(asked.IsError);
        Assert.Equal("approval_needed", Code(asked.Text));
        Assert.Equal("delete this entry (a copy is kept so it can be restored)", Parse(asked.Text)["preview"]!["action"]!.GetValue<string>());
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        // another person's statement of the same chat is that person's: person B's chat is not person A's yes
        Assert.Equal(0, await w.ItemsAsync(w.Bea.Id));
        Assert.False(World.Result(await w.CallAsync("create_item", new { title = "bea", note = "" }, sub: "sub-bea", mode: "chat", tamper: Chat())).IsError);
        Assert.Equal(1, await w.ItemsAsync(w.Bea.Id));
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));

        // the history: how it came, the client, the chat; for a write that ran the mode chat and the id; never a value, never the statement
        var lines = await HistoryAsync(w.Db);
        Assert.Contains($"mia | via=hub client=Claude_Code cli=claude-code chat=chat_01-A tool=create_item result=ok mode=chat id={made:D}", lines);
        Assert.Contains("mia | via=hub client=Claude_Code cli=claude-code chat=chat_01-A tool=read_items result=ok mode=read", lines);
        Assert.Contains("mia | via=hub client=Claude_Code cli=claude-code chat=chat_01-A tool=delete_item result=approval_needed mode=chat", lines);
        var everything = await w.Db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit");
        foreach (var never in new[] { "plutonium", "secret", "sub-mia" }) Assert.DoesNotContain(never, everything);
        // a change of an AI is recorded as every write of the door is (TOOL-06)
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from ai_changes where user_id = $1 and tool = 'create_item'", w.Mia.Id));
    }

    [Fact]
    public async Task Chat_a_statement_of_the_mode_chat_is_checked_for_its_chat_its_app_and_its_end_before_anything_runs_and_the_end_is_at_most_a_day_after_iat()
    {
        await using var w = await World.CreateAsync();
        var args = new { title = "x", note = "" };
        var json = JsonSerializer.Serialize(args);
        var body = Rpc("tools/call", new { name = "create_item", arguments = args });
        // iat and exp come from the app's clock, which stands still (ManualTime): with the real clock a run that crosses a second made "the end is now" lie after the app's now
        var clock = w.Kit.Accounts.Clock;
        Action<Dictionary<string, object>> Pin(Action<Dictionary<string, object>> tamper) => c => { c["iat"] = clock.GetUtcNow().ToUnixTimeSeconds(); c["exp"] = (long)c["iat"] + 60; tamper(c); };

        (string Name, string Reason, Action<Dictionary<string, object>> Tamper)[] broken =
        [
            ("the chat is missing", "chat_invalid", Chat(chat: null)),
            ("the chat is empty", "chat_invalid", Chat(chat: "")),
            ("the chat is 65 characters", "chat_invalid", Chat(chat: new string('a', 65))),
            ("the chat has a space", "chat_invalid", Chat(chat: "chat 1")),
            ("the chat has a dot", "chat_invalid", Chat(chat: "chat.1")),
            ("the chat has a slash", "chat_invalid", Chat(chat: "../chat")),
            ("the chat has a line break", "chat_invalid", Chat(chat: "chat\n1")),
            ("the chat has a letter outside ASCII", "chat_invalid", Chat(chat: "chät")),
            ("the chat is a number", "chat_invalid", Chat(more: c => c["chat"] = 7)),
            ("the chat is null", "chat_invalid", Chat(more: c => c["chat"] = null!)),
            ("the statement also carries a fingerprint (fp)", "chat_invalid", Chat(more: c => c["fp"] = "x")),
            ("the statement also carries stp", "chat_invalid", Chat(more: c => c["stp"] = true)),
            ("the app is missing", "chat_app", Chat(app: null)),
            ("the app is another app", "chat_app", Chat(app: "notes")),
            ("the app is in other case", "chat_app", Chat(app: "StartApp")),
            ("the app is a list", "chat_app", Chat(more: c => c["app"] = new[] { "startapp" })),
            ("the end is missing", "chat_end", Chat(endsAfter: null)),
            ("the end is now", "chat_end", Chat(endsAfter: 0)),
            ("the end is past", "chat_end", Chat(endsAfter: -10)),
            ("the end is a day and a second after iat", "chat_end", Chat(endsAfter: 86401)),
            ("the end is a year after iat", "chat_end", Chat(endsAfter: 31_536_000)),
            ("the end is a text", "chat_end", Chat(endsAfter: null, more: c => c["cex"] = "9999999999")),
            ("the end is a fraction", "chat_end", Chat(endsAfter: null, more: c => c["cex"] = 1.5)),
            ("the end is far beyond any date", "chat_end", Chat(endsAfter: null, more: c => c["cex"] = long.MaxValue)),
        ];
        foreach (var (name, reason, tamper) in broken)
        {
            var reply = await w.SendAsync(body, w.Hub.Statement("sub-mia", "create_item", json, "chat", tamper: Pin(tamper)));
            Assert.True(HttpStatusCode.Unauthorized == reply.Status, $"{name}: {reply.Status}");
            Assert.Equal("invalid_statement", reply.ErrorCode);
            Assert.True(reason == Reason(reply), $"{name}: the word was '{Reason(reply)}'");
        }
        Assert.Equal(0, await w.ItemsAsync(w.Mia.Id));
        Assert.Empty(await HistoryAsync(w.Db));                      // refused before the person is known: no line, as for every refused statement
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from used_statements"));

        // the limit itself is inside: a day after iat to the second, and a short chat; the same statement with a good end runs
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "chat", tamper: Pin(Chat(endsAfter: 86400)))).IsError);
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "chat", tamper: Pin(Chat(endsAfter: 5, chat: new string('Z', 64))))).IsError);
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "chat", tamper: Pin(Chat(chat: "a-B_9", more: c => c["stp"] = false)))).IsError);          // stp false says nothing
        Assert.Equal(3, await w.ItemsAsync(w.Mia.Id));

        // the claims of a chat mean nothing in another mode: a statement that is read, approved or freed is judged as before, whatever else it carries
        Assert.False(World.Result(await w.CallAsync("read_items", new { }, mode: "read", tamper: Chat(chat: "no good", app: "notes", endsAfter: -5))).IsError);
        // and the mode chat is not approved: the same call as approved with the claims of a chat is judged as approved
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "approved", tamper: Chat(chat: "no good", app: "notes", endsAfter: -5))).IsError);
    }

    [Fact]
    public async Task Chat_a_statement_of_the_mode_chat_is_used_once_also_after_a_restart_and_a_key_that_is_no_chat_statement_never_gets_the_mode()
    {
        await using var w = await World.CreateAsync();
        var args = new { title = "Buy tea", note = "" };
        var json = JsonSerializer.Serialize(args);
        var statement = w.Hub.Statement("sub-mia", "create_item", json, "chat", tamper: Chat());
        var body = Rpc("tools/call", new { name = "create_item", arguments = args });

        Assert.False(World.Result(await w.SendAsync(body, statement)).IsError);
        Assert.Equal("replay", Reason(await w.SendAsync(body, statement)));
        w.Kit.App.Services.GetRequiredService<StatementReplays>().Forget();                                // a restart: the memory is empty, the database keeps the use of a write
        Assert.Equal("replay", Reason(await w.SendAsync(body, statement)));
        Assert.Equal(1, await w.ItemsAsync(w.Mia.Id));
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from used_statements where expires_at > now()"));
        // one statement is one call: the next call of the same chat needs a statement of its own
        Assert.False(World.Result(await w.CallAsync("create_item", args, mode: "chat", tamper: Chat())).IsError);
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));

        // a statement is for exactly this call also in the mode chat: other values, or another tool, are refused with the same words as for any mode
        var other = await w.SendAsync(Rpc("tools/call", new { name = "create_item", arguments = new { title = "Buy plutonium", note = "" } }), w.Hub.Statement("sub-mia", "create_item", json, "chat", tamper: Chat()));
        Assert.Equal("args", Reason(other));
        var another = await w.SendAsync(body, w.Hub.Statement("sub-mia", "read_items", "{}", "chat", tamper: Chat()));
        Assert.Equal("tool", Reason(another));
        Assert.Equal(2, await w.ItemsAsync(w.Mia.Id));
        // the word chat is the statement's own: a statement that says freed, with the claims of a chat, is judged as freed (the person's list is empty, so it asks)
        Assert.Equal("approval_needed", Parse(World.Result(await w.CallAsync("create_item", args, mode: "freed", tamper: Chat())).Text)["error"]!.GetValue<string>());
    }

    // ---- the history ----

    [Fact]
    public async Task The_history_of_a_call_through_a_statement_has_the_client_and_the_mode_and_never_a_value_or_the_statement()
    {
        await using var w = await World.CreateAsync();
        var statement = w.Hub.Statement("sub-mia", "create_item", JsonSerializer.Serialize(new { title = "Hidden title", note = "Hidden note" }), "approved");
        var reply = await w.SendAsync(Rpc("tools/call", new { name = "create_item", arguments = new { title = "Hidden title", note = "Hidden note" } }), statement);
        Assert.False(World.Result(reply).IsError);
        Assert.Equal("unknown_tool", (await w.CallAsync("no_such_tool", new { })).ErrorCode);
        var rows = await w.Db.Data.QueryAsync("select user_name, event, detail, ip from account_audit order by id", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3)), TestContext.Current.CancellationToken);
        var everything = string.Join(" ", rows.Select(r => r.Item3));
        foreach (var never in new[] { "Hidden", statement, statement.Split('.')[1], w.Key, w.Hub.Url, "sub-mia" }) Assert.DoesNotContain(never, everything);
        var lines = await HistoryAsync(w.Db);
        Assert.Equal(2, lines.Length);
        Assert.Contains("via=hub client=Claude_Code cli=claude-code tool=create_item result=ok mode=approved id=", lines[0]);
        Assert.Equal("mia | via=hub client=Claude_Code cli=claude-code tool=unknown result=unknown_tool mode=read", lines[1]);
        // the key and the statement of a request are in no log either
        Assert.DoesNotContain(w.Key, string.Join('\n', w.Kit.Logs.Lines));
        Assert.DoesNotContain(statement, string.Join('\n', w.Kit.Logs.Lines));
    }
}
