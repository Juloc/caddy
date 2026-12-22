using Base.Accounts;

namespace Base.Tests;

/// <summary>The public read of the link between a person and the hub (decision 579) against a real PostgreSQL: a sub only for an active person who has one.</summary>
public class HubPeopleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_person_gives_their_sub_and_the_active_people_with_a_sub_are_listed_by_name()
    {
        await using var db = await TestDb.CreateAsync();
        var users = new UserStore(db.Data, new SecretBox(TestKeys.Key));
        var hub = new HubPeople(db.Data);
        var ben = (await users.CreateHubPersonAsync("ben", "member", "sub-ben", Ct))!;
        var anna = (await users.CreateHubPersonAsync("anna", "admin", "sub-anna", Ct))!;
        var local = await users.CreateAsync("lena", "!no-password-matches-this", "made-up-secret", confirmed: true, [], ["member"], replacePending: false, Ct);
        var blocked = (await users.CreateHubPersonAsync("carl", "member", "sub-carl", Ct))!;
        await users.SetStateAsync(blocked.Id, PersonState.Blocked, Ct);
        var invited = await users.CreateInvitedAsync("dora", "member", Ct);

        Assert.Equal("sub-anna", await hub.SubOfAsync(anna.Id, Ct));
        Assert.Equal("sub-ben", await hub.SubOfAsync(ben.Id, Ct));
        Assert.Null(await hub.SubOfAsync(local.Id, Ct));                  // signs in locally: no sub
        Assert.Null(await hub.SubOfAsync(blocked.Id, Ct));                // blocked: none
        Assert.Null(await hub.SubOfAsync(invited.Id, Ct));
        Assert.Null(await hub.SubOfAsync(Guid.NewGuid(), Ct));            // no such person

        Assert.Equal([new HubPerson(anna.Id, "sub-anna"), new HubPerson(ben.Id, "sub-ben")], await hub.ActiveAsync(Ct));
        await users.SetStateAsync(blocked.Id, PersonState.Active, Ct);
        Assert.Equal(["sub-anna", "sub-ben", "sub-carl"], (await hub.ActiveAsync(Ct)).Select(p => p.Sub));
    }
}
