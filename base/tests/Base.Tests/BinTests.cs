using System.Net;
using Base.Data;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// The bin (decision 484, P4): what the Undo of the toast may restore (only the person's own entry, only within 30 days) and what the housekeeping removes (only what is older than 30 days).
/// </summary>
public class BinTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> PostAsync(StartAppKit kit, string url, TestPerson who) =>
        await kit.Client.SendAsync(kit.Post(url, who, who.FormToken, []), Ct);

    private static async Task<Guid> ItemAsync(TestDb db, Guid user, string title)
    {
        var id = Guid.NewGuid();
        await db.ExecAsync("insert into sk_items (id, user_id, title) values ($1, $2, $3)", id, user, title);
        return id;
    }

    [Fact]
    public async Task The_undo_restores_only_the_persons_own_entry_and_only_within_thirty_days()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ben = await kit.AddPersonAsync("Test Ben", "member", "en");
        var mine = await ItemAsync(db, ann.Id, "Mine");

        // deleting is the bin, with the toast's Undo and no question
        var gone = await PostAsync(kit, $"/items/{mine}/trash", ann);
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Contains("hint.deleted|@item:" + mine, string.Join(';', gone.Headers.GetValues("Set-Cookie")).Replace("%7C", "|").Replace("%3A", ":").Replace("%40", "@"));
        Assert.Contains($"/items/{mine}/undo", Uri.UnescapeDataString(string.Join(';', gone.Headers.GetValues("Set-Cookie"))));
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sk_items where id = $1 and deleted_at is not null", mine));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{mine}", ann.Token), Ct)).StatusCode);   // a deleted entry is not read

        // another person's undo changes nothing and is 404 (DATA-03)
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(kit, $"/items/{mine}/undo", ben)).StatusCode);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sk_items where id = $1 and deleted_at is not null", mine));

        // after 30 days the Undo no longer works
        await db.ExecAsync("update sk_items set deleted_at = now() - interval '31 days' where id = $1", mine);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(kit, $"/items/{mine}/undo", ann)).StatusCode);

        // within 30 days it does
        await db.ExecAsync("update sk_items set deleted_at = now() - interval '29 days' where id = $1", mine);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(kit, $"/items/{mine}/undo", ann)).StatusCode);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sk_items where id = $1 and deleted_at is null", mine));
        // a live entry has nothing to restore
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(kit, $"/items/{mine}/undo", ann)).StatusCode);
    }

    [Fact]
    public async Task A_household_member_moves_a_household_row_to_the_bin_and_back_and_a_person_of_another_household_cannot()
    {
        await using var db = await TestDb.CreateAsync();
        await db.ExecAsync("create table home_items (id uuid primary key, owner_key uuid not null, title text not null, deleted_at timestamptz)");
        Guid ours = Guid.NewGuid(), theirs = Guid.NewGuid(), row = Guid.NewGuid(), other = Guid.NewGuid();
        await db.ExecAsync("insert into home_items (id, owner_key, title) values ($1, $2, 'Ours'), ($3, $4, 'Theirs')", row, ours, other, theirs);
        var now = DateTimeOffset.UtcNow;

        async Task<bool> Run(Func<SqlTx, ValueTask<bool>> step)
        {
            await using var tx = await SqlTx.BeginAsync(db.Data, Ct);
            var done = await step(tx);
            await tx.CommitAsync(Ct);
            return done;
        }
        async Task<bool> Gone(Guid id) => await db.ScalarAsync<bool>("select deleted_at is not null from home_items where id = $1", id);

        // a person of the other household: nothing is moved, whether the row is live or in the bin
        Assert.False(await Run(tx => Bin.DeleteAsync(tx, "home_items", row, "owner_key", [theirs], now, Ct)));
        Assert.False(await Gone(row));
        // an empty list of keys touches nothing
        Assert.False(await Run(tx => Bin.DeleteAsync(tx, "home_items", row, "owner_key", [], now, Ct)));
        Assert.False(await Gone(row));
        // a member of the household (the app passes the households the caller belongs to, more than one is fine)
        Assert.True(await Run(tx => Bin.DeleteAsync(tx, "home_items", row, "owner_key", [Guid.NewGuid(), ours], now, Ct)));
        Assert.True(await Gone(row));
        Assert.False(await Run(tx => Bin.DeleteAsync(tx, "home_items", row, "owner_key", [ours], now, Ct)));          // already in the bin
        Assert.False(await Gone(other));

        Assert.False(await Run(tx => Bin.RestoreAsync(tx, "home_items", row, "owner_key", [theirs], now, Ct)));       // the other household cannot take it back
        Assert.True(await Gone(row));
        Assert.False(await Run(tx => Bin.RestoreAsync(tx, "home_items", row, "owner_key", [], now, Ct)));
        await db.ExecAsync("update home_items set deleted_at = $2 where id = $1", row, now - Bin.Keep - TimeSpan.FromMinutes(1));
        Assert.False(await Run(tx => Bin.RestoreAsync(tx, "home_items", row, "owner_key", [ours], now, Ct)));        // too old
        await db.ExecAsync("update home_items set deleted_at = $2 where id = $1", row, now - TimeSpan.FromDays(29));
        Assert.True(await Run(tx => Bin.RestoreAsync(tx, "home_items", row, "owner_key", [ours], now, Ct)));
        Assert.False(await Gone(row));
        Assert.False(await Run(tx => Bin.RestoreAsync(tx, "home_items", row, "owner_key", [ours], now, Ct)));        // live already

        // the purge needs no owner: it removes what is older than the keeping time, whoever it belonged to
        await db.ExecAsync("update home_items set deleted_at = $2 where id in ($1, $3)", row, now - Bin.Keep - TimeSpan.FromDays(1), other);
        Assert.Equal(2, await Bin.PurgeAsync(db.Data, "home_items", now, Ct));

        // the names are checked: they stand in the text of the statement
        await using var tx = await SqlTx.BeginAsync(db.Data, Ct);
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.DeleteAsync(tx, "home_items", row, "owner_key; drop table home_items", [ours], now, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.RestoreAsync(tx, "Home Items", row, "owner_key", [ours], now, Ct));
        // also with no owners at all: a bad name is a fault of the app, never hidden by the empty list
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.DeleteAsync(tx, "Home Items", row, "owner_key", [], now, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.DeleteAsync(tx, "home_items", row, "owner key", [], now, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.RestoreAsync(tx, "home_items; --", row, "owner_key", [], now, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Bin.RestoreAsync(tx, "home_items", row, "", [], now, Ct));
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task The_person_overloads_work_as_before_through_the_user_id_column()
    {
        await using var db = await TestDb.CreateAsync();
        await db.ExecAsync("create table own_items (id uuid primary key, user_id uuid not null, deleted_at timestamptz)");
        Guid ann = Guid.NewGuid(), ben = Guid.NewGuid(), row = Guid.NewGuid();
        await db.ExecAsync("insert into own_items (id, user_id) values ($1, $2)", row, ann);
        var now = DateTimeOffset.UtcNow;
        await using var tx = await SqlTx.BeginAsync(db.Data, Ct);
        Assert.False(await Bin.DeleteAsync(tx, "own_items", row, ben, now, Ct));
        Assert.True(await Bin.DeleteAsync(tx, "own_items", row, ann, now, Ct));
        Assert.False(await Bin.RestoreAsync(tx, "own_items", row, ben, now, Ct));
        Assert.True(await Bin.RestoreAsync(tx, "own_items", row, ann, now, Ct));
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task The_toast_of_a_delete_names_the_entry_without_a_word_in_the_cookie_escaped_cut_and_only_for_who_may_read_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ben = await kit.AddPersonAsync("Test Ben", "member", "en");
        async Task<(string Cookie, string Html)> DeleteAsync(string title, TestPerson reader)
        {
            var id = await ItemAsync(db, ann.Id, title);
            var gone = await PostAsync(kit, $"/items/{id}/trash", ann);
            var cookie = StartAppKit.SetCookie(gone, "startapp_hint").Value!;
            var decoded = Uri.UnescapeDataString(cookie);
            Assert.StartsWith("hint.deleted|@item:" + id, decoded);
            Assert.DoesNotContain(title.Split(' ')[0], decoded);          // not a word of the entry travels
            var page = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", reader.Token, extraCookie: "startapp_hint=" + cookie), Ct));
            return (cookie, page);
        }

        // the owner sees the title in the toast
        var named = await DeleteAsync("Buy milk", ann);
        Assert.Contains("Entry “Buy milk” deleted.", named.Html);
        // a title is written as text: escaped, never markup
        var hostile = await DeleteAsync("<script>alert(1)</script>", ann);
        Assert.Contains("Entry “&lt;script&gt;alert(1)&lt;/script&gt;” deleted.", hostile.Html);
        Assert.DoesNotContain("<script>alert(1)", hostile.Html);
        // a long title is cut at 40 characters with an ellipsis
        var longTitle = string.Concat(Enumerable.Range(0, 60).Select(i => (char)('a' + i % 26)));
        var cut = await DeleteAsync(longTitle, ann);
        Assert.Contains("“" + longTitle[..39] + "…”", cut.Html);
        Assert.DoesNotContain(longTitle[..40], cut.Html);
        // a person who may not read the entry (a cookie of another person's delete, or a made-up id) gets the plain text, never the title
        var theirs = await DeleteAsync("Secret plan", ben);
        Assert.Contains("Entry deleted.", theirs.Html);
        Assert.DoesNotContain("Secret plan", theirs.Html);
        var forged = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", ben.Token, extraCookie: "startapp_hint=" + Uri.EscapeDataString($"hint.deleted|@item:{Guid.NewGuid()}")), Ct));
        Assert.Contains("Entry deleted.", forged);
        Assert.DoesNotContain("“", forged);
        // a wrong reference is dropped and the hint stays
        var bad = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/", ann.Token, extraCookie: "startapp_hint=" + Uri.EscapeDataString("hint.deleted|@item:not-a-guid")), Ct));
        Assert.Contains("Entry deleted.", bad);
    }

    [Fact]
    public async Task The_housekeeping_removes_only_rows_that_went_into_the_bin_more_than_thirty_days_ago()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var live = await ItemAsync(db, ann.Id, "Live");
        var fresh = await ItemAsync(db, ann.Id, "Fresh");
        var old = await ItemAsync(db, ann.Id, "Old");
        await db.ExecAsync("update sk_items set deleted_at = now() - interval '29 days' where id = $1", fresh);
        await db.ExecAsync("update sk_items set deleted_at = now() - interval '31 days' where id = $1", old);

        var worker = kit.App.Services.GetServices<IHostedService>().OfType<BinPurgeWorker>().Single();
        Assert.Equal(1, await worker.RunOnceAsync(Ct));
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from sk_items where id = any($1)", new[] { live, fresh }));
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sk_items where id = $1", old));
    }

    [Theory]
    [InlineData("items; drop table users")]
    [InlineData("Items")]
    [InlineData("")]
    [InlineData("1items")]
    public async Task A_table_name_with_anything_but_lower_case_letters_digits_and_underscores_is_refused(string table)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Bin.PurgeAsync(null!, table, DateTimeOffset.UtcNow, Ct));
    }

    /// <summary>A clock that throws a timeout's exception on its first reading, then goes on; it counts the readings (one per round and table).</summary>
    private sealed class TimeoutOnceClock : TimeProvider
    {
        private int _reads;
        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DateTimeOffset GetUtcNow()
        {
            var n = Interlocked.Increment(ref _reads);
            if (n == 1) throw new TaskCanceledException("a timeout, not the end of the server");
            Second.TrySetResult();
            return DateTimeOffset.UtcNow;
        }
    }

    [Fact]
    public async Task A_timeout_in_one_round_does_not_end_the_worker_the_next_round_runs()
    {
        var clock = new TimeoutOnceClock();
        // nothing listens on port 1: the second round fails at once with a connection fault, which is logged too
        await using var unreachable = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Username=x;Password=x;Database=x");
        using var worker = new BinPurgeWorker(unreachable, clock, new BinTables(["sk_items"]), NullLogger<BinPurgeWorker>.Instance, TimeSpan.FromMilliseconds(20));
        await worker.StartAsync(Ct);
        try { await clock.Second.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct); }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
