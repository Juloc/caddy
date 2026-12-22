using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Base.Tests.ToolDoorTests;
using World = Base.Tests.ToolStatementTests.World;

namespace Base.Tests;

/// <summary>
/// What an AI changes, with before and after, what it deletes, and the notice (1.4, TOOL-06, decision 375): the changes a write tool records are stored inside the write's own transaction beside its history line; a delete through the tool door is archived and restored by
/// the person, once, from the page with their own session; secrets are taken out of before and after; the archive and the changes are purged by age only; the notice is one for a stretch of changes. Through the start app and the hub's statement (a delete is dangerous:
/// it runs only when approved with a second factor), throwaway values only.
/// </summary>
public sealed class AiChangesTests
{
    internal static Task<Reply> ApprovedAsync(World w, string tool, object arguments, string sub = "sub-mia") => w.CallAsync(tool, arguments, sub, mode: "approved", stp: tool == "delete_item");

    internal static async Task<Guid> OneItemAsync(World w, Guid person, string title = "Buy bread", string note = "wholemeal", bool done = true)
    {
        var id = Guid.NewGuid();
        await w.Db.ExecAsync("insert into sk_items (id, user_id, title, note, done, created_at) values ($1, $2, $3, $4, $5, now() - interval '3 days')", id, person, title, note, done);
        return id;
    }

    private static async Task<long> ChangeIdAsync(World w, string kind) => await w.Db.ScalarAsync<long>("select max(id) from ai_changes where kind = $1", kind);

    private static string Detail(long id) => "/settings/ai-activity/changes/" + id;

    /// <summary>Makes what was changed so far older by some minutes (the hub's statements are signed on the real clock, so the app's clock is not moved).</summary>
    internal static Task AgeAsync(World w, int minutes) => w.Db.ExecAsync("update ai_changes set at = at - make_interval(mins => $1)", minutes);

