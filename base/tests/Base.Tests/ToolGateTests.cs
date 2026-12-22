using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Base.Tests.ToolDoorTests;

namespace Base.Tests;

/// <summary>
/// The write rules of the tool door (1.3, TOOL-03): the gate's table (pure, with a fake caller of the hub), the checks of the names of an undo and a preview at start, the list of freed tools of a person, the mode "do it, tell me, let me undo" with its undo from the page
/// "what my AI did", and that a critical tool never runs. Through the start app, with a throwaway database and throwaway values.
/// </summary>
public sealed class ToolGateTests
{
    // ---- the table of the gate, without a database ----

    private static Caller Who(Via via = Via.Token, bool approved = false, bool readOnly = false) =>
        new(Guid.NewGuid(), "member", "mia", "system", "auto", null, Guid.NewGuid(), "", false, Via: via, Client: "c", Approved: approved, ReadOnly: readOnly);

    private static ToolEntry Entry(Op op, Danger danger, string? undo = null) => new("a_tool", false, op, danger, "a.write", typeof(object), "{}", null!, undo);

    private const string Right = "fingerprint-of-the-approved-values", Wrong = "fingerprint-of-other-values";

    [Fact]
    public void The_gate_decides_every_cell_of_its_table()
    {
        var hub = Who(Via.Hub, approved: true);
        var token = Who();
        var routine = Entry(Op.Write, Danger.Routine);
        var routineUndo = Entry(Op.Write, Danger.Routine, "undo_a_tool");
        var dangerous = Entry(Op.Write, Danger.Dangerous);
        var critical = Entry(Op.Write, Danger.Critical);
        var read = Entry(Op.Read, Danger.None);

        // a read runs whatever the mode; a read-only token reads
        foreach (var mode in Enum.GetValues<ToolMode>()) Assert.True(ToolGate.Decide(Who(readOnly: true), read, mode, null, null, null).Run);

        // approved: the hub's caller, approved, with the right fingerprint: a routine and a dangerous tool run; the other fingerprint or none is refused as another set of values
        foreach (var tool in new[] { routine, routineUndo, dangerous })
        {
            var ok = ToolGate.Decide(hub, tool, ToolMode.Approved, Right, Right, null);
            Assert.True(ok.Run);
            Assert.Equal("approved", ok.Mode);
            Assert.Equal(ToolGate.ApprovalMismatch, ToolGate.Decide(hub, tool, ToolMode.Approved, Right, Wrong, null).Code);
            Assert.Equal(ToolGate.ApprovalMismatch, ToolGate.Decide(hub, tool, ToolMode.Approved, null, Right, null).Code);
            Assert.Equal(ToolGate.ApprovalMismatch, ToolGate.Decide(hub, tool, ToolMode.Approved, Right, null, null).Code);
        }
        // no second factor (decision 610): an approved dangerous tool runs on the person's press like a routine one, with the right fingerprint only
        Assert.True(ToolGate.Decide(hub, dangerous, ToolMode.Approved, Right, Right, null).Run);
        Assert.Equal(ToolGate.ApprovalMismatch, ToolGate.Decide(hub, dangerous, ToolMode.Approved, Right, Wrong, null).Code);
        // a yes from a card in another app (decision 612): routine runs, dangerous asks with its preview
        Assert.True(ToolGate.Decide(hub, routine, ToolMode.Approved, Right, Right, null, card: true).Run);
        var fromCard = ToolGate.Decide(hub, dangerous, ToolMode.Approved, Right, Right, null, card: true);
        Assert.Equal(ToolGate.ApprovalNeeded, fromCard.Code);
        Assert.True(fromCard.WantsPreview);
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, dangerous, ToolMode.Approved, Right, Right, null).Code);        // a token is never approved
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(Who(Via.Hub), dangerous, ToolMode.Approved, Right, Right, null).Code);  // nor a hub caller that was not approved
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(hub, dangerous, ToolMode.Freed, null, null, FreedMode.Free).Code);       // a dangerous tool is never freed
        // approved is claimed by the hub's caller only, and only when the statement said approved: a token, a hub caller that was not approved, or a caller that came another way never gets it
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, routine, ToolMode.Approved, Right, Right, null).Code);
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(Who(Via.Hub), routine, ToolMode.Approved, Right, Right, null).Code);
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(Who(Via.Rule, approved: true), dangerous, ToolMode.Approved, Right, Right, null).Code);
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(Who(Via.Browser, approved: true), routine, ToolMode.Approved, Right, Right, null).Code);

        // freed: only the app's own list counts, only for a routine tool; do_and_tell needs the tool to name its undo
        Assert.Equal("freed", ToolGate.Decide(token, routine, ToolMode.Freed, null, null, FreedMode.Free).Mode);
        Assert.Equal("freed", ToolGate.Decide(hub, routine, ToolMode.Freed, null, null, FreedMode.Free).Mode);
        Assert.Equal("do_and_tell", ToolGate.Decide(token, routineUndo, ToolMode.Freed, null, null, FreedMode.DoAndTell).Mode);
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, routine, ToolMode.Freed, null, null, FreedMode.DoAndTell).Code);       // no undo, no do_and_tell
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, routine, ToolMode.Freed, null, null, null).Code);                    // not freed: it asks
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, dangerous, ToolMode.Freed, null, null, FreedMode.Free).Code);          // a dangerous tool is never freed, even when a row says so
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(token, dangerous, ToolMode.Freed, null, null, FreedMode.DoAndTell).Code);
        // a statement that only read cannot write
        Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(hub, routine, ToolMode.Read, null, null, FreedMode.Free).Code);

        // a read-only token never writes: not approved, not freed
        var viewer = Who(readOnly: true);
        Assert.Equal(ToolGate.ReadOnly, ToolGate.Decide(viewer, routine, ToolMode.Freed, null, null, FreedMode.Free).Code);
        Assert.Equal(ToolGate.ReadOnly, ToolGate.Decide(Who(Via.Hub, approved: true, readOnly: true), routine, ToolMode.Approved, Right, Right, null).Code);

        // a critical tool never runs, whatever the mode and the approval
        foreach (var mode in Enum.GetValues<ToolMode>())
            Assert.Equal(ToolGate.CriticalTool, ToolGate.Decide(hub, critical, mode, Right, Right, FreedMode.Free).Code);

        // only a refusal for lack of approval is answered with a preview
        Assert.True(ToolGate.Decide(token, routine, ToolMode.Freed, null, null, null).WantsPreview);
        Assert.False(ToolGate.Decide(viewer, routine, ToolMode.Freed, null, null, null).WantsPreview);
    }

    [Fact]
    public void The_gate_decides_every_cell_of_the_table_for_the_mode_chat()
    {
        // mode chat (decision 394): "yes for this chat" holds for the routine tools of one app, for the hub's caller only; dangerous always asks, critical never runs
        var hub = Who(Via.Hub);                                                // a statement of the mode chat is no approval of a call: the caller is not marked approved
        var routine = Entry(Op.Write, Danger.Routine);
        var routineUndo = Entry(Op.Write, Danger.Routine, "undo_a_tool");
        var dangerous = Entry(Op.Write, Danger.Dangerous);
        var critical = Entry(Op.Write, Danger.Critical);
        var read = Entry(Op.Read, Danger.None);

        Assert.True(ToolGate.Decide(hub, read, ToolMode.Chat, null, null, null).Run);
        foreach (var tool in new[] { routine, routineUndo })
        {
            var ok = ToolGate.Decide(hub, tool, ToolMode.Chat, null, null, null);
            Assert.True(ok.Run);
            Assert.Equal("chat", ok.Mode);
            Assert.True(ToolGate.Decide(hub, tool, ToolMode.Chat, null, null, FreedMode.Free).Run);        // the person's list changes nothing: the chat's yes is not the list's
        }
        // dangerous always asks, also with a list that says free; and the refusal carries the preview like every other
        var asked = ToolGate.Decide(hub, dangerous, ToolMode.Chat, null, null, FreedMode.Free);
        Assert.False(asked.Run);
        Assert.Equal(ToolGate.ApprovalNeeded, asked.Code);
        Assert.True(asked.WantsPreview);
        // critical never runs, in this mode too
        Assert.Equal(ToolGate.CriticalTool, ToolGate.Decide(hub, critical, ToolMode.Chat, null, null, FreedMode.Free).Code);
        // a chat's yes is for the hub's caller only: a token or a caller that came another way never gets it by claiming it
        foreach (var other in new[] { Who(), Who(Via.Rule), Who(Via.Browser) })
            Assert.Equal(ToolGate.ApprovalNeeded, ToolGate.Decide(other, routine, ToolMode.Chat, null, null, null).Code);
        // a read-only caller never writes
        Assert.Equal(ToolGate.ReadOnly, ToolGate.Decide(Who(Via.Hub, readOnly: true), routine, ToolMode.Chat, null, null, null).Code);
    }

    [Fact]
    public void The_fingerprint_of_the_arguments_really_given_is_the_one_the_gate_compares()
    {
        // what the person approved, in the order and the spacing the hub wrote it, and what a model sends: the same values are the same fingerprint, another value is not
        var approved = ToolArgs.Fingerprint("""{ "title": "Buy milk", "note": "", "done": false }""");
        var hub = Who(Via.Hub, approved: true);
        var tool = Entry(Op.Write, Danger.Routine);
        Assert.True(ToolGate.Decide(hub, tool, ToolMode.Approved, approved, ToolArgs.Fingerprint("""{"done":false,"note":"","title":"Buy milk"}"""), null).Run);
        Assert.Equal(ToolGate.ApprovalMismatch, ToolGate.Decide(hub, tool, ToolMode.Approved, approved, ToolArgs.Fingerprint("""{"done":false,"note":"","title":"Buy milk and cheese"}"""), null).Code);
    }

    // ---- the checks of the names of an undo and a preview at start ----

    private abstract class Fake<TIn, TOut>(ServiceInfo info) : Service<TIn, TOut>
    {
        public override ServiceInfo Info => info;
        protected override ValueTask<Result<TOut>> Run(Call<TIn> c) => ValueTask.FromResult<Result<TOut>>(Error.NotFound());
    }

    private sealed record Change(Guid Id, bool Done);

    [Tool] private sealed class UndoOne() : Fake<Guid, None>(new(Op.Write, "a.write"));
    [NoTool("x")] private sealed class UndoNoTool() : Fake<Guid, None>(new(Op.Write, "a.write"));
    [Tool] private sealed class UndoRead() : Fake<Guid, None>(new(Op.Read, "a.write"));
    [Tool] private sealed class UndoText() : Fake<string, None>(new(Op.Write, "a.write"));
    [Tool] private sealed class WithUndo() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoOne) });
    [Tool] private sealed class MakesAnId() : Fake<string, Guid>(new(Op.Write, "a.write") { Undo = typeof(UndoOne) });
    [Tool] private sealed class GivesNoId() : Fake<string, None>(new(Op.Write, "a.write") { Undo = typeof(UndoOne) });
    [Tool] private sealed class UndoMissing() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoNotThere) });
    [Tool] private sealed class UndoNotATool() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoNoTool) });
    [Tool] private sealed class UndoIsARead() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoRead) });
    [Tool] private sealed class UndoTakesText() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoText) });
    [Tool] private sealed class DangerousWithUndo() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoOne), Danger = Danger.Dangerous });
    [NoTool("x")] private sealed class NotAToolWithUndo() : Fake<Change, None>(new(Op.Write, "a.write") { Undo = typeof(UndoOne) });
    private sealed class UndoNotThere() : Fake<Guid, None>(new(Op.Write, "a.write"));

    [NoTool("x")] private sealed class SeeChange() : Fake<Change, string>(new(Op.Read, "a.read"));
    [NoTool("x")] private sealed class SeeOther() : Fake<Guid, string>(new(Op.Read, "a.read"));
    [NoTool("x")] private sealed class ChangeInTheWrong() : Fake<Change, string>(new(Op.Write, "a.write"));
    [Tool] private sealed class WithPreview() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(SeeChange) });
    [Tool] private sealed class PreviewOtherInput() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(SeeOther) });
    [Tool] private sealed class PreviewWrites() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(ChangeInTheWrong) });
    [Tool] private sealed class PreviewMissing() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(UndoNotThere) });
    [NoTool("x")] private sealed class SecretSee() : Fake<Change, string>(new(Op.Read, "a.read") { Secret = true });
    [NoTool("x")] private sealed class PublicSee() : Fake<Change, string>(ServiceInfo.Public(Op.Read));
    [NoTool("x")] private sealed class AdminSee() : Fake<Change, string>(new(Op.Read, "a.read", Area.Admin));
    [Tool] private sealed class PreviewSecret() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(SecretSee) });
    [Tool] private sealed class PreviewPublic() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(PublicSee) });
    [Tool] private sealed class PreviewAdmin() : Fake<Change, None>(new(Op.Write, "a.write") { Preview = typeof(AdminSee) });
    [Tool] private sealed class PreviewOfTheAccounts() : Fake<None, None>(new(Op.Write, "a.write") { Preview = typeof(ListAccessTokens) });
    [Tool] private sealed class CriticalTool() : Fake<Change, None>(new(Op.Write, "a.write") { Danger = Danger.Critical });
    [Tool] private sealed class ReadWithUndo() : Fake<Change, string>(new(Op.Read, "a.read") { Undo = typeof(UndoOne) });

    private static void Verify(params IService[] s)
    {
        var c = new ServiceCollection();
        foreach (var x in s) c.AddSingleton(x);
        c.BuildServiceProvider().VerifyServices();
    }

    [Fact]
    public void The_start_checks_that_an_undo_and_a_preview_exist_and_fit_their_contract()
    {
        // fine: an undo that is a tool, changes something and takes one Guid, named by a routine tool that gives an id (as its answer or as its input); a preview that is a read with the same input
        Verify(new WithUndo(), new UndoOne(), new MakesAnId(), new WithPreview(), new SeeChange());
        // an undo that is no service of the app, no tool, a read or takes something else than one Guid
        Assert.Contains("no service", Assert.Throws<InvalidOperationException>(() => Verify(new UndoMissing(), new UndoOne())).Message);
        Assert.Contains("not a [Tool]", Assert.Throws<InvalidOperationException>(() => Verify(new UndoNotATool(), new UndoNoTool())).Message);
        Assert.Contains("is a read", Assert.Throws<InvalidOperationException>(() => Verify(new UndoIsARead(), new UndoRead())).Message);
        Assert.Contains("one Guid", Assert.Throws<InvalidOperationException>(() => Verify(new UndoTakesText(), new UndoText())).Message);
        // a tool that gives no id for the history to name cannot name an undo; only a routine tool (a dangerous one is never done without approval) and only a tool
        Assert.Contains("gives no id", Assert.Throws<InvalidOperationException>(() => Verify(new GivesNoId(), new UndoOne())).Message);
        Assert.Contains("routine", Assert.Throws<InvalidOperationException>(() => Verify(new DangerousWithUndo(), new UndoOne())).Message);
        Assert.Contains("not a [Tool]", Assert.Throws<InvalidOperationException>(() => Verify(new NotAToolWithUndo(), new UndoOne())).Message);
        Assert.Contains("is a read", Assert.Throws<InvalidOperationException>(() => Verify(new ReadWithUndo(), new UndoOne())).Message);
        // a preview that is no service of the app, changes something or takes another input
        Assert.Contains("no service", Assert.Throws<InvalidOperationException>(() => Verify(new PreviewMissing())).Message);
        Assert.Contains("must be a read", Assert.Throws<InvalidOperationException>(() => Verify(new PreviewWrites(), new ChangeInTheWrong())).Message);
        Assert.Contains("same input", Assert.Throws<InvalidOperationException>(() => Verify(new PreviewOtherInput(), new SeeOther())).Message);
        // a critical service marked [Tool] stops the start: it can never run through the door, so it is no tool
        Assert.Contains("critical", Assert.Throws<InvalidOperationException>(() => Verify(new CriticalTool())).Message);
    }

    [Fact]
    public void L2_a_preview_is_held_to_the_never_list_of_a_tool_and_a_secret_public_or_accounts_read_stops_the_start()
    {
        foreach (var bad in new IService[][] { [new PreviewSecret(), new SecretSee()], [new PreviewPublic(), new PublicSee()], [new PreviewOfTheAccounts(), new ListAccessTokens()] })
        {
            var message = Assert.Throws<InvalidOperationException>(() => Verify(bad)).Message;
            Assert.Contains("may never be shown to a model", message);
            Assert.Contains("TOOL-04", message);
        }
        Assert.Contains("secret", Assert.Throws<InvalidOperationException>(() => Verify(new PreviewSecret(), new SecretSee())).Message);
        Assert.Contains("accounts", Assert.Throws<InvalidOperationException>(() => Verify(new PreviewOfTheAccounts(), new ListAccessTokens())).Message);
        // an ordinary read of the app, also one of the area Admin, is a fine preview
        Verify(new PreviewAdmin(), new AdminSee());
        Verify(new WithPreview(), new SeeChange());
    }

    [Fact]
    public void A_critical_tool_is_never_listed_even_when_the_catalogue_is_made_without_the_start_checks()
    {
        // the catalogue lists only what a role may use AND what can run; a critical entry (which the start would have refused) is not in a page of the list
        var catalog = ToolCatalog.Build([new CriticalTool(), new UndoOne()], _ => new StringReader("critical_tool = Does a critical thing.\nundo_one = Undoes.\n"));
        var permissions = new Permissions(new Dictionary<string, string[]> { ["member"] = ["a.write"] });
        var caller = Who();
        var page = catalog.Page(permissions, caller, all: true, null, 50, out _);
        Assert.Equal(["undo_one"], page.Select(t => t.Name));
        Assert.DoesNotContain(catalog.Listed(permissions, "member"), t => t.Name == "critical_tool");
        Assert.Equal(ToolGate.CriticalTool, ToolGate.Decide(caller, catalog.ByName["critical_tool"], ToolMode.Freed, null, null, FreedMode.Free).Code);
    }

    // ---- through the door ----

    private static async Task<(StartAppKit Kit, TestPerson Admin, TestPerson Mia, Guid Item, string Token)> WorldAsync(TestDb db)
    {
        var (kit, admin) = await StartAsync(db);
        var mia = await kit.AddPersonAsync("mia", "member");
        await kit.SeedItemsAsync(mia.Id, 2);
        var item = await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 order by title limit 1", mia.Id);
        var (token, _) = await TokenAsync(db, mia.Id, "the laptop");
        return (kit, admin, mia, item, token);
    }

    private static Task FreeAsync(TestDb db, Guid person, string tool, string mode) =>
        db.ExecAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, $3, now()) on conflict (user_id, tool) do update set mode = excluded.mode", person, tool, mode);

    [Fact]
    public async Task A_write_that_asks_first_carries_the_preview_of_the_tool_and_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;

        var (reply, error, texts) = await CallAsync(kit, token, "delete_item", new { id = item });
        Assert.True(error);
        var answer = Parse(texts[0]);
        Assert.Equal("approval_needed", answer["error"]!.GetValue<string>());
        Assert.Contains("nothing was done", answer["message"]!.GetValue<string>());
        // the refusal says which entry it would be (the preview of the tool), so whoever approves sees it
        Assert.Equal("delete this entry (a copy is kept so it can be restored)", answer["preview"]!["action"]!.GetValue<string>());
        Assert.Equal(await db.ScalarAsync<string>("select title from sk_items where id = $1", item), answer["preview"]!["title"]!.GetValue<string>());
        Assert.Contains("wtrips=0", reply.Counts);
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", mia.Id));
        // a tool that names no preview is refused without one
        Assert.False(Parse((await CallAsync(kit, token, "create_item", new { title = "x", note = "" })).Texts[0]).AsObject().ContainsKey("preview"));
        // a preview of an entry of somebody else is not shown: the preview is a read of the person's own rows
        var other = await kit.AddPersonAsync("otto", "member");
        await kit.SeedItemsAsync(other.Id, 1);
        var foreign = await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", other.Id);
        await db.ExecAsync("update sk_items set title = 'Otto private plan' where id = $1", foreign);
        var no = Parse((await CallAsync(kit, token, "delete_item", new { id = foreign })).Texts[0]);
        Assert.Equal("approval_needed", no["error"]!.GetValue<string>());
        Assert.False(no.AsObject().ContainsKey("preview"));
        Assert.DoesNotContain("Otto private plan", no.ToJsonString());
    }

    [Fact]
    public async Task A_freed_routine_tool_writes_and_the_line_says_how_and_which_id_and_never_a_value()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "create_item", "free");
        await FreeAsync(db, mia.Id, "update_item", "free");

        var (_, error, texts) = await CallAsync(kit, token, "create_item", new { title = "Buy plutonium", note = "secret note" });
        Assert.False(error);
        var made = Guid.Parse(Parse(texts[0]).GetValue<string>());
        Assert.Equal("Buy plutonium", await db.ScalarAsync<string>("select title from sk_items where id = $1", made));
        Assert.False((await CallAsync(kit, token, "update_item", new { id = item, title = "changed", note = "", done = true })).IsError);
        Assert.Equal("changed", await db.ScalarAsync<string>("select title from sk_items where id = $1", item));

        // the line names the person, how it came to run and the id of what was made or changed: never the title or the note
        var lines = await HistoryAsync(db);
        Assert.Contains($"mia | via=token client=the_laptop tool=create_item result=ok mode=freed id={made:D}", lines);
        Assert.Contains($"mia | via=token client=the_laptop tool=update_item result=ok mode=freed id={item:D}", lines);
        Assert.DoesNotContain("plutonium", string.Concat(lines) + await db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));
        Assert.DoesNotContain("secret", await db.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit"));
        // a tool that is not freed still asks, and what is freed is freed for the person who freed it only
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, token, "set_item_done", new { id = item, done = true })).Texts[0])["error"]!.GetValue<string>());
        var otto = await kit.AddPersonAsync("otto", "member");
        var (ottoToken, _) = await TokenAsync(db, otto.Id, "otto laptop");
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, ottoToken, "create_item", new { title = "x", note = "" })).Texts[0])["error"]!.GetValue<string>());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", otto.Id));
    }

    [Fact]
    public async Task A_read_only_token_never_writes_even_for_a_freed_tool()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, _) = await WorldAsync(db);
        await using var _ = kit;
        var (viewer, _) = await TokenAsync(db, mia.Id, "the viewer", readOnly: true);
        foreach (var tool in new[] { "create_item", "update_item", "set_item_done" }) await FreeAsync(db, mia.Id, tool, tool == "set_item_done" ? "do_and_tell" : "free");
        foreach (var (tool, args) in new (string, object)[] { ("create_item", new { title = "x", note = "" }), ("set_item_done", new { id = item, done = true }), ("delete_item", new { id = item }) })
            Assert.Equal("read_only", Parse((await CallAsync(kit, viewer, tool, args)).Texts[0])["error"]!.GetValue<string>());
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", mia.Id));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.DoesNotContain("mode=", string.Concat(await HistoryAsync(db)));
    }

    [Fact]
    public async Task A_dangerous_tool_cannot_be_freed_and_does_not_run_even_when_a_row_says_so()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;

        // through the page: the dangerous tool has no choice (404), and the service refuses it when called straight
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/settings/ai-tools/delete_item", mia)).Response.StatusCode);
        var posted = await kit.SendFormAsync("/settings/ai-tools/delete_item", mia, ("mode", "free"));
        Assert.Equal(HttpStatusCode.NotFound, posted.Response.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from freed_tools"));
        var free = kit.App.Services.GetRequiredService<FreeTool>();
        Assert.Equal("tool.not_freeable", (await RunAsync(kit, mia, free, new FreeToolInput("delete_item", "free"))).Error!.Code);
        Assert.Equal("tool.unknown", (await RunAsync(kit, mia, free, new FreeToolInput("read_items", "free"))).Error!.Code);              // a read has nothing to free
        Assert.Equal("tool.unknown", (await RunAsync(kit, mia, free, new FreeToolInput("no_such_tool", "free"))).Error!.Code);
        Assert.Equal("tool.unknown", (await RunAsync(kit, mia, free, new FreeToolInput("undo_item_done", "free"))).Error!.Code);          // the undo of another tool runs only after the person asked
        Assert.Equal("tool.no_undo", (await RunAsync(kit, mia, free, new FreeToolInput("create_item", "do_and_tell"))).Error!.Code);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from freed_tools"));

        // and a row that says so (an old row, a hand-made row) does not make it run
        await FreeAsync(db, mia.Id, "delete_item", "free");
        var (_, error, texts) = await CallAsync(kit, token, "delete_item", new { id = item });
        Assert.True(error);
        Assert.Equal("approval_needed", Parse(texts[0])["error"]!.GetValue<string>());
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", mia.Id));
        // the page shows it as always asking
        Assert.Contains("Always asks", StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools", mia)).Html));
    }

    /// <summary>Runs a service as a person the way a page does (through the request scope of a visit), for the services no page runs on its own.</summary>
    private static async Task<Result<TOut>> RunAsync<TIn, TOut>(StartAppKit kit, TestPerson who, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var found = await request.ResolveCallerAsync(who.Token, TestContext.Current.CancellationToken);
        Assert.NotNull(found);
        if (service.Info.StepUp is { } purpose) request.ConfirmByButton(purpose);          // a critical step runs as after the press of its button (AUTH-15)
        return await request.Run(service, input, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Freeing_a_tool_asks_Really_on_the_same_page_a_press_serves_one_step_and_going_back_to_asking_does_not()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;

        // the page of the tool: every tool of the role, its state; nothing freed yet
        var list = StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools", mia)).Html);
        Assert.Contains("Add an entry", list);
        Assert.Contains("Tick an entry", list);
        Assert.Contains("Delete an entry", list);
        Assert.DoesNotContain("Undo", list);                                          // the undo of a tool is not a choice of its own
        var question = await kit.VisitAsync("/settings/ai-tools/create_item", mia);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.DoesNotContain("Do and tell", StartAppKit.Plain(question.Html));      // create_item names no undo
        Assert.Contains("Do and tell", StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools/set_item_done", mia)).Html));

        // without the press: the same page asks "Really?" (no detour), nothing is freed, and the AI still asks
        var refused = await kit.SendFormAsync("/settings/ai-tools/create_item", mia, ("mode", "free"));
        Assert.True(StartAppKit.IsReally(refused.Response, refused.Html));
        Assert.Null(refused.Response.Headers.Location);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from freed_tools"));
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, token, "create_item", new { title = "x", note = "" })).Texts[0])["error"]!.GetValue<string>());

        // the form of the page names the purpose: its button is the confirmation, one press frees (decision 465)
        Assert.Contains("name=\"_confirms\" value=\"tool.free\"", (await kit.VisitAsync("/settings/ai-tools/create_item", mia)).Html);

        var pressed = await kit.SendFormAsync("/settings/ai-tools/set_item_done", mia, ("mode", "do_and_tell"), ("_confirms", "tool.free"));
        Assert.Equal("/settings/ai-tools", StartAppKit.Location(pressed.Response));                  // one press, no detour
        Assert.Equal("do_and_tell", await db.ScalarAsync<string>("select mode from freed_tools where user_id = $1 and tool = 'set_item_done'", mia.Id));
        await db.ExecAsync("delete from freed_tools where tool = 'set_item_done'");
        await db.ExecAsync("delete from account_audit where detail like 'set_item_done%'");       // the history of this test is read below

        // the press of "Really?" runs the step at once: freed, the press is used up, and the next freeing asks again
        var done = await kit.PressReallyAsync(mia, refused.Html);
        Assert.Equal("/settings/ai-tools", StartAppKit.Location(done.Response));
        Assert.Equal("free", await db.ScalarAsync<string>("select mode from freed_tools where user_id = $1 and tool = 'create_item'", mia.Id));
        var again = await kit.SendFormAsync("/settings/ai-tools/set_item_done", mia, ("mode", "do_and_tell"));
        Assert.True(StartAppKit.IsReally(again.Response, again.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from freed_tools"));
        Assert.False((await CallAsync(kit, token, "create_item", new { title = "now it runs", note = "" })).IsError);
        Assert.Contains("Free", StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools", mia)).Html));

        // taking it back needs no press: nothing to confirm to make an AI ask again
        var back = await kit.SendFormAsync("/settings/ai-tools/create_item", mia, ("mode", "ask"));
        Assert.Equal("/settings/ai-tools", StartAppKit.Location(back.Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from freed_tools"));
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, token, "create_item", new { title = "x", note = "" })).Texts[0])["error"]!.GetValue<string>());

        // a mode that does not exist is no mode; the history says what was freed and taken back, with no value
        var wrong = await kit.SendFormAsync("/settings/ai-tools/create_item", mia, ("mode", "anything"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Response.StatusCode);
        var events = await db.Data.QueryAsync("select event, detail from account_audit where event like 'tool.%' and event not in ('tool.call', 'tool.call.refused') order by id", r => $"{r.GetString(0)}: {r.GetString(1)}", TestContext.Current.CancellationToken);
        Assert.Equal(["tool.free: create_item (free)", "tool.unfree: create_item"], events);
        var shown = StartAppKit.Plain((await kit.VisitAsync($"/people/{mia.Id}/history", admin)).Html);
        Assert.Contains("A tool freed for the AI", shown);
        Assert.Contains("A tool set back to asking first", shown);
    }

    [Fact]
    public async Task Do_and_tell_runs_records_an_entry_and_the_undo_from_the_activity_page_puts_it_back_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));

        // it runs without asking and the line says that an AI did it, and which entry
        var (_, error, texts) = await CallAsync(kit, token, "set_item_done", new { id = item, done = true });
        Assert.False(error);
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.Equal($"mia | via=token client=the_laptop tool=set_item_done result=ok mode=do_and_tell id={item:D}", (await HistoryAsync(db)).Single());
        // doing the same again changes nothing and says so: it is an error, never "ok", so there is nothing to undo that was not done
        var same = await CallAsync(kit, token, "set_item_done", new { id = item, done = true });
        Assert.True(same.IsError);
        Assert.Equal("item.unchanged", Parse(same.Texts[0])["error"]!.GetValue<string>());
        Assert.DoesNotContain(await HistoryAsync(db), l => l.Contains("result=item.unchanged") && l.Contains("mode="));

        // the page shows the call with an Undo button; the button runs the undo as the person, with their own session
        var page = await kit.VisitAsync("/settings/ai-activity", mia);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        var text = StartAppKit.Plain(page.Html);
        Assert.Contains("Tick an entry", text);
        Assert.Contains("the_laptop", text);
        Assert.Contains("Done without asking", text);
        Assert.Contains(">Undo<", page.Html);
        var line = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%result=ok%mode=do_and_tell%'");
        var undone = await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()));
        Assert.Equal("/settings/ai-activity", StartAppKit.Location(undone.Response));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        var after = await kit.VisitAsync("/settings/ai-activity", mia);
        Assert.DoesNotContain(">Undo<", after.Html);
        Assert.Contains("Undone", StartAppKit.Plain(after.Html));
        // a second press, or two at once, does nothing: the line is marked before the undo runs
        var twice = await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()));
        Assert.Equal(HttpStatusCode.NotFound, twice.Response.StatusCode);
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.undo'"));

        // a call that was only freed has no undo; one that was refused has none either
        await FreeAsync(db, mia.Id, "create_item", "free");
        await CallAsync(kit, token, "create_item", new { title = "a", note = "" });
        await CallAsync(kit, token, "delete_item", new { id = item });
        var plain = await kit.VisitAsync("/settings/ai-activity", mia);
        Assert.DoesNotContain(">Undo<", plain.Html);
        var freedLine = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%tool=create_item%'");
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", freedLine.ToString()))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", "not a number"))).Response.StatusCode);

        // an undo that fails takes its mark back, so the person may press again (the entry was deleted meanwhile: the undo finds nothing)
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        var other = await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 and id <> $2 order by title limit 1", mia.Id, item);
        await CallAsync(kit, token, "set_item_done", new { id = other, done = true });
        var failing = await db.ScalarAsync<long>("select max(id) from account_audit where event = 'tool.call' and detail like '%mode=do_and_tell%'");
        await db.ExecAsync("delete from sk_items where id = $1", other);
        var failed = await kit.SendFormAsync("/settings/ai-activity", mia, ("line", failing.ToString()));
        Assert.Equal(HttpStatusCode.NotFound, failed.Response.StatusCode);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.undo'"));          // only the first undo stays marked
    }

    [Fact]
    public async Task An_undone_call_stays_undone_after_the_history_is_trimmed_and_cannot_run_a_second_time()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        Assert.False((await CallAsync(kit, token, "set_item_done", new { id = item, done = true })).IsError);
        var line = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%mode=do_and_tell%'");
        Assert.Equal("/settings/ai-activity", StartAppKit.Location((await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));

        // more history events than the history keeps: the general trim deletes the line that said "undone", the call line stays
        await db.ExecAsync("insert into account_audit (at, user_name, event) select now(), 'mia', 'login.ok' from generate_series(1, $1)", AuditStore.Keep + 50);
        await db.ExecAsync("delete from account_audit where event = 'tool.undo'");          // what the trim does once the history is over its limit

        // the person sees it undone still, no button, and a second press is refused and does not run the undo again
        var page = await kit.VisitAsync("/settings/ai-activity", mia);
        Assert.DoesNotContain(">Undo<", page.Html);
        Assert.Contains("Undone", StartAppKit.Plain(page.Html));
        await db.ExecAsync("update sk_items set done = true where id = $1", item);          // the person ticked it again by hand
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response.StatusCode);
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
    }

    [Fact]
    public async Task An_undo_that_fails_leaves_no_mark_and_the_call_can_still_be_undone()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        Assert.False((await CallAsync(kit, token, "set_item_done", new { id = item, done = true })).IsError);
        var line = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%mode=do_and_tell%'");

        // the write of the undo breaks (an exception): nothing stays marked, in the history or on the change
        await db.ExecAsync("alter table sk_items rename to sk_items_away");
        try { Assert.NotEqual(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response.StatusCode); }
        finally { await db.ExecAsync("alter table sk_items_away rename to sk_items"); }
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.undo'"));
        Assert.Contains(">Undo<", (await kit.VisitAsync("/settings/ai-activity", mia)).Html);

        // and the undo still works, once
        Assert.Equal("/settings/ai-activity", StartAppKit.Location((await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response.StatusCode);
    }

    [Fact]
    public async Task A_call_whose_changes_are_gone_offers_no_undo()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        Assert.False((await CallAsync(kit, token, "set_item_done", new { id = item, done = true })).IsError);
        var line = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%mode=do_and_tell%'");
        Assert.Contains(">Undo<", (await kit.VisitAsync("/settings/ai-activity", mia)).Html);

        // the changes of the call are trimmed or purged: the undo is not offered any more, and a post does nothing
        await db.ExecAsync("delete from ai_changes");
        Assert.DoesNotContain(">Undo<", (await kit.VisitAsync("/settings/ai-activity", mia)).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()))).Response.StatusCode);
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
    }

    [Fact]
    public async Task Person_B_cannot_free_see_or_undo_person_As_tools_and_calls()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        var bea = await kit.AddPersonAsync("bea", "member");
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        await FreeAsync(db, mia.Id, "create_item", "free");
        await CallAsync(kit, token, "set_item_done", new { id = item, done = true });
        var line = await db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%mode=do_and_tell%'");

        // her page shows every tool as asking first; his freeing is not hers
        Assert.DoesNotContain("Does it and tells me", StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools", bea)).Html));
        Assert.Contains("Does it and tells me", StartAppKit.Plain((await kit.VisitAsync("/settings/ai-tools", mia)).Html));
        var (beaToken, _) = await TokenAsync(db, bea.Id, "bea laptop");
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, beaToken, "create_item", new { title = "x", note = "" })).Texts[0])["error"]!.GetValue<string>());

        // she sees none of his calls and cannot undo one: the line is not found for her and nothing is marked or changed
        var activity = await kit.VisitAsync("/settings/ai-activity", bea);
        Assert.DoesNotContain("Tick an entry", StartAppKit.Plain(activity.Html));
        Assert.DoesNotContain(">Undo<", activity.Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/settings/ai-activity", bea, ("line", line.ToString()))).Response.StatusCode);
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.undo'"));
        // while it is still his to undo
        Assert.Contains(">Undo<", (await kit.VisitAsync("/settings/ai-activity", mia)).Html);
        // going back to asking touches only her own rows
        await kit.SendFormAsync("/settings/ai-tools/create_item", bea, ("mode", "ask"));
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from freed_tools where user_id = $1", mia.Id));
    }

    [Fact]
    public async Task The_pages_need_a_session_and_the_token_never_opens_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, _, token) = await WorldAsync(db);
        await using var _ = kit;
        foreach (var path in new[] { "/settings/ai-tools", "/settings/ai-tools/create_item", "/settings/ai-activity" })
        {
            var nobody = await kit.VisitAsync(path, null);
            Assert.Equal(HttpStatusCode.SeeOther, nobody.Response.StatusCode);
            var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode);      // a token is no session
            Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync(path, mia)).Response.StatusCode);
        }
        // the places are in the person's menu for every signed-in person
        var home = (await kit.VisitAsync("/settings", mia)).Html;
        Assert.Contains("/settings/ai-tools", home);
        // an AI cannot free a tool or undo a call itself: none of the services is a tool
        foreach (var t in new[] { typeof(ReadFreedTools), typeof(FreeTool), typeof(UnfreeTool), typeof(ReadToolActivity), typeof(ReadToolUndo) })
            Assert.DoesNotContain(kit.App.Services.GetRequiredService<ToolCatalog>().All, e => e.Service == t);
    }

    [Fact]
    public async Task The_freed_tools_of_a_deleted_person_go_with_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, _, _) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "create_item", "free");
        await db.ExecAsync("delete from users where id = $1", mia.Id);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from freed_tools"));
    }

    // ---- the review of the door (decision 352) ----

    private static string RawCall(string tool, string arguments) => "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}}";

    [Fact]
    public async Task M1_a_name_twice_in_one_object_in_any_case_or_a_name_the_tool_does_not_take_is_refused_in_every_mode_and_nothing_runs()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        var other = await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1 order by title desc limit 1", mia.Id);
        Assert.NotEqual(item, other);
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        await FreeAsync(db, mia.Id, "create_item", "free");

        // freed (do_and_tell): the same name twice, and two names that differ in case: both would bind the LAST value while the history said the first
        foreach (var arguments in new[] { $$"""{"id":"{{item}}","id":"{{other}}","done":true}""", $$"""{"id":"{{item}}","Id":"{{other}}","done":true}""", $$"""{"done":true,"ID":"{{other}}","id":"{{item}}"}""" })
        {
            var reply = await SendAsync(kit, RawCall("set_item_done", arguments), "Bearer " + token);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.True(reply.Result.GetProperty("isError").GetBoolean());
            Assert.Equal("invalid_arguments", Parse(reply.Result.GetProperty("content")[0].GetProperty("text").GetString()!)["error"]!.GetValue<string>());
        }
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where done and id in ($1, $2)", item, other));
        Assert.DoesNotContain(await HistoryAsync(db), l => l.Contains("mode=do_and_tell"));           // nothing ran, so no line says an AI changed anything

        // at any depth (a nested object in a list), in a tool that takes a record
        var nested = await SendAsync(kit, RawCall("create_item", """{"title":"a","note":"b","Title":"c"}"""), "Bearer " + token);
        Assert.Equal("invalid_arguments", Parse(nested.Result.GetProperty("content")[0].GetProperty("text").GetString()!)["error"]!.GetValue<string>());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where title in ('a', 'c')"));

        // a read refuses them too, and so does a name the tool does not take (compared without case, as the binder matches)
        foreach (var (tool, arguments) in new[] { ("read_items", """{"limit":5,"LIMIT":6}"""), ("read_items", """{"limit":5,"nope":1}"""), ("count_items", """{"x":1}"""), ("set_item_done", $$"""{"id":"{{item}}","done":true,"extra":0}""") })
        {
            var (_, isError, texts) = await CallRawAsync(kit, token, tool, arguments);
            Assert.True(isError);
            Assert.Equal("invalid_arguments", Parse(texts[0])["error"]!.GetValue<string>());
        }
        // the names of the tool in another case are its own names: they run
        var fine = await SendAsync(kit, RawCall("read_items", """{"Limit":5,"OPENONLY":false}"""), "Bearer " + token);
        Assert.False(fine.Result.GetProperty("isError").GetBoolean());
        var ok = await SendAsync(kit, RawCall("set_item_done", $$"""{"ID":"{{item}}","Done":true}"""), "Bearer " + token);
        Assert.False(ok.Result.GetProperty("isError").GetBoolean());
        Assert.Equal($"mia | via=token client=the_laptop tool=set_item_done result=ok mode=do_and_tell id={item:D}", (await HistoryAsync(db)).Last());
    }

    [Fact]
    public async Task M1_the_history_names_the_id_the_service_was_run_with()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        // the id of the line is the bound input's (here the input record's Id), whatever case the name was written in
        await SendAsync(kit, RawCall("set_item_done", $$"""{"iD":"{{item}}","DONE":true}"""), "Bearer " + token);
        Assert.True(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));
        Assert.EndsWith($"id={item:D}", (await HistoryAsync(db)).Single());
        Assert.Equal(Guid.Empty == item ? null : item, ToolIds.Of(null, item));
        Assert.Null(ToolIds.Of(null, null));
        var made = Guid.NewGuid();
        Assert.Equal(made, ToolIds.Of(System.Text.Json.Nodes.JsonValue.Create(made.ToString()), item));                       // the id the answer names comes first
    }

    private static async Task<(Reply Reply, bool IsError, string[] Texts)> CallRawAsync(StartAppKit kit, string token, string tool, string arguments)
    {
        var reply = await SendAsync(kit, RawCall(tool, arguments), "Bearer " + token);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return (reply, reply.Result.GetProperty("isError").GetBoolean(), [.. reply.Result.GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()!)]);
    }

    [Fact]
    public async Task M3_the_history_of_the_tool_door_is_kept_per_person_and_calls_that_did_nothing_never_push_out_what_was_done_or_its_undo()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, item, token) = await WorldAsync(db);
        await using var _ = kit;
        var bea = await kit.AddPersonAsync("bea", "member");
        var audit = kit.App.Services.GetRequiredService<AuditStore>();
        var ct = TestContext.Current.CancellationToken;
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        await db.ExecAsync("insert into account_audit (at, user_name, event) select now(), 'mia', 'login.ok' from generate_series(1, 1900)");

        // bea has done things, and mia has one write that ran (with its undo possible)
        var beaItem = Guid.NewGuid();
        for (var i = 0; i < 3; i++) await audit.AddToolCallAsync("bea", "token", "phone", "read_items", "ok", null, ct: ct);
        await audit.AddToolCallAsync("bea", "token", "phone", "set_item_done", "ok", null, "do_and_tell", beaItem, ct);
        await audit.AddToolCallAsync("bea", "token", "phone", "set_item_done", "forbidden", null, ct: ct);
        var (_, error, _) = await CallAsync(kit, token, "set_item_done", new { id = item, done = true });
        Assert.False(error);
        var line = await db.ScalarAsync<long>("select id from account_audit where user_name = 'mia' and event = 'tool.call' and detail like '%mode=do_and_tell%'");

        // mia's AI now calls things that do not exist, that she may not do, that are not valid: 600 times, far more than any limit
        for (var i = 0; i < 600; i++) await audit.AddToolCallAsync("mia", "token", "the_laptop", "unknown", i % 2 == 0 ? "unknown_tool" : "invalid_arguments", null, ct: ct);
        // and once through the door itself: the line of a call that did not run is of the other kind
        await CallAsync(kit, token, "create_item", new { title = "x", note = "" });
        Assert.Equal(AuditStore.KeepRefusedToolCalls, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'mia' and event = 'tool.call.refused'"));
        Assert.Contains("mia | via=token client=the_laptop tool=create_item result=approval_needed", await HistoryAsync(db));

        // what was done is still there, with its marker possible, and so is everything of bea's and the rest of the history
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where id = $1 and event = 'tool.call'", line));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'bea' and event = 'tool.call' and detail like '%mode=do_and_tell%'"));
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'bea' and event = 'tool.call' and detail like '%tool=read_items%'"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'bea' and event = 'tool.call.refused'"));
        Assert.Equal(1900, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'login.ok'"));
        var page = await kit.VisitAsync("/settings/ai-activity", mia);
        Assert.Contains(">Undo<", page.Html);                                                                    // her undo button is still there under 200 lines that did nothing
        var undone = await kit.SendFormAsync("/settings/ai-activity", mia, ("line", line.ToString()));
        Assert.Equal("/settings/ai-activity", StartAppKit.Location(undone.Response));
        Assert.False(await db.ScalarAsync<bool>("select done from sk_items where id = $1", item));

        // the same flood from bea changes nothing of mia's, and the ran lines are trimmed per person: 600 more reads of bea's leave 500 of hers and mia's lines alone
        for (var i = 0; i < 600; i++) await audit.AddToolCallAsync("bea", "token", "phone", "read_items", "ok", null, ct: ct);
        Assert.Equal(AuditStore.KeepToolCalls, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'bea' and event = 'tool.call'"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'mia' and event = 'tool.call'"));
        Assert.Equal(AuditStore.KeepRefusedToolCalls, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'mia' and event = 'tool.call.refused'"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where user_name = 'mia' and event = 'tool.undo'"));
        // a call that did not run says so in the person's own history too
        Assert.Contains("Tool call not carried out", StartAppKit.Plain((await kit.VisitAsync("/account", mia)).Html));
    }

    [Fact]
    public async Task L1_the_history_line_of_a_write_is_written_in_the_transaction_of_the_write_so_a_change_is_never_made_without_its_line()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, _, token) = await WorldAsync(db);
        await using var _ = kit;
        await FreeAsync(db, mia.Id, "create_item", "free");
        var before = await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", mia.Id);

        // the line cannot be written: the change is rolled back with it, and the answer says what is true (nothing was done) instead of an answer for a change that stands without a line
        await db.ExecAsync("alter table account_audit rename to account_audit_away");
        try
        {
            var reply = await SendAsync(kit, Rpc("tools/call", new { name = "create_item", arguments = new { title = "kept out", note = "" } }), "Bearer " + token);
            Assert.Equal("internal_error", reply.ErrorCode);
            Assert.Contains("nothing was done", reply.Error.GetProperty("message").GetString());
            Assert.False(reply.Json.TryGetProperty("result", out var unused));
        }
        finally { await db.ExecAsync("alter table account_audit_away rename to account_audit"); }
        Assert.Equal(before, await db.ScalarAsync<long>("select count(*) from sk_items where user_id = $1", mia.Id));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where title = 'kept out'"));

        // when it can, the change and its line are there together, the line says how it ran and which entry, and the door asked the write for nothing more than before plus the line (one statement inside it)
        var ok = await CallAsync(kit, token, "create_item", new { title = "made", note = "" });
        Assert.False(ok.IsError);
        var made = await db.ScalarAsync<Guid>("select id from sk_items where title = 'made'");
        Assert.Equal($"mia | via=token client=the_laptop tool=create_item result=ok mode=freed id={made:D}", (await HistoryAsync(db)).Single());
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from sk_items where title = 'made'"));

        // a write that ends in a service's error leaves no entry of a change: its line says so, outside of any transaction that was rolled back
        await FreeAsync(db, mia.Id, "set_item_done", "free");
        var bad = await CallAsync(kit, token, "set_item_done", new { id = Guid.NewGuid(), done = true });
        Assert.True(bad.IsError);
        Assert.Equal("mia | via=token client=the_laptop tool=set_item_done result=not_found", (await HistoryAsync(db)).Last());
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.call.refused'"));
    }

    [Fact]
    public async Task L3_a_number_above_2_to_the_53_is_refused_at_the_door_in_every_mode_and_ordinary_numbers_run()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, _, token) = await WorldAsync(db);
        await using var _ = kit;
        foreach (var limit in new[] { "9007199254740993", "-9007199254740993", "1.00000000000000001" })
        {
            var (_, isError, texts) = await CallRawAsync(kit, token, "read_items", $$"""{"limit":{{limit}}}""");
            Assert.True(isError);
            Assert.Equal("invalid_arguments", Parse(texts[0])["error"]!.GetValue<string>());
        }
        // read_items clamps a limit: these run
        Assert.False((await CallRawAsync(kit, token, "read_items", """{"limit":42}""")).IsError);
        Assert.False((await CallRawAsync(kit, token, "read_items", """{"limit":-3}""")).IsError);
    }

    [Fact]
    public async Task L7_taking_a_tool_back_stops_a_call_that_is_already_past_the_gate_and_the_rows_of_tools_that_are_gone_are_deleted_at_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, mia, _, token) = await WorldAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        await FreeAsync(db, mia.Id, "create_item", "free");

        // the person takes the tool back (a delete that is not committed yet) while a call is in flight: it passed the gate on the row it saw, then waits for the row inside its own transaction
        await using var conn = await db.Data.OpenConnectionAsync(ct);
        await using var taking = await conn.BeginTransactionAsync(ct);
        await conn.ExecAsync(taking, "delete from freed_tools where user_id = $1", ct, mia.Id);
        var inFlight = CallAsync(kit, token, "create_item", new { title = "too late", note = "" });
        for (var wait = 0; wait < 100 && await db.ScalarAsync<long>("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'") == 0; wait++) await Task.Delay(50, ct);
        Assert.False(inFlight.IsCompleted);                                                                           // it waits for the row: it read the list again inside its transaction
        await taking.CommitAsync(ct);
        var (_, isError, texts) = await inFlight;
        Assert.True(isError);
        Assert.Equal("approval_needed", Parse(texts[0])["error"]!.GetValue<string>());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from sk_items where title = 'too late'"));
        Assert.Contains("mia | via=token client=the_laptop tool=create_item result=approval_needed", await HistoryAsync(db));
        // the same call without the row is refused at the gate, as before
        Assert.Equal("approval_needed", Parse((await CallAsync(kit, token, "create_item", new { title = "x", note = "" })).Texts[0])["error"]!.GetValue<string>());

        // a freed tool that is still freed runs, and the row is not changed by the read
        await FreeAsync(db, mia.Id, "create_item", "free");
        Assert.False((await CallAsync(kit, token, "create_item", new { title = "fine", note = "" })).IsError);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from freed_tools where user_id = $1", mia.Id));

        // at start the rows of tools this app does not have are deleted (one statement); a later tool with such a name would otherwise start out free
        await FreeAsync(db, mia.Id, "a_tool_that_was_removed", "free");
        await FreeAsync(db, mia.Id, "set_item_done", "do_and_tell");
        Assert.Equal(3, await db.ScalarAsync<long>("select count(*) from freed_tools"));
        await kit.App.StartBaseAsync();
        Assert.Equal(["create_item", "set_item_done"], await db.Data.QueryAsync("select tool from freed_tools order by tool", r => r.GetString(0), ct));
        Assert.Contains("1 freed tool(s) of tools this app does not have were taken back", kit.Logs.All);
    }
}
