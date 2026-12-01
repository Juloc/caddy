using Base.Core;
using Base.Data;

namespace Base.Service;

/// <summary>
/// One per request, made by the framework (scoped in DI). It resolves the caller once, owns the request's read scope and counts what the request
/// asked for. Pages and the JSON door both call services through it, so both are checked and counted the same way.
/// The order of a call: the caller, the permission (in memory), the input, the step-up proof, then a read on the one read connection or a write in its own transaction.
/// </summary>
public sealed class RequestScope(DataSources data, ICallerReader callers, ISessionGate gate, Permissions permissions, TimeProvider? clock = null, WriteNotifier? notifier = null, PersonRequestNotifier? personRequests = null) : IAsyncDisposable
{
    private bool _resolved;

    public Caller? Caller { get; private set; }

    /// <summary>The new value of the session cookie when the session was renewed while the caller was read; the page pipeline sends it back.</summary>
    public string? NewSessionToken { get; private set; }

    /// <summary>The address key and user agent of the client, set once when the request starts (see <see cref="IClientReader"/>).</summary>
    public ClientInfo Client { get; private set; }

    public void SetClient(ClientInfo client) => Client = client;

    public SqlScope Sql { get; } = new(data.Read);
    public int ServiceCalls { get; private set; }
    public int Trips => Sql.Trips;
    public int Statements => Sql.Statements;
    public TimeSpan DbTime => Sql.DbTime;

    /// <summary>Trips and statements of the write transactions of this request (each write call has its own; see <see cref="SqlTx"/>).</summary>
    public int WriteTrips { get; private set; }
    public int WriteStatements { get; private set; }

    /// <summary>The caller of the session token; asked once, the answer is kept. No token means no caller and no trip.</summary>
    public async ValueTask<Caller?> ResolveCallerAsync(string? sessionToken, CancellationToken ct)
    {
        if (_resolved) return Caller;
        _resolved = true;
        if (string.IsNullOrEmpty(sessionToken)) return null;
        var read = await callers.ReadAsync(Sql, sessionToken, ct);
        Caller = read.Caller;
        NewSessionToken = read.NewToken;
        return Caller;
    }

    /// <summary>Set by the host once the check of an <c>ApiDoor</c> passed for this request: only then does a service of the area <see cref="Area.Door"/> run. A page never sets it.</summary>
    public bool DoorPassed { get; private set; }

    public void MarkDoorPassed() => DoorPassed = true;

    public bool Allows(string permission) => Caller is { } c && permissions.Has(c.Role, permission);

    public ValueTask<Result<TOut>> Run<TIn, TOut>(Service<TIn, TOut> service, TIn input, CancellationToken ct)
    {
        var info = service.Info;
        // a public service needs no session and gets no caller, whoever happens to be signed in; a door service runs only behind the check of its door; any other one needs the caller and the permission (in memory)
        Caller? caller = null;
        if (info.Area == Area.Door && !DoorPassed) return ValueTask.FromResult<Result<TOut>>(Error.Unauthorized());
        if (info.Area is Area.User or Area.Admin)
        {
            if (Caller is not { } known) return ValueTask.FromResult<Result<TOut>>(Error.Unauthorized());
            if (!permissions.Has(known.Role, info.Permission)) return ValueTask.FromResult<Result<TOut>>(Error.Forbidden());
            // the input is checked first (as in 0.x, and it is pure: no database, no side effect), so a wrong input is told as wrong and never asks for a proof
            if (service.Check(input) is { } wrong) return ValueTask.FromResult<Result<TOut>>(wrong);
            // a dangerous step asks for a proof of the last minutes before anything is read or written (AUTH-15): refused with its own code, so the page can lead to the confirm page and back
            if (info.StepUp is { } purpose && !StepUpRule.IsFresh(known.ConfirmedAt, (clock ?? TimeProvider.System).GetUtcNow()))
                return ValueTask.FromResult<Result<TOut>>(StepUpRule.Needed(purpose));
            caller = known;
        }
        else if (service.Check(input) is { } invalid) return ValueTask.FromResult<Result<TOut>>(invalid);
        ServiceCalls++;
        return info.Op switch
        {
            Op.Write => RunWrite(service, input, caller, ct),
            Op.Execute => service.Execute(new Call<TIn>(input, caller, ct, Client).WithWrote(() => PublishWrite(service.GetType(), caller))),
            _ => service.Execute(new Call<TIn>(input, caller, Sql, ct, Client)),
        };
    }

    /// <summary>Tells the live listeners that a write committed (the same news the framework sends after a <see cref="Op.Write"/> service): for an <see cref="Op.Execute"/> service that wrote through its own transaction, called as <c>c.Wrote()</c> after its commit.</summary>
    private void PublishWrite(Type service, Caller? caller) => notifier?.Publish(new WriteDone(service, caller?.UserId));

    /// <summary>
    /// One call, one transaction: begin, check that the session and the role still hold (AUTH-12; a public service has no session to check), run the service,
    /// then commit on a success and roll back on an error result or an exception.
    /// </summary>
    private async ValueTask<Result<TOut>> RunWrite<TIn, TOut>(Service<TIn, TOut> service, TIn input, Caller? caller, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(data.Write, ct);
        try
        {
            Result<TOut> result;
            if (caller is not null && !await gate.HoldsAsync(tx, caller, ct)) result = Error.Unauthorized();
            else result = await service.Execute(new Call<TIn>(input, caller, tx, ct, Client));
            if (result.Ok) { await tx.CommitAsync(ct); PublishWrite(service.GetType(), caller); }
            else await tx.RollbackAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
        finally
        {
            WriteTrips += tx.Trips;
            WriteStatements += tx.Statements;
        }
    }

    /// <summary>
    /// The end of the request (the host disposes the scope after the answer has gone out): tells <see cref="PersonRequestNotifier"/> that a signed-in person's request was answered. The hand-over is a write into a bounded queue, never awaited,
    /// and guarded by its own try, so nothing the hook does can fail or slow the request.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (Caller is { } person && personRequests is not null)
        {
            try { personRequests.Publish(new PersonRequest(person.UserId, Client)); }
            catch { /* the hook must never fail the request */ }
        }
        return Sql.DisposeAsync();
    }
}
