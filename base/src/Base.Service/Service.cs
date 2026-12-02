using Base.Core;
using Base.Data;

namespace Base.Service;

/// <summary>
/// What a service does with the database. <see cref="Read"/>: statements on the request's read connection. <see cref="Write"/>: one transaction of its own.
/// <see cref="Execute"/>: the framework opens no transaction and gives no SQL handle; the logic underneath owns its statements and connections. It exists for what must
/// not sit inside an open transaction or hold a connection of the request: a password hash (about 200 ms and 64 MiB), a call to another server. Such a service is exempt
/// from the trip budgets (PERF-01, PERF-02: the scope cannot count what it does not see) and says why in a comment.
/// </summary>
public enum Op { Read, Write, Execute }

/// <summary>
/// Who may call a service. <see cref="Public"/>: nobody needs a session; the service has no permission and gets no caller. <see cref="User"/>: a session and the permission.
/// <see cref="Admin"/>: the same check as User; kept apart so a reader of the code sees which services only administrators run (the permission still decides).
/// <see cref="Door"/>: a caller that proves itself with a key instead of a session (SEC-07): the check of an <c>ApiDoor</c> of the app, run by the host's <see cref="ServiceEndpointAttribute"/> mapping before the service; no caller, no permission.
/// <see cref="System"/>: start and background work, callable only from inside the server; it is never mapped to an address (a <see cref="ServiceEndpointAttribute"/> on one stops the start).
/// </summary>
public enum Area { Public, User, Admin, Door, System }

/// <summary>
/// What a service is: a read, a write or an execute, who may call it, and the permission it needs. A service of the area User or Admin without a permission
/// cannot be made, so it stops the start; a Public one has none.
/// </summary>
public readonly record struct ServiceInfo
{
    public Op Op { get; }
    public Area Area { get; }
    public string Permission { get; }

    /// <summary>
    /// The purpose of a dangerous step (<c>people.delete</c>, a short key of the app): the service then runs only while the session was confirmed in the last five minutes (AUTH-15, <see cref="StepUpRule"/>), else the
    /// call is refused with <c>stepup.needed</c> before anything is read or written, and a page sends the person to confirm and back. Null: no confirmation asked (the default).
    /// </summary>
    public string? StepUp { get; init; }

    /// <summary>
    /// With <see cref="StepUp"/>: the proof is USED UP by this call, so one confirmation is one step (a grant of a key, AUTH-15, CONTRACT-03). The framework clears the session's confirmation inside the call's own transaction, before the
    /// service runs: a call that fails, or whose service returns an error, rolls it back, so a refused request costs no proof; two calls with the same proof cannot both pass. Only for a <see cref="Op.Write"/> service that names a step-up
    /// (anything else stops the start).
    /// </summary>
    public bool SpendsProof { get; init; }

    public ServiceInfo(Op op, string permission, Area area = Area.User)
    {
        if (area is Area.Public or Area.Door or Area.System) throw new ArgumentException($"A {area} service has no permission: use ServiceInfo.{area}.", nameof(area));
        if (string.IsNullOrWhiteSpace(permission)) throw new ArgumentException("A service names its permission.", nameof(permission));
        Op = op;
        Area = area;
        Permission = permission;
    }

    private ServiceInfo(Op op, Area area)
    {
        Op = op;
        Area = area;
        Permission = "";
    }

    /// <summary>A service that needs no session and no permission (the door: sign-in, setup). It gets no caller.</summary>
    public static ServiceInfo Public(Op op) => new(op, Area.Public);

    /// <summary>A service for a caller that proves itself with a key of the app's <c>Doors</c> (SEC-07), not with a session. It gets no caller and runs only after the host's door check passed.</summary>
    public static ServiceInfo Door(Op op) => new(op, Area.Door);

    /// <summary>A service of the server itself (start, background work): no session, no permission, never mapped to an address.</summary>
    public static ServiceInfo System(Op op) => new(op, Area.System);
}

/// <summary>
/// Where the request comes from: the key of the client address (for lockouts and the list of devices; an IPv6 counts as its /64), the real address itself and the user agent.
/// <see cref="Ip"/> is the address the connection has after <c>ProxyTrust</c> ran: the forwarded address when the request came from a trusted proxy, else the address of the connection;
/// never a raw header (an untrusted caller cannot say who it is), null when there is none. A service that must know the real address ("this change would block you out") reads it here.
/// Set once per request in the <see cref="RequestScope"/>.
/// </summary>
public readonly record struct ClientInfo(string Address, string? UserAgent, string? Ip = null)
{
    /// <summary>The text of an address as a person writes it: an IPv4 address inside an IPv6 one (<c>::ffff:192.0.2.1</c>) is the IPv4 address.</summary>
    public static string? Plain(System.Net.IPAddress? address) => address is null ? null : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
}

/// <summary>Reads <see cref="ClientInfo"/> from a request. The web host registers the one that uses the address key of the accounts; without one the plain remote address is used.</summary>
public interface IClientReader
{
    ClientInfo Read(Microsoft.AspNetCore.Http.HttpContext ctx);
}

/// <summary>The input of a service that needs none.</summary>
public readonly record struct None;

