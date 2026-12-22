using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The hook of an app when a person is deleted (<see cref="IPersonDeleting"/>, Files decision 66): the delete dialog shows its choices as a group of tiles, a key it did not offer is refused (400) before anything is deleted, and it is called ONCE with the chosen key after the delete
/// committed, never when the delete failed. No hook: the dialog is as it was. Through the start app with a throwaway database.
/// </summary>
public sealed class PersonDeletingTests
{
    private sealed class Hook(Func<Guid, Task>? seen = null) : IPersonDeleting
    {
        public List<(Guid Person, string Key)> Called { get; } = [];
        public IReadOnlyList<PersonDeleteChoice> Choices(Guid personId) => [new("keep", "people.block"), new("delete", "people.delete", IsDefault: true)];
        public async Task OnDeletedAsync(Guid personId, string chosenKey, CancellationToken ct)
        {
            Called.Add((personId, chosenKey));
            if (seen is not null) await seen(personId);
        }
    }

    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db, params IPersonDeleting[] hooks)
    {
        var kit = await StartAppKit.StartAsync(db, configure: b => { foreach (var h in hooks) b.Services.AddSingleton(h); });
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    /// <summary>The button of the delete dialog: the form names the step it confirms (AUTH-15), so the step runs at once.</summary>
    private static readonly (string, string) Press = (StepUpRule.ButtonField, "people.delete");

    private static Task<long> RowsAsync(TestDb db, Guid person) => db.ScalarAsync<long>("select count(*) from users where id = $1", person);

    [Fact]
    public async Task The_dialog_shows_the_choices_of_each_hook_as_a_group_of_tiles_and_no_hook_leaves_it_as_it_was()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new Hook();
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var html = (await kit.VisitAsync($"/people/{mia.Id}/delete", admin.Who)).Html;
        Assert.Contains("name=\"choice0\" value=\"keep\"", html);
        Assert.Contains("name=\"choice0\" value=\"delete\" checked", html);          // the default is set
        Assert.Contains("name=\"_confirms\" value=\"people.delete\"", html);          // still the step's own confirmation
        Assert.Empty(hook.Called);                                                  // a visit changes nothing

        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var (plain, admin2) = await StartAsync(db2);
        await using var __ = plain;
        var ann = await plain.AddPersonAsync("ann", "member");
        var bare = (await plain.VisitAsync($"/people/{ann.Id}/delete", admin2.Who)).Html;
        Assert.DoesNotContain("name=\"choice0\"", bare);
        Assert.Contains("name=\"_confirms\" value=\"people.delete\"", bare);
        Assert.Equal("/people", StartAppKit.Location((await plain.SendFormAsync($"/people/{ann.Id}/delete", admin2.Who, Press)).Response));          // and deletes as before
        Assert.Equal(0L, await RowsAsync(db2, ann.Id));
    }

    [Fact]
    public async Task A_key_the_hook_did_not_offer_is_refused_before_anything_is_deleted()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new Hook();
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        var page = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, ("choice0", "burn"), Press);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, page.Response.StatusCode);          // a form that is not valid, as every other page answers it
        Assert.Equal(1L, await RowsAsync(db, mia.Id));
        Assert.Empty(hook.Called);

        // the service itself says 400 (and a second field, which no hook asked, is refused too)
        var ct = TestContext.Current.CancellationToken;
        var delete = kit.App.Services.GetRequiredService<DeletePerson>();
        var scope = new RequestScope(kit.App.Services.GetRequiredService<DataSources>(), kit.App.Services.GetRequiredService<ICallerReader>(), kit.App.Services.GetRequiredService<ISessionGate>(), kit.App.Services.GetRequiredService<Permissions>());
        await using (scope)
        {
            await scope.ResolveCallerAsync(admin.Token, ct);
            scope.ConfirmByButton("people.delete");          // what the pipeline does for a press of a browser session; it serves one call
            var unknown = await scope.Run(delete, new DeletePersonInput(mia.Id, ["burn"]), ct);
            Assert.Equal(400, (int)unknown.Error!.Kind);
            Assert.Equal("choice0", Assert.Single(unknown.Error.Fields!).Key);
            scope.ConfirmByButton("people.delete");
            var extra = await scope.Run(delete, new DeletePersonInput(mia.Id, ["keep", "keep"]), ct);
            Assert.Equal(400, (int)extra.Error!.Kind);
        }
        Assert.Equal(1L, await RowsAsync(db, mia.Id));
        Assert.Empty(hook.Called);
    }

    [Fact]
    public async Task The_hook_is_called_once_with_the_chosen_key_after_the_delete_committed_and_gets_the_default_when_nothing_was_chosen()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var gone = new List<long>();
        var hook = new Hook(async person => gone.Add(await db.ScalarAsync<long>("select count(*) from users where id = $1", person)));
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var ann = await kit.AddPersonAsync("ann", "member");

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, ("choice0", "keep"), Press)).Response.StatusCode);
        Assert.Equal([(mia.Id, "keep")], hook.Called);
        Assert.Equal([0L], gone);                                                    // the row was already gone: the hook ran after the commit
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{ann.Id}/delete", admin.Who, Press)).Response.StatusCode);
        Assert.Equal([(mia.Id, "keep"), (ann.Id, "delete")], hook.Called);          // nothing chosen: the default, once more for the other person only
    }

    [Fact]
    public async Task The_hook_is_not_called_when_the_delete_fails()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new Hook();
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        // nobody deletes themselves (and the last administrator stays): the delete is refused, so nobody is told it happened
        var own = await kit.SendFormAsync($"/people/{admin.Id}/delete", admin.Who, ("choice0", "delete"), Press);
        Assert.Contains("You cannot do this to yourself.", StartAppKit.Plain(own.Html));
        Assert.Equal(1L, await RowsAsync(db, admin.Id));
        Assert.Empty(hook.Called);
        // a person who does not exist
        var none = await kit.SendFormAsync($"/people/{Guid.NewGuid()}/delete", admin.Who, ("choice0", "delete"), Press);
        Assert.NotEqual(HttpStatusCode.SeeOther, none.Response.StatusCode);
        Assert.Empty(hook.Called);
    }
    // ---- the veto (decision 588) ----

    /// <summary>A hook that vetoes with a text key (null: no veto) or throws, and remembers whom it was asked about and for whom.</summary>
    private sealed class VetoHook(string? reason, bool throws = false) : IPersonDeleting
    {
        public List<(Guid Person, Guid Admin)> Asked { get; } = [];
        public List<Guid> Deleted { get; } = [];
        public Func<Task>? Inside { get; set; }                                                 // what the hook does while it is asked (a change of a person of its own)
        public IReadOnlyList<PersonDeleteChoice> Choices(Guid personId) => [];                 // no choices: a hook may veto without asking anything
        public Task OnDeletedAsync(Guid personId, string chosenKey, CancellationToken ct) { Deleted.Add(personId); return Task.CompletedTask; }
        public async ValueTask<string?> VetoAsync(Guid personId, Caller admin, CancellationToken ct)
        {
            Asked.Add((personId, admin.UserId));
            if (Inside is not null) await Inside();
            if (throws) throw new InvalidOperationException("the hook broke");
            return reason;
        }
    }

    private static async Task<Result<None>> RunDeleteAsync(StartAppKit kit, RealPerson admin, Guid person)
    {
        var ct = TestContext.Current.CancellationToken;
        var sp = kit.App.Services;
        var scope = new RequestScope(sp.GetRequiredService<DataSources>(), sp.GetRequiredService<ICallerReader>(), sp.GetRequiredService<ISessionGate>(), sp.GetRequiredService<Permissions>());
        await using (scope)
        {
            await scope.ResolveCallerAsync(admin.Token, ct);
            scope.ConfirmByButton("people.delete");
            return await scope.Run(sp.GetRequiredService<DeletePerson>(), new DeletePersonInput(person), ct);
        }
    }

    [Fact]
    public async Task A_veto_refuses_the_delete_of_the_page_with_the_apps_words_and_deletes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new VetoHook("err.people.pending");                                          // any text key of the app: its words are shown
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        var page = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, Press);
        Assert.NotEqual(HttpStatusCode.SeeOther, page.Response.StatusCode);
        Assert.Contains("A person who waits is let in or turned away, not blocked.", StartAppKit.Plain(page.Html));
        Assert.Equal(1L, await RowsAsync(db, mia.Id));
        Assert.Equal([(mia.Id, admin.Id)], hook.Asked);                                         // asked with the person and the administrator
        Assert.Empty(hook.Deleted);                                                             // and nobody was told that the person is gone
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'person.deleted'"));
    }

    [Fact]
    public async Task A_veto_refuses_the_service_with_a_409_the_code_and_the_reason_key_whoever_calls_it()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new VetoHook("teacher.has_pupils");
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        var refused = await RunDeleteAsync(kit, admin, mia.Id);
        Assert.Equal(ErrorKind.Conflict, refused.Error!.Kind);
        Assert.Equal(409, refused.Error.Status);
        Assert.Equal("person.delete_vetoed", refused.Error.Code);
        Assert.Equal("teacher.has_pupils", refused.Error.TextKey);
        Assert.Equal(1L, await RowsAsync(db, mia.Id));
        Assert.Empty(hook.Deleted);
    }

    [Fact]
    public async Task Without_a_veto_the_person_is_deleted_and_the_default_of_a_hook_is_no_veto()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var asking = new VetoHook(null);
        var silent = new Hook();                                                                // overrides nothing: the default method says no veto
        var (kit, admin) = await StartAsync(db, asking, silent);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        Assert.True((await RunDeleteAsync(kit, admin, mia.Id)).Ok);
        Assert.Equal(0L, await RowsAsync(db, mia.Id));
        Assert.Equal([(mia.Id, admin.Id)], asking.Asked);
    }

    [Fact]
    public async Task A_hook_that_throws_refuses_too_and_the_first_veto_stops_the_rest()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var broken = new VetoHook(null, throws: true);
        var (kit, admin) = await StartAsync(db, broken);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        var refused = await RunDeleteAsync(kit, admin, mia.Id);
        Assert.Equal("person.delete_vetoed", refused.Error!.Code);
        Assert.Equal(409, refused.Error.Status);
        Assert.Null(refused.Error.TextKey);                                                     // no reason of the app: the base's own words
        Assert.Equal(1L, await RowsAsync(db, mia.Id));
        Assert.Empty(broken.Deleted);
        Assert.Contains("the hook broke", kit.Logs.All);                                        // the fault is in the log
        var page = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, Press);
        Assert.Contains("The app does not allow this person to be deleted.", StartAppKit.Plain(page.Html));
        Assert.Equal(1L, await RowsAsync(db, mia.Id));

        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var first = new VetoHook("a.no");
        var second = new VetoHook("b.no");
        var (kit2, admin2) = await StartAsync(db2, first, second);
        await using var __ = kit2;
        var ann = await kit2.AddPersonAsync("ann", "member");
        Assert.Equal("a.no", (await RunDeleteAsync(kit2, admin2, ann.Id)).Error!.TextKey);
        Assert.Empty(second.Asked);
    }

    [Fact]
    public async Task The_veto_is_not_asked_when_the_delete_is_refused_anyway()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new VetoHook(null);
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var own = await RunDeleteAsync(kit, admin, admin.Id);
        Assert.Equal("people.self", own.Error!.Code);
        Assert.Empty(hook.Asked);
    }

    [Fact]
    public async Task A_hook_may_change_a_person_while_it_is_asked_without_a_deadlock()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var hook = new VetoHook(null);
        var (kit, admin) = await StartAsync(db, hook);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var ann = await kit.AddPersonAsync("ann", "member");
        var people = kit.App.Services.GetRequiredService<PeopleService>();
        var who = await kit.Accounts.WhoAsync(admin.Token);
        // the hook asks the same service for a change that takes the lock the delete takes later: the hooks run before it
        hook.Inside = async () => Assert.True((await people.SetBlockedAsync(who, ann.Id, true, TestAccounts.Ip)).Ok);

        var done = await RunDeleteAsync(kit, admin, mia.Id).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.True(done.Ok);
        Assert.Equal(0L, await RowsAsync(db, mia.Id));
        Assert.Equal("blocked", await db.ScalarAsync<string>("select state from users where id = $1", ann.Id));
    }

    [Fact]
    public void One_path_deletes_a_person_and_it_asks_the_hooks_before_the_row_goes()
    {
        var files = Directory.GetFiles(Repo.Path_("src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).ToArray();
        string[] Names(string needle) => [.. files.Where(f => File.ReadAllText(f).Contains(needle, StringComparison.Ordinal)).Select(Path.GetFileName).Order()!];

        // the statement that removes a person: the store's own, and the refusal of a pending registration (a person who never had a session and so no data of an app)
        Assert.Equal(["RegistrationService.cs", "UserStore.cs"], Names("delete from users"));
        // the store's method is called from the people service and from nowhere else
        Assert.Equal(["PeopleService.cs"], Names("users.DeleteAsync("));
        Assert.Equal(["PeopleService.cs"], Names("PersonDeleteHooks.VetoAsync("));
        var people = File.ReadAllText(files.Single(f => Path.GetFileName(f) == "PeopleService.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(people, @"users\.DeleteAsync\("));
        Assert.True(people.IndexOf("PersonDeleteHooks.VetoAsync(", StringComparison.Ordinal) is > 0 and var asked && asked < people.IndexOf("users.DeleteAsync(", StringComparison.Ordinal), "the hooks are asked before the row goes");
        // the store's method is not public: an app cannot reach it around the veto
        Assert.False(typeof(Base.Accounts.UserStore).GetMethod("DeleteAsync")?.IsPublic ?? false);
    }
}
