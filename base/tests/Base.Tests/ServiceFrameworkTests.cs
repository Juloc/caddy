using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Base.Tests;

/// <summary>
/// The areas and the third operation of the service framework (1.0 step 3), without a database: a service that is never given a connection never opens one.
/// A public service has no permission and gets no caller; an execute service gets neither a connection nor a transaction and is not counted in the trips.
/// </summary>
public class ServiceFrameworkTests
{
    private static readonly Caller Person = new(Guid.NewGuid(), "viewer", "Test Person", "de", "auto", null, Guid.NewGuid(), "token", false);

    /// <summary>Stands in for the accounts: any token is this person, and a write's check always holds.</summary>
    private sealed class Sessions(Caller? who) : ICallerReader, ISessionGate
    {
        public ValueTask<CallerRead> ReadAsync(SqlScope sql, string sessionToken, bool renew, CancellationToken ct) => ValueTask.FromResult(new CallerRead(who, null));
        public ValueTask<bool> HoldsAsync(SqlTx tx, Caller caller, CancellationToken ct) => ValueTask.FromResult(true);
        public ValueTask RecordPressAsync(Base.Data.SqlTx? tx, Caller caller, string? ip, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private static RequestScope Scope(Caller? signedIn)
    {
        // addresses that are never connected to: the tests below must not need a database
        var source = NpgsqlDataSource.Create("Host=192.0.2.1;Database=none;Username=none;Password=none;Timeout=1");
        var sessions = new Sessions(signedIn);
        return new RequestScope(new DataSources(source, source), sessions, sessions, new Permissions(new Dictionary<string, string[]> { ["viewer"] = ["things.read"] }));
    }

    private sealed class PublicExecute : Service<int, string>
    {
        public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

        protected override ValueTask<Result<string>> Run(Call<int> c) =>
            ValueTask.FromResult<Result<string>>($"{c.In}:{c.Client.Address}:{c.Client.UserAgent}");
    }

    private sealed class UserExecute(string permission) : Service<None, bool>
    {
        public override ServiceInfo Info => new(Op.Execute, permission);

        protected override ValueTask<Result<bool>> Run(Call<None> c) => ValueTask.FromResult<Result<bool>>(c.Caller.UserId == Person.UserId);
    }

    [Fact]
    public async Task A_public_execute_service_runs_without_a_session_gets_no_caller_and_costs_no_trip()
    {
        await using var scope = Scope(signedIn: null);
        scope.SetClient(new ClientInfo("192.0.2.9", "test agent"));
        var result = await scope.Run(new PublicExecute(), 7, TestContext.Current.CancellationToken);
        Assert.Equal("7:192.0.2.9:test agent", result.Value);
        Assert.Equal((1, 0, 0, 0), (scope.ServiceCalls, scope.Trips, scope.WriteTrips, scope.Statements));
    }

    [Fact]
    public async Task A_public_service_does_not_see_who_is_signed_in()
    {
        await using var scope = Scope(Person);
        await scope.ResolveCallerAsync("any", TestContext.Current.CancellationToken);
        Assert.NotNull(scope.Caller);
        var call = new Call<int>(1, null, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => call.Caller);
        Assert.Throws<InvalidOperationException>(() => call.UserId);
        Assert.Throws<InvalidOperationException>(() => call.Sql);
        Assert.Throws<InvalidOperationException>(() => call.Tx);
        Assert.True((await scope.Run(new PublicExecute(), 1, TestContext.Current.CancellationToken)).Ok);
    }

    [Fact]
    public async Task A_user_execute_service_needs_the_session_and_the_permission()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var none = Scope(signedIn: null))
            Assert.Equal(ErrorKind.Unauthorized, (await none.Run(new UserExecute("things.read"), default, ct)).Error!.Kind);

        await using var scope = Scope(Person);
        await scope.ResolveCallerAsync("any", ct);
        Assert.True((await scope.Run(new UserExecute("things.read"), default, ct)).Value);
        Assert.Equal(ErrorKind.Forbidden, (await scope.Run(new UserExecute("things.write"), default, ct)).Error!.Kind);
        // a session is all that Permissions.Session asks for, whatever the role
        Assert.True((await scope.Run(new UserExecute(Permissions.Session), default, ct)).Value);
        Assert.Equal(0, scope.Trips + scope.WriteTrips);
    }

    [Fact]
    public void A_service_names_its_area_and_a_permission_when_it_has_one()
    {
        Assert.Equal(Area.User, new ServiceInfo(Op.Read, "a.read").Area);
        Assert.Equal(Area.Admin, new ServiceInfo(Op.Write, "a.write", Area.Admin).Area);
        Assert.Equal(Area.Public, ServiceInfo.Public(Op.Execute).Area);
        Assert.Equal("", ServiceInfo.Public(Op.Read).Permission);
        Assert.Throws<ArgumentException>(() => new ServiceInfo(Op.Read, "", Area.User));
        Assert.Throws<ArgumentException>(() => new ServiceInfo(Op.Read, "a.read", Area.Public));
    }

    [Fact]
    public void An_execute_call_has_neither_a_read_connection_nor_a_transaction()
    {
        var call = new Call<int>(1, Person, TestContext.Current.CancellationToken, new ClientInfo("192.0.2.1", null));
        Assert.Equal(Person, call.Caller);
        Assert.Equal("192.0.2.1", call.Client.Address);
        Assert.Throws<InvalidOperationException>(() => call.Sql);
        Assert.Throws<InvalidOperationException>(() => call.Tx);
    }

    [Fact]
    public void The_permission_of_a_session_is_held_by_every_role_and_the_admin_holds_all()
    {
        var table = new Permissions(new Dictionary<string, string[]> { ["viewer"] = ["a.read"] });
        Assert.True(table.Has("viewer", "a.read"));
        Assert.False(table.Has("viewer", "a.write"));
        Assert.True(table.Has("viewer", Permissions.Session));
        Assert.True(table.Has("no-such-role", Permissions.Session));
        Assert.True(table.Has(Permissions.AdminRole, "anything"));
        Assert.False(table.Has("no-such-role", "a.read"));
    }

    /// <summary>A service that cannot name its permission (a public one says so on purpose, <see cref="ServiceInfo.Public"/>).</summary>
    private sealed class NoPermission : Service<None, bool>
    {
        public override ServiceInfo Info => new(Op.Read, "");

        protected override ValueTask<Result<bool>> Run(Call<None> c) => ValueTask.FromResult<Result<bool>>(true);
    }

    [Fact]
    public void A_service_without_a_permission_stops_the_start()
    {
        // SVC-01: VerifyServices makes every service once when the app starts, so a service that names no permission stops the start and is not found by the first request
        var bad = new ServiceCollection().AddSingleton<IService>(new NoPermission()).BuildServiceProvider();
        Assert.Throws<ArgumentException>(() => bad.VerifyServices());
        var good = new ServiceCollection().AddSingleton<IService>(new UserExecute("things.read")).AddSingleton<IService>(new PublicExecute()).BuildServiceProvider();
        good.VerifyServices();
    }
}