/// <summary>
/// Everything a service gets for one call. The scope travels as a parameter, not in a static, so the data flow can be read.
/// A read service gets <see cref="Sql"/> (reads only, on the request's read connection); a write service gets <see cref="Tx"/> (its own transaction)
/// and reads through it too. An execute service gets neither. The other handles are not there: asking for them throws, so a read service never holds a way to write.
/// A public service gets no caller: asking for it throws.
/// </summary>
public readonly struct Call<TIn>
{
    private readonly SqlScope? _sql;
    private readonly SqlTx? _tx;
    private readonly Caller? _caller;
    private readonly Action? _wrote;

    private Call(Call<TIn> from, Action wrote)
    {
        In = from.In;
        _caller = from._caller;
        _sql = from._sql;
        _tx = from._tx;
        Ct = from.Ct;
        Client = from.Client;
        _wrote = wrote;
    }

    public Call(TIn input, Caller? caller, SqlScope sql, CancellationToken ct, ClientInfo client = default)
    {
        In = input;
        _caller = caller;
        _sql = sql;
        _tx = null;
        Ct = ct;
        Client = client;
    }

    public Call(TIn input, Caller? caller, SqlTx tx, CancellationToken ct, ClientInfo client = default)
    {
        In = input;
        _caller = caller;
        _sql = null;
        _tx = tx;
        Ct = ct;
        Client = client;
    }

    /// <summary>An execute service: no connection and no transaction of the framework.</summary>
    public Call(TIn input, Caller? caller, CancellationToken ct, ClientInfo client = default)
    {
        In = input;
        _caller = caller;
        _sql = null;
        _tx = null;
        Ct = ct;
        Client = client;
    }

    public TIn In { get; }

    /// <summary>Who asks. A public service has none (it throws): it must not depend on who happens to be signed in.</summary>
    public Caller Caller => _caller ?? throw new InvalidOperationException("A public service gets no caller.");
    public Guid UserId => Caller.UserId;
    public CancellationToken Ct { get; }

    /// <summary>The address key and user agent of the client.</summary>
    public ClientInfo Client { get; }

    internal Call<TIn> WithWrote(Action wrote) => new(this, wrote);

    /// <summary>
    /// An <see cref="Op.Execute"/> service that wrote through its own transaction says so after the commit, so the live listeners hear of it as they do after an <see cref="Op.Write"/> service (which the framework tells itself).
    /// Call it once, only after the commit; it never throws. A read or write service must not call it (it throws: the framework tells for a write, a read changed nothing).
    /// </summary>
    public void Wrote()
    {
        if (_wrote is null) throw new InvalidOperationException("Only an execute service tells its own writes (the framework tells after the commit of a write service; a read service changed nothing).");
        _wrote();
    }

    /// <summary>The read connection of the request. Only a read service has it.</summary>
    public SqlScope Sql => _sql ?? throw new InvalidOperationException("Only a read service has c.Sql (a write service uses c.Tx, an execute service has neither).");

    /// <summary>The transaction of this call. Only a write service has it.</summary>
    public SqlTx Tx => _tx ?? throw new InvalidOperationException("Only a write service has c.Tx (a read service cannot write, an execute service has neither).");
}

/// <summary>What the framework knows of a service without its types (the start checks every one).</summary>
public interface IService
{
    ServiceInfo Info { get; }
}

/// <summary>
/// The only door into the backend: one class, one operation. An expected failure is a <see cref="Result{T}"/>, never an exception (CODE-04).
/// A service is a singleton and keeps no state of a request. Call it through <see cref="RequestScope.Run{TIn, TOut}"/>, which checks the permission first.
/// </summary>
public abstract class Service<TIn, TOut> : IService
{
    public abstract ServiceInfo Info { get; }

    protected abstract ValueTask<Result<TOut>> Run(Call<TIn> c);

    /// <summary>
    /// Checks the input before anything is asked of the database (the third step of the framework's order): null when it is fine, else the error that
    /// names each wrong field (<see cref="Validator"/>). An invalid input costs no connection and no transaction.
    /// </summary>
    protected virtual Error? Validate(TIn input) => null;

    internal Error? Check(TIn input) => Validate(input);

    internal ValueTask<Result<TOut>> Execute(Call<TIn> c) => Run(c);
}

/// <summary>
/// Marks a service that something other than a page calls (a phone app, another server): the host maps it to <c>METHOD /api/...</c> with the same guard as a page (the session and the permission, for a changing request the Origin and
/// <c>X-Base: 1</c>, a body limit, a step-up the service declares), the input and the answer as JSON, an error as its code plus an English message (I18N-02). A service of the area <see cref="Area.Door"/> must lie under a door of the app's
/// <c>Doors</c>; a service of the area <see cref="Area.System"/> must not carry this at all. Every address it maps is on the one list a test compares (<c>RawDoors</c> and <c>ServiceEndpoints.Declared</c>).
/// For a GET the input is read from the query (the values as text or number); any other method reads a JSON body.
/// </summary>
/// <param name="method">GET, POST, PUT, PATCH or DELETE.</param>
/// <param name="path">Starts with <c>/api/</c>; segments of letters, digits, dash and underscore. A segment may be a route value, <c>{id}</c>: it binds to the property <c>Id</c> of the input record (any case), typed by that property (a value that does
/// not parse is a 404, as for no such address); the body or query must not name it with another value (a mismatch is refused with 400, the route wins when they agree). A route value without such a property stops the start.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class ServiceEndpointAttribute(string method, string path) : Attribute
{
    public const int DefaultMaxBody = 64 * 1024;

    public string Method { get; } = method;
    public string Path { get; } = path;

    /// <summary>The largest body in bytes. Above the default it counts only for a caller who passed the session and the permission, so an anonymous request never gets the larger limit (SEC-04). Under a door the door's own limit counts.</summary>
    public int MaxBody { get; init; } = DefaultMaxBody;
}
