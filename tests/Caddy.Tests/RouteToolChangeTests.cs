using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Caddy.Proxy;
using Caddy.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// What the route tools tell the base (TOOL-06): each change with before and after, a delete as an archived row, and the restore that puts it back. The journal is the one the tool door gives a write
/// (<see cref="WriteHooks.Journal"/>); a call without one is a page's and records nothing. Against the real database.
/// </summary>
public sealed class RouteToolChangeTests
{
    private static async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(PagesKit kit, Who who, TIn input, AiChangeJournal? journal) where TService : Service<TIn, TOut>
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(who.Token, default));
        if (journal is not null) request.NextWrite = new WriteHooks(Journal: journal);
        return await request.Run(scope.ServiceProvider.GetRequiredService<TService>(), input, default);
    }

    [Fact]
    public async Task A_tool_tells_what_it_changed_with_host_and_target_and_never_a_path_of_the_target_or_a_body()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("ada", "admin");
        await kit.AddDomainAsync("example.com");

        var made = new AiChangeJournal();
        var route = await RunAsync<StageRouteCreate, StageRouteIn, RouteData>(kit, admin, new StageRouteIn(Domain: "example.com", Label: "wiki", Kind: "proxy", UpstreamHost: "192.0.2.10", UpstreamPort: 8080), made);
        Assert.True(route.Ok);
        var create = Assert.Single(made.Changes);
        Assert.Equal(("create", "route", route.Value.Id.ToString("D")), (create.Kind, create.Entity, create.Id));
        Assert.Null(create.Before);
        Assert.Equal("wiki.example.com", (string?)create.After!["host"]);
        Assert.Equal("192.0.2.10:8080", (string?)create.After!["target"]);

        var changed = new AiChangeJournal();
        var update = await RunAsync<StageRouteUpdate, StageRouteIn, RouteData>(kit, admin, new StageRouteIn(Id: route.Value.Id, Kind: "redirect", RedirectTarget: "https://user:made-up@example.org/secret/path?token=abc"), changed);
        Assert.True(update.Ok);
        var change = Assert.Single(changed.Changes);
        Assert.Equal("update", change.Kind);
        Assert.Equal("192.0.2.10:8080", (string?)change.Before!["target"]);
        Assert.Equal("https://example.org", (string?)change.After!["target"]);
        Assert.DoesNotContain("secret", change.After!.ToJsonString());
        Assert.DoesNotContain("made-up", change.After!.ToJsonString());

        var switched = new AiChangeJournal();
        Assert.True((await RunAsync<StageRouteEnabled, ActiveChange, RouteData>(kit, admin, new ActiveChange(route.Value.Id, false), switched)).Ok);
        var off = Assert.Single(switched.Changes);
        Assert.True((bool)off.Before!["enabled"]!);
        Assert.False((bool)off.After!["enabled"]!);

        // a page's own call has no journal: nothing is recorded and the write still works
        Assert.True((await RunAsync<StageRouteEnabled, ActiveChange, RouteData>(kit, admin, new ActiveChange(route.Value.Id, true), null)).Ok);
    }

    [Fact]
    public async Task A_route_a_tool_deleted_is_archived_whole_and_the_restore_puts_it_back_once_under_its_old_id()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("ada", "admin");
        var guest = await kit.AddPersonAsync("gus", "viewer");
        await kit.AddDomainAsync("example.com");
        var route = (await RunAsync<StageRouteCreate, StageRouteIn, RouteData>(kit, admin, new StageRouteIn(Domain: "example.com", Label: "old", Kind: "answer", AnswerStatus: 200, AnswerBody: "hello"), null)).Value;

        var journal = new AiChangeJournal();
        Assert.True((await RunAsync<StageRouteDelete, ById, None>(kit, admin, new ById(route.Id), journal)).Ok);
        Assert.Empty(journal.Changes);                                  // the base records the delete itself from the archived row
        var kept = Assert.Single(journal.Archives);
        Assert.Equal(("route", route.Id.ToString("D")), (kept.Entity, kept.Id));
        Assert.Equal("hello", (string?)JsonNode.Parse(kept.Json)!["answerBody"]);   // the archive keeps the row whole, or the restore would put back another route
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from routes where id = $1", route.Id));

        Assert.False((await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, guest, kept, null)).Ok);                 // the person's permission counts
        Assert.Equal("route.restore_unreadable", (await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, admin, kept with { Json = "{\"id\":\"x\"}" }, null)).Error!.Code);
        Assert.Equal("route.restore_unreadable", (await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, admin, kept with { Json = kept.Json.Replace("\"answer\"", "\"custom\"") }, null)).Error!.Code);

        Assert.True((await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, admin, kept, null)).Ok);
        var back = await kit.Store.FindRouteAsync(route.Id);
        Assert.NotNull(back);
        Assert.Equal((route.Label, route.Kind, route.AnswerStatus, route.AnswerBody, route.DomainId), (back.Label, back.Kind, back.AnswerStatus, back.AnswerBody, back.DomainId));
        Assert.Equal("route.restore_exists", (await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, admin, kept, null)).Error!.Code);

        // the place was taken meanwhile: the restore says so and changes nothing
        Assert.True((await RunAsync<StageRouteDelete, ById, None>(kit, admin, new ById(route.Id), null)).Ok);
        Assert.True((await RunAsync<StageRouteCreate, StageRouteIn, RouteData>(kit, admin, new StageRouteIn(Domain: "example.com", Label: "old", Kind: "answer", AnswerStatus: 204), null)).Ok);
        Assert.Equal("route.duplicate", (await RunAsync<RestoreStagedRoute, AiArchived, None>(kit, admin, kept, null)).Error!.Code);
    }

    [Fact]
    public void The_archived_row_reads_back_as_the_same_route_and_a_text_that_is_no_route_is_refused()
    {
        var route = new RouteData(Guid.CreateVersion7(), Guid.CreateVersion7(), "wiki", "/docs", "proxy", 3, false, "inherit", "192.0.2.10", 8443, true, true, true, null, false, null, null, null, null, "a note", true);
        var back = RouteToolRecord.Read(RouteToolRecord.Row(route).ToJsonString());
        Assert.Equal(route, back);
        Assert.Null(RouteToolRecord.Read("not json"));
        Assert.Null(RouteToolRecord.Read("[]"));
        Assert.Null(RouteToolRecord.Read("{\"id\":\"" + route.Id + "\",\"domainId\":\"" + route.DomainId + "\",\"kind\":\"custom\"}"));
        Assert.Null(RouteToolRecord.Read("{\"id\":\"" + route.Id + "\",\"domainId\":\"" + route.DomainId + "\",\"kind\":\"proxy\",\"position\":\"x\"}"));
    }
}
