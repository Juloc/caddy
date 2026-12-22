using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The button of a dangerous step is its confirmation (decision 465, AUTH-15): a form that names the purpose (<c>_confirms</c>) and is posted with the session's form token from the own origin confirms exactly that step, in that request, and the step runs in one press.
/// Never for a token, a hub statement or an API call, never without the form token, never for another purpose; a step that spends its proof uses the press up, and a refused call gives it back.
/// </summary>
public class ButtonConfirmTests
{
    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        var admin = await kit.AddRealPersonAsync("root", "admin");
        return (kit, admin);
    }

    private static async Task<string> HistoryAsync(TestDb db) =>
        string.Join('|', await db.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit where event = 'stepup.confirmed' order by at", r => r.GetString(0), TestContext.Current.CancellationToken));

    private static RequestScope ScopeOf(StartAppKit kit, ICallerReader reader) =>
        new(kit.App.Services.GetRequiredService<DataSources>(), reader, kit.App.Services.GetRequiredService<ISessionGate>(), kit.App.Services.GetRequiredService<Permissions>());

    [Fact]
    public async Task A_form_post_with_the_token_and_the_own_origin_confirms_and_runs_the_step_in_one_press()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        // the page's own form names the purpose, so the button is the confirmation
        var (_, html) = await kit.VisitAsync($"/people/{mia.Id}/delete", admin.Who);
        Assert.Contains("name=\"_confirms\" value=\"people.delete\"", html);

        var done = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, (StepUpRule.ButtonField, "people.delete"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/people", StartAppKit.Location(done.Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        // the press stands in the history with the purpose
        Assert.Equal("stepup.confirmed people.delete", await HistoryAsync(db));
    }

    [Fact]
    public async Task Without_the_form_token_or_from_a_foreign_origin_nothing_is_confirmed()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var url = $"/people/{mia.Id}/delete";
        KeyValuePair<string, string>[] press = [new(StepUpRule.ButtonField, "people.delete")];
        var ct = TestContext.Current.CancellationToken;

        // no token, and a foreign origin: the post is refused as any post (SEC-04)
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin.Who, null, press), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post(url, admin.Who, admin.Who.FormToken, press, origin: "https://evil.example"), ct)).StatusCode);
        // the header of a script passes the guard of the post but is no form token: the step is not confirmed, the same page asks "Really?" and nothing is deleted
        var scripted = await kit.Client.SendAsync(kit.Post(url, admin.Who, null, press, "default", null, (RequestChecks.Header, "1")), ct);
        Assert.Equal(HttpStatusCode.OK, scripted.StatusCode);
        Assert.Contains("id=\"really-form\"", await scripted.Content.ReadAsStringAsync(ct));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        Assert.Equal("", await HistoryAsync(db));
    }

    [Fact]
    public async Task A_token_caller_and_a_hub_statement_never_confirm()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var ct = TestContext.Current.CancellationToken;
        var delete = kit.App.Services.GetRequiredService<DeletePerson>();
        var session = (await kit.App.Services.GetRequiredService<ICallerReader>().ReadAsync(new SqlScope(kit.App.Services.GetRequiredService<DataSources>().Read), admin.Token, false, ct)).Caller!;
        var reader = kit.App.Services.GetRequiredService<ICallerReader>();

        foreach (var via in new[] { Via.Token, Via.Hub, Via.Rule })
        {
            await using var scope = ScopeOf(kit, reader);
            scope.UseCaller(session with { Via = via, FormToken = "" });
            scope.ConfirmByButton("people.delete");              // what a pipeline would do for a browser session; here it must change nothing
            var refused = await scope.Run(delete, mia.Id, ct);
            Assert.Equal(StepUpRule.NeededCode, refused.Error!.Code);
        }
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        Assert.Equal("", await HistoryAsync(db));

        // a call of the tool door with the person's real token: no form, so no press (the framework only counts a press of a page's post)
        var (token, _) = await MakeTokenAsync(db, admin.Id);
        await using var byToken = ScopeOf(kit, kit.App.Services.GetRequiredService<TokenCallerReader>());
        await byToken.ResolveCallerAsync(token, ct);
        byToken.ConfirmByButton("people.delete");
        Assert.Equal(StepUpRule.NeededCode, (await byToken.Run(delete, mia.Id, ct)).Error!.Code);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
    }

    private static async Task<(string Token, Guid Id)> MakeTokenAsync(TestDb db, Guid person)
    {
        await using var tx = await SqlTx.BeginAsync(db.Data, TestContext.Current.CancellationToken);
        var made = (await new AccessTokenStore(db.Data).CreateAsync(tx, person, person, "tool", 30, false, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken))!;
        await tx.CommitAsync(TestContext.Current.CancellationToken);
        return (made.Token, made.Id);
    }

    [Fact]
    public async Task A_confirmation_made_by_the_form_of_one_purpose_does_not_allow_another_purpose()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");

        // the form names another purpose: the delete is refused and the same page asks "Really?" for the delete, nothing is deleted or written
        var refused = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, (StepUpRule.ButtonField, "token.create"));
        Assert.Equal(HttpStatusCode.OK, refused.Response.StatusCode);
        Assert.Contains("name=\"_confirms\" value=\"people.delete\"", refused.Html);
        Assert.Contains("id=\"really-form\"", refused.Html);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        Assert.Equal("", await HistoryAsync(db));

        // and a press of one purpose never lets a second step of another purpose pass in the same request
        await using var scope = ScopeOf(kit, kit.App.Services.GetRequiredService<ICallerReader>());
        await scope.ResolveCallerAsync(admin.Token, TestContext.Current.CancellationToken);
        scope.ConfirmByButton("token.create");
        Assert.Equal(StepUpRule.NeededCode, (await scope.Run(kit.App.Services.GetRequiredService<DeletePerson>(), mia.Id, TestContext.Current.CancellationToken)).Error!.Code);
        var made = await scope.Run(kit.App.Services.GetRequiredService<CreateAccessToken>(), new NewAccessToken("one", 30, false), TestContext.Current.CancellationToken);
        Assert.True(made.Ok);
    }

    [Fact]
    public async Task A_press_is_used_up_by_the_step_and_a_refused_call_gives_it_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var create = kit.App.Services.GetRequiredService<CreateAccessToken>();
        await using var scope = ScopeOf(kit, kit.App.Services.GetRequiredService<ICallerReader>());
        await scope.ResolveCallerAsync(admin.Token, ct);
        scope.ConfirmByButton(CreateAccessToken.Purpose);

        // a call that the service refuses (no such person) rolls back its history line and gives the press back
        var refused = await scope.Run(create, new NewAccessToken("lost", 30, false, Guid.NewGuid()), ct);
        Assert.False(refused.Ok);
        Assert.NotEqual(StepUpRule.NeededCode, refused.Error!.Code);
        Assert.Equal("", await HistoryAsync(db));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from access_tokens"));

        // the next call passes with the same press and uses it up: a second one is asked to confirm again
        Assert.True((await scope.Run(create, new NewAccessToken("first", 30, false), ct)).Ok);
        Assert.Equal(StepUpRule.NeededCode, (await scope.Run(create, new NewAccessToken("second", 30, false), ct)).Error!.Code);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from access_tokens"));
        Assert.Equal("stepup.confirmed token.create", await HistoryAsync(db));
    }

    [Fact]
    public async Task A_press_is_good_for_exactly_one_call_so_a_second_call_of_the_same_purpose_needs_a_confirmation()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var mia = await kit.AddPersonAsync("mia", "member");
        var vic = await kit.AddPersonAsync("vic", "viewer");
        var delete = kit.App.Services.GetRequiredService<DeletePerson>();
        await using var scope = ScopeOf(kit, kit.App.Services.GetRequiredService<ICallerReader>());
        await scope.ResolveCallerAsync(admin.Token, ct);
        scope.ConfirmByButton("people.delete");

        Assert.True((await scope.Run(delete, mia.Id, ct)).Ok);
        Assert.Equal(StepUpRule.NeededCode, (await scope.Run(delete, vic.Id, ct)).Error!.Code);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", vic.Id));
        Assert.Equal("stepup.confirmed people.delete", await HistoryAsync(db));
    }

    [Fact]
    public async Task A_refused_step_that_is_no_write_leaves_no_history_line_and_gives_the_press_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var ct = TestContext.Current.CancellationToken;
        var mia = await kit.AddPersonAsync("mia", "member");
        var delete = kit.App.Services.GetRequiredService<DeletePerson>();
        Assert.Equal(Op.Execute, delete.Info.Op);
        await using var scope = ScopeOf(kit, kit.App.Services.GetRequiredService<ICallerReader>());
        await scope.ResolveCallerAsync(admin.Token, ct);
        scope.ConfirmByButton("people.delete");

        // nobody deletes themselves: the service refuses, so nothing is confirmed in the history
        var refused = await scope.Run(delete, admin.Id, ct);
        Assert.False(refused.Ok);
        Assert.NotEqual(StepUpRule.NeededCode, refused.Error!.Code);
        Assert.Equal("", await HistoryAsync(db));
        // the press is still there for the step the person meant, and that one is written once it returned Ok
        Assert.True((await scope.Run(delete, mia.Id, ct)).Ok);
        Assert.Equal("stepup.confirmed people.delete", await HistoryAsync(db));
    }

    private sealed class ThrowingHistory(Caller who) : ICallerReader, ISessionGate
    {
        public ValueTask<CallerRead> ReadAsync(SqlScope sql, string sessionToken, bool renew, CancellationToken ct) => ValueTask.FromResult(new CallerRead(who, null));
        public ValueTask<bool> HoldsAsync(SqlTx tx, Caller caller, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask RecordPressAsync(SqlTx? tx, Caller caller, string? ip, CancellationToken ct) => throw new InvalidOperationException("the history is down");
    }

    private sealed class Dangerous : Service<None, string>
    {
        public int Ran;
        public override ServiceInfo Info => new(Op.Execute, "things.write") { StepUp = "things.delete" };
        protected override ValueTask<Result<string>> Run(Call<None> c) { Ran++; return ValueTask.FromResult<Result<string>>("done"); }
    }

    [Fact]
    public async Task A_history_line_that_cannot_be_written_after_the_step_ran_does_not_give_the_press_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Npgsql.NpgsqlDataSource.Create("Host=192.0.2.1;Database=none;Username=none;Password=none;Timeout=1");       // never connected to
        var who = new Caller(Guid.NewGuid(), "member", "Test Person", "en", "auto", null, Guid.NewGuid(), "token", false, null);
        var sessions = new ThrowingHistory(who);
        await using var scope = new RequestScope(new DataSources(source, source), sessions, sessions, new Permissions(new Dictionary<string, string[]> { ["member"] = ["things.write"] }));
        await scope.ResolveCallerAsync("any", ct);
        var service = new Dangerous();
        scope.ConfirmByButton("things.delete");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Run(service, default, ct));
        Assert.Equal(1, service.Ran);                                                              // the step ran
        // the press was used: a second call asks to confirm again, it does not run on a press that is gone
        Assert.Equal(StepUpRule.NeededCode, (await scope.Run(service, default, ct)).Error!.Code);
        Assert.Equal(1, service.Ran);
    }
}