    [Fact]
    public async Task Before_and_after_are_stored_beside_the_history_line_in_the_transaction_of_the_write_and_a_rollback_stores_nothing()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id);

        var (error, _) = World.Result(await ApprovedAsync(w, "update_item", new { id = item, title = "Buy rye bread", note = "", done = false }));
        Assert.False(error);
        var line = await w.Db.ScalarAsync<long>("select id from account_audit where event = 'tool.call' and detail like '%tool=update_item%'");
        var row = (await w.Db.Data.QueryAsync("select call_line, user_id, tool, kind, entity, entity_id, before_json::text, after_json::text, archive_id from ai_changes", r => (Line: r.GetInt64(0), User: r.GetGuid(1), Tool: r.GetString(2), Kind: r.GetString(3), Entity: r.GetString(4), Id: r.GetString(5), Before: r.GetString(6), After: r.GetString(7), Archive: r.IsDBNull(8)), TestContext.Current.CancellationToken)).Single();
        Assert.Equal((line, w.Mia.Id, "update_item", "update", "item", item.ToString("D"), true), (row.Line, row.User, row.Tool, row.Kind, row.Entity, row.Id, row.Archive));
        Assert.Equal("Buy bread", JsonDocument.Parse(row.Before).RootElement.GetProperty("title").GetString());
        Assert.True(JsonDocument.Parse(row.Before).RootElement.GetProperty("done").GetBoolean());
        Assert.Equal("Buy rye bread", JsonDocument.Parse(row.After).RootElement.GetProperty("title").GetString());
        Assert.False(JsonDocument.Parse(row.After).RootElement.GetProperty("done").GetBoolean());

        // a create has no before; a tick records the tick before and after
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "Buy tea", note = "" })).IsError);
        Assert.Null(await w.Db.ScalarAsync<string?>("select before_json::text from ai_changes where kind = 'create'"));
        Assert.Equal("Buy tea", await w.Db.ScalarAsync<string>("select after_json->>'title' from ai_changes where kind = 'create'"));
        Assert.False(World.Result(await ApprovedAsync(w, "set_item_done", new { id = item, done = true })).IsError);
        Assert.Equal("false/true", await w.Db.ScalarAsync<string>("select (before_json->>'done') || '/' || (after_json->>'done') from ai_changes where tool = 'set_item_done'"));
        var changes = await w.Db.ScalarAsync<long>("select count(*) from ai_changes");

        // the change and the call that made it commit together: a call that ends in an error of the service stores nothing, and a record that cannot be written rolls the whole change back with the line of the call
        Assert.True(World.Result(await ApprovedAsync(w, "set_item_done", new { id = Guid.NewGuid(), done = true })).IsError);
        Assert.Equal(changes, await w.Db.ScalarAsync<long>("select count(*) from ai_changes"));
        var calls = await w.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.call'");
        await w.Db.ExecAsync("alter table ai_changes rename to ai_changes_away");
        try
        {
            var (broken, _) = World.Result(await ApprovedAsync(w, "update_item", new { id = item, title = "Never stored", note = "", done = false }));
            Assert.True(broken);
        }
        finally { await w.Db.ExecAsync("alter table ai_changes_away rename to ai_changes"); }
        Assert.Equal("Buy rye bread", await w.Db.ScalarAsync<string>("select title from sk_items where id = $1", item));          // the change was rolled back
        Assert.Equal(calls, await w.Db.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.call'"));          // and so was its history line
        Assert.Equal(changes, await w.Db.ScalarAsync<long>("select count(*) from ai_changes"));

        // a read records nothing, and a call of a page records nothing (it has no journal)
        Assert.False(World.Result(await w.CallAsync("read_items", new { })).IsError);
        var admin = await w.Kit.AddDeviceAsync(w.Mia.Id);          // her own session: the page's call is hers
        await w.Kit.SendFormAsync("/items/" + item.ToString("D") + "/edit", admin, ("title", "By hand"), ("note", ""));
        Assert.Equal("By hand", await w.Db.ScalarAsync<string>("select title from sk_items where id = $1", item));
        Assert.Equal(changes, await w.Db.ScalarAsync<long>("select count(*) from ai_changes"));
    }

    [Fact]
    public async Task A_tool_delete_archives_the_row_and_nothing_is_lost_and_restore_puts_it_back_once_for_the_person_only()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id, "Buy bread", "wholemeal", true);
        var created = (await w.Db.Data.QueryAsync("select created_at from sk_items where id = $1", r => r.GetFieldValue<DateTimeOffset>(0), TestContext.Current.CancellationToken, item)).Single();
        var mia = await w.Kit.AddDeviceAsync(w.Mia.Id);
        var bea = await w.Kit.AddDeviceAsync(w.Bea.Id);

        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        // the whole row is in the archive, as the service gave it, for the person; the change says what went
        var archived = (await w.Db.Data.QueryAsync("select user_id, tool, entity, entity_id, content->>'title', content->>'note', (content->>'done')::boolean, restored_at from ai_archive", r => (User: r.GetGuid(0), Tool: r.GetString(1), Entity: r.GetString(2), Id: r.GetString(3), Title: r.GetString(4), Note: r.GetString(5), Done: r.GetBoolean(6), Restored: r.IsDBNull(7)), TestContext.Current.CancellationToken)).Single();
        Assert.Equal((w.Mia.Id, "delete_item", "item", item.ToString("D"), "Buy bread", "wholemeal", true, true), (archived.User, archived.Tool, archived.Entity, archived.Id, archived.Title, archived.Note, archived.Done, archived.Restored));
        var change = await ChangeIdAsync(w, "delete");
        Assert.Equal("Buy bread", await w.Db.ScalarAsync<string>("select before_json->>'title' from ai_changes where id = $1", change));
        Assert.Null(await w.Db.ScalarAsync<string?>("select after_json::text from ai_changes where id = $1", change));

        // the page shows it, with before and after and the Restore button, to the person only
        var list = StartAppKit.Plain((await w.Kit.VisitAsync("/settings/ai-activity", mia)).Html);
        Assert.Contains("Deleted", list);
        Assert.Contains("Can be restored", list);
        var detail = await w.Kit.VisitAsync(Detail(change), mia);
        Assert.Equal(HttpStatusCode.OK, detail.Response.StatusCode);
        Assert.Contains("Before", StartAppKit.Plain(detail.Html));
        Assert.Contains("Buy bread", StartAppKit.Plain(detail.Html));
        Assert.Contains(">Restore<", detail.Html);
        Assert.DoesNotContain("Buy bread", StartAppKit.Plain((await w.Kit.VisitAsync("/settings/ai-activity", bea)).Html));
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync(Detail(change), bea)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.VisitAsync(Detail(change), null)).Response.StatusCode);

        // another person cannot restore it, by its address or in any other way: nothing is claimed and nothing is written
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync(Detail(change), bea, ("do", "restore"))).Response.StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        Assert.True(await w.Db.ScalarAsync<bool>("select restored_at is null from ai_archive"));

        // the person restores it: their own session, a normal form post, the same row with the same id
        var restored = await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"));
        Assert.Equal(HttpStatusCode.SeeOther, restored.Response.StatusCode);
        Assert.Equal("/settings/ai-activity", StartAppKit.Location(restored.Response));
        var back = (await w.Db.Data.QueryAsync("select user_id, title, note, done, created_at from sk_items where id = $1", r => (User: r.GetGuid(0), Title: r.GetString(1), Note: r.GetString(2), Done: r.GetBoolean(3), Created: r.GetFieldValue<DateTimeOffset>(4)), TestContext.Current.CancellationToken, item)).Single();
        Assert.Equal((w.Mia.Id, "Buy bread", "wholemeal", true, created.ToUniversalTime()), (back.User, back.Title, back.Note, back.Done, back.Created.ToUniversalTime()));
        Assert.Contains("Restored", StartAppKit.Plain((await w.Kit.VisitAsync("/settings/ai-activity", mia)).Html));
        Assert.DoesNotContain(">Restore<", (await w.Kit.VisitAsync(Detail(change), mia)).Html);

        // a second press does nothing (and so does one that comes at the same moment): the row is claimed once
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        var item2 = await OneItemAsync(w, w.Mia.Id, "Second", "", false);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item2 })).IsError);
        var change2 = await ChangeIdAsync(w, "delete");
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => w.Kit.SendFormAsync(Detail(change2), mia, ("do", "restore"))));
        Assert.Equal([HttpStatusCode.SeeOther, HttpStatusCode.NotFound], both.Select(b => b.Response.StatusCode).Order());
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item2));

        // a restore that fails takes its claim back, so the person may press again: here an entry with the same id exists again
        var item3 = await OneItemAsync(w, w.Mia.Id, "Third", "", false);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item3 })).IsError);
        var change3 = await ChangeIdAsync(w, "delete");
        await w.Db.ExecAsync("insert into sk_items (id, user_id, title) values ($1, $2, 'taken')", item3, w.Mia.Id);
        var failed = await w.Kit.SendFormAsync(Detail(change3), mia, ("do", "restore"));
        Assert.NotEqual(HttpStatusCode.SeeOther, failed.Response.StatusCode);
        Assert.True(await w.Db.ScalarAsync<bool>("select restored_at is null from ai_archive where entity_id = $1", item3.ToString("D")));
        await w.Db.ExecAsync("delete from sk_items where id = $1", item3);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change3), mia, ("do", "restore"))).Response.StatusCode);
        Assert.Equal("Third", await w.Db.ScalarAsync<string>("select title from sk_items where id = $1", item3));
    }

    [Fact]
    public async Task A_delete_that_cannot_be_archived_is_not_done_and_a_tool_that_archives_nothing_or_without_a_restore_is_refused()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id);
        // no room in the archive of the person: the delete is refused and rolled back, nothing is lost for room
        await w.Db.ExecAsync("insert into ai_archive (id, user_id, at, tool, entity, entity_id, content) select gen_random_uuid(), $1, now(), 'delete_item', 'item', g::text, '{}' from generate_series(1, $2) g", w.Mia.Id, AiChangeStore.MaxArchive);
        Assert.True(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from ai_changes"));
        // the rule of the start: a restore is a service the person runs, never a tool, and has the shape of a restore
        var catalog = w.Kit.App.Services.GetRequiredService<ToolCatalog>();
        Assert.NotNull(catalog.ByName["delete_item"].Restore);
        Assert.DoesNotContain(catalog.All, t => t.Name == "restore_item");
        Assert.DoesNotContain(await NamesAsync(w.Kit, (await TokenAsync(w.Db, w.Mia.Id)).Token, all: true), n => n == "restore_item");
    }

    [Fact]
    public async Task Secrets_are_taken_out_of_before_and_after_but_the_archive_keeps_the_row_whole()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id, "my password: hunter2", "api token=abc123xyz789", false);

        Assert.False(World.Result(await ApprovedAsync(w, "update_item", new { id = item, title = "ok title", note = "server=x;Password=hunter3;", done = false })).IsError);
        var sides = string.Join(' ', await w.Db.Data.QueryAsync("select coalesce(before_json::text, '') || ' ' || coalesce(after_json::text, '') from ai_changes", r => r.GetString(0), TestContext.Current.CancellationToken));
        Assert.DoesNotContain("hunter2", sides);
        Assert.DoesNotContain("hunter3", sides);
        Assert.DoesNotContain("abc123xyz789", sides);
        Assert.Contains("[removed]", sides);
        Assert.Contains("ok title", sides);
        Assert.Equal("server=x;Password=hunter3;", await w.Db.ScalarAsync<string>("select note from sk_items where id = $1", item));          // the entry itself is untouched: only the record is filtered

        // a delete: the change shows the row without the secret, the archive holds the row exactly (a filtered row could not be restored)
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        var shown = await w.Db.ScalarAsync<string>("select before_json::text from ai_changes where kind = 'delete'");
        Assert.DoesNotContain("hunter3", shown);
        Assert.Contains("hunter3", await w.Db.ScalarAsync<string>("select content::text from ai_archive"));
        var page = await w.Kit.VisitAsync(Detail(await ChangeIdAsync(w, "delete")), await w.Kit.AddDeviceAsync(w.Mia.Id));
        Assert.DoesNotContain("hunter3", page.Html);
        Assert.Contains("[removed]", page.Html);
    }

    [Fact]
    public async Task A_person_without_the_permission_cannot_restore_and_a_token_never_opens_the_pages()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        var change = await ChangeIdAsync(w, "delete");
        var mia = await w.Kit.AddDeviceAsync(w.Mia.Id);

        // her role loses the right to write: she still sees what was done, but the restore runs as her and is refused; the claim is taken back
        await w.Kit.Accounts.Users.SetRolesAsync(w.Mia.Id, ["viewer"], TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync(Detail(change), mia)).Response.StatusCode);
        var refused = await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.Response.StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        Assert.True(await w.Db.ScalarAsync<bool>("select restored_at is null from ai_archive"));
        await w.Kit.Accounts.Users.SetRolesAsync(w.Mia.Id, ["member"], TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));

        // the tool door's token never opens or posts to the page, and no tool is the restore
        var (token, _) = await TokenAsync(w.Db, w.Mia.Id);
        var asToken = new HttpRequestMessage(HttpMethod.Get, Detail(change));
        asToken.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.Client.SendAsync(asToken, TestContext.Current.CancellationToken)).StatusCode);
        // and the services behind the pages are no tools
        Assert.DoesNotContain(await NamesAsync(w.Kit, token, all: true), n => n.Contains("restore", StringComparison.Ordinal) || n.Contains("ai_change", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_trim_of_old_changes_never_deletes_the_change_of_a_delete_whose_archived_row_still_waits_for_a_restore()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        var change = await ChangeIdAsync(w, "delete");
        // more than the newest 500 follow, then one more call trims
        await w.Db.ExecAsync("insert into ai_changes (user_id, call_line, at, tool, kind, entity, entity_id) select $1, 1, now(), 'update_item', 'update', 'item', g::text from generate_series(1, $2) g", w.Mia.Id, AiChangeStore.KeepChanges + 10);
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "Buy tea", note = "" })).IsError);
        Assert.Equal(1, await w.Db.ScalarAsync<long>("select count(*) from ai_changes where id = $1", change));          // kept: its Restore is the only way back
        Assert.True(await w.Db.ScalarAsync<long>("select count(*) from ai_changes where kind <> 'delete'") <= AiChangeStore.KeepChanges);          // the others were trimmed as before

        // once the row is restored, the change is an ordinary old change and goes with the next trim
        var mia = await w.Kit.AddDeviceAsync(w.Mia.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode);
        Assert.False(World.Result(await ApprovedAsync(w, "create_item", new { title = "Buy milk", note = "" })).IsError);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from ai_changes where id = $1", change));
    }

    [Fact]
    public async Task A_restore_that_throws_leaves_the_archived_row_restorable_because_the_claim_and_the_restore_are_one_transaction()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id, "Buy bread", "wholemeal", true);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        var change = await ChangeIdAsync(w, "delete");
        var mia = await w.Kit.AddDeviceAsync(w.Mia.Id);

        // the write of the restore breaks (an exception, not an error result): the claim is rolled back with it
        await w.Db.ExecAsync("alter table sk_items rename to sk_items_away");
        try { Assert.NotEqual(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode); }
        finally { await w.Db.ExecAsync("alter table sk_items_away rename to sk_items"); }
        Assert.True(await w.Db.ScalarAsync<bool>("select restored_at is null from ai_archive"));
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
        Assert.Contains(">Restore<", (await w.Kit.VisitAsync(Detail(change), mia)).Html);

        // and the row can still be restored, once
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode);
        Assert.Equal("Buy bread", await w.Db.ScalarAsync<string>("select title from sk_items where id = $1", item));
        Assert.False(await w.Db.ScalarAsync<bool>("select restored_at is null from ai_archive"));
    }

    [Fact]
    public async Task A_purged_archived_row_is_shown_as_no_longer_kept_and_has_no_restore_button()
    {
        await using var w = await World.CreateAsync();
        var item = await OneItemAsync(w, w.Mia.Id);
        Assert.False(World.Result(await ApprovedAsync(w, "delete_item", new { id = item })).IsError);
        var change = await ChangeIdAsync(w, "delete");
        var mia = await w.Kit.AddDeviceAsync(w.Mia.Id);
        Assert.Contains("Can be restored", StartAppKit.Plain((await w.Kit.VisitAsync("/settings/ai-activity", mia)).Html));

        // the archived row is gone (purged), the change stays
        await w.Db.ExecAsync("delete from ai_archive");
        var list = StartAppKit.Plain((await w.Kit.VisitAsync("/settings/ai-activity", mia)).Html);
        Assert.DoesNotContain("Can be restored", list);
        Assert.Contains("No longer kept", list);
        var detail = await w.Kit.VisitAsync(Detail(change), mia);
        Assert.Equal(HttpStatusCode.OK, detail.Response.StatusCode);
        Assert.DoesNotContain(">Restore<", detail.Html);
        Assert.Contains("no longer kept", StartAppKit.Plain(detail.Html));
        // and a post of it restores nothing
        Assert.NotEqual(HttpStatusCode.SeeOther, (await w.Kit.SendFormAsync(Detail(change), mia, ("do", "restore"))).Response.StatusCode);
        Assert.Equal(0, await w.Db.ScalarAsync<long>("select count(*) from sk_items where id = $1", item));
    }
}
