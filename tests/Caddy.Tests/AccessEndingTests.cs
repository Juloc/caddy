using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// What only Caddy knows of a person are the gate sessions and tickets; both hang on the base session, so base's one ending of a person's access takes them in the same transaction
/// and Caddy needs no hook of its own (TEST-01).
/// </summary>
public class AccessEndingTests
{
    [Fact]
    public async Task A_person_whose_access_ends_keeps_no_gate_session_and_no_ticket()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var second = await kit.AddAsync("Test Second", "admin");
        var session = await kit.Data.ScalarAsync<Guid>("select id from sessions where user_id = $1", default, second.Id);
        await kit.Data.ExecAsync("insert into gate_sessions (token_hash, user_id, base_session_id, host, expires_at) values ('\\x01', $1, $2, 'p.example.com', now() + interval '1 hour')", default, second.Id, session);
        await kit.Data.ExecAsync("insert into gate_handoffs (token_hash, user_id, base_session_id, host, return_path, nonce_hash, expires_at) values ('\\x02', $1, $2, 'p.example.com', '/', '\\x03', now() + interval '1 minute')", default, second.Id, session);

        var people = kit.App.Services.GetRequiredService<PeopleService>();
        Assert.True((await people.SetBlockedAsync(new SessionIdentity(admin.Id, "Test Admin", ["admin"], "", null, Guid.Empty), second.Id, true, "192.0.2.1")).Ok);

        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select (select count(*) from gate_sessions) + (select count(*) from gate_handoffs)", default));
    }
}
