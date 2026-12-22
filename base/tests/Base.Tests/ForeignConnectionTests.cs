using System.Net;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// Every connection of a request is counted, in every pool (PERF-02): an <c>Execute</c> service that opens its own connection, as an app that wraps its 0.x stores does,
/// is no longer invisible, and a page that does it must declare a <c>[Budget]</c> with its reason.
/// </summary>
public class ForeignConnectionTests
{
    /// <summary>An Execute service that takes its own connection from the write source and runs two statements, one trip each.</summary>
    public sealed class OwnConnection(DataSources data) : Service<None, int>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

        protected override async ValueTask<Result<int>> Run(Call<None> c)
        {
            await using var conn = await data.Write.OpenConnectionAsync(c.Ct);
            await using (var one = conn.Cmd(null, "select 1", [])) await one.ExecuteScalarAsync(c.Ct);
            await using var two = conn.Cmd(null, "select 2", []);
            return Convert.ToInt32(await two.ExecuteScalarAsync(c.Ct));
        }
    }

    /// <summary>The same through the read source: every pool is counted.</summary>
    public sealed class OwnReadConnection(DataSources data) : Service<None, int>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

        protected override async ValueTask<Result<int>> Run(Call<None> c)
        {
            await using var conn = await data.Read.OpenConnectionAsync(c.Ct);
            await using var one = conn.Cmd(null, "select 3", []);
            return Convert.ToInt32(await one.ExecuteScalarAsync(c.Ct));
        }
    }

    [Page("/probe-own-db", Permissions.Session)]
    public sealed class UndeclaredPage(OwnConnection own, OwnReadConnection read) : Page
    {
        public override async ValueTask Load(PageContext c) { await c.Run(own, default); await c.Run(read, default); }
        public override void Define(PageBody page) => page.Title("settings.title");
    }

    // the old store of the app is wrapped in an Execute service for now: it asks 3 times in all and says so (the reason stands here, where the budget is declared)
    [Page("/probe-own-db-declared", Permissions.Session)]
    [Budget(Calls = 3, Trips = 6)]
    public sealed class DeclaredPage(OwnConnection own, OwnReadConnection read) : Page
    {
        public override async ValueTask Load(PageContext c) { await c.Run(own, default); await c.Run(read, default); }
        public override void Define(PageBody page) => page.Title("settings.title");
    }

    [Page("/probe-no-db", Permissions.Session)]
    public sealed class NoDbPage : Page
    {
        public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
        public override void Define(PageBody page) => page.Title("settings.title");
    }

    private static Task<StartAppKit> StartAsync(TestDb db) => StartAppKit.StartAsync(db,
        configure: b =>
        {
            b.Services.AddSingleton<OwnConnection>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<OwnConnection>());
            b.Services.AddSingleton<OwnReadConnection>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<OwnReadConnection>());
        },
        map: app => app.MapPages(t => t == typeof(UndeclaredPage) || t == typeof(DeclaredPage) || t == typeof(NoDbPage), typeof(ForeignConnectionTests).Assembly));

    [Fact]
    public async Task An_execute_service_that_opens_its_own_connection_is_counted_in_connections_statements_and_trips()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var response = await kit.Client.SendAsync(kit.Get("/probe-own-db", member.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // the caller (1 trip on the request's read connection) + 2 statements on the write source's own connection + 1 on the read source's: three connections in two pools
        Assert.Equal("calls=2, trips=4, statements=4, wtrips=0, wstatements=0", StartAppKit.Numbers(response));
        Assert.Matches(@"conns=3, fconns=2, rtrips=0$", StartAppKit.Counts(response));
    }

    [Fact]
    public async Task A_page_that_reaches_the_database_through_an_execute_service_fails_the_budget_check_unless_it_declares_a_budget()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var undeclared = await kit.Client.SendAsync(kit.Get("/probe-own-db", member.Token));
        Assert.NotNull(StartAppKit.ForeignWork(undeclared));
        Assert.Contains("no [Budget]", StartAppKit.ForeignWork(undeclared));

        var declared = await kit.Client.SendAsync(kit.Get("/probe-own-db-declared", member.Token));
        Assert.Contains("declared=1", declared.Headers.GetValues("X-Base-Budget").Single());
        Assert.Matches(@"fconns=2, rtrips=0$", StartAppKit.Counts(declared));
        Assert.Null(StartAppKit.ForeignWork(declared));                      // a declared budget with its reason passes

        var none = await kit.Client.SendAsync(kit.Get("/probe-no-db", member.Token));
        Assert.Null(StartAppKit.ForeignWork(none));                          // a page that never reaches the database on its own is not affected
        Assert.Matches(@"conns=1, fconns=0, rtrips=0$", StartAppKit.Counts(none));
    }

    [Fact]
    public async Task Work_outside_a_request_is_not_counted_and_a_request_does_not_see_another_ones_work()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");
        var data = kit.App.Services.GetRequiredService<DataSources>();

        Assert.Null(RequestDb.Current);
        await using (var conn = await data.Write.OpenConnectionAsync(TestContext.Current.CancellationToken))      // start-up and background work: no request, no counter
        await using (var cmd = conn.Cmd(null, "select 1", [])) await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken);

        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => kit.Client.SendAsync(kit.Get("/probe-own-db-declared", member.Token))));
        Assert.All(both, r => Assert.Matches(@"fconns=2, rtrips=0$", StartAppKit.Counts(r)));       // four requests at once: each counts its own
    }
}
