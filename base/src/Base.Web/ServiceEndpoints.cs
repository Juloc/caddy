using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Base.Core;
using Base.Service;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace Base.Web;

/// <summary>One address a service is mapped to by <see cref="ServiceEndpointAttribute"/>: the method, the path, the class and its area.</summary>
public sealed record DeclaredEndpoint(string Method, string Path, Type Service, Area Area);

/// <summary>
/// The JSON door of a service (design 1.0, section 9, risk 8): a service that something other than a page calls carries <see cref="ServiceEndpointAttribute"/> and is mapped here, guarded the way a page is (SEC-03, SEC-04) and
/// answering the way 0.x answered under <c>/api</c>: JSON in and out by <c>System.Text.Json</c> (camel case, nothing written for a null), an error as <c>{"error": code, "message": English, "fields": ...}</c> with the status of its kind (I18N-02).
/// Everything this maps is on the list <see cref="Declared"/> gives, which a test compares with the endpoints the host really maps, together with <see cref="RawDoors.All"/>: an endpoint nobody listed, or a listed one that is not mapped, is red.
/// The order of a request, the same as a page's and before anything is asked of the database: the Origin and <c>X-Base: 1</c> of a changing request (a session or public endpoint), the size of the body, the session and the permission, then the body is read,
/// the input checked, the step-up asked for (<c>stepup.needed</c> with its purpose, as 0.x), the service run. Under a door (<see cref="Area.Door"/>) neither the Origin nor the cookie plays a part: the door's own check runs first, with its limit.
/// </summary>
public static class ServiceEndpoints
{
    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    internal static readonly JsonSerializerOptions Json = MakeJson();

    private static JsonSerializerOptions MakeJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };
        options.MakeReadOnly(populateMissingResolver: true);          // the route values read the type's metadata at start (RouteBinding)
        return options;
    }

    /// <summary>
    /// Every service the container knows that carries <see cref="ServiceEndpointAttribute"/> (the services of the base and of the app are registered from their assemblies, a test adds its own), in the order found. A wrong declaration stops the
    /// start with a sentence that says what is wrong.
    /// </summary>
    public static IReadOnlyList<DeclaredEndpoint> Declared(IServiceProvider services, IReadOnlyList<ApiDoor> doors) => Declared(services.GetServices<IService>(), doors);

    public static IReadOnlyList<DeclaredEndpoint> Declared(IEnumerable<IService> services, IReadOnlyList<ApiDoor> doors)
    {
        var found = new List<DeclaredEndpoint>();
        foreach (var service in services)
            if (service.GetType().GetCustomAttribute<ServiceEndpointAttribute>() is { } at)
                found.Add(new DeclaredEndpoint(at.Method.ToUpperInvariant(), at.Path, service.GetType(), service.Info.Area));
        return Check(found, doors);
    }

    private static (Type In, Type Out)? ServiceTypes(Type t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(Service<,>)) return (b.GenericTypeArguments[0], b.GenericTypeArguments[1]);
        return null;
    }

    private static IReadOnlyList<DeclaredEndpoint> Check(List<DeclaredEndpoint> found, IReadOnlyList<ApiDoor> doors)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in found)
        {
            var name = e.Service.Name;
            if (!Methods.Contains(e.Method)) throw new InvalidOperationException($"{name}: the method '{e.Method}' is not one of {string.Join(", ", Methods)}.");
            if (!e.Path.StartsWith("/api/", StringComparison.Ordinal) || e.Path.Length == 5 || e.Path.EndsWith('/') || e.Path.Contains("//") || e.Path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '{' or '}')))
                throw new InvalidOperationException($"{name}: the path '{e.Path}' must start with /api/ and be a plain path of segments (letters, digits, dash, underscore; a route value is a whole segment {{name}}).");
            RouteBinding.Plan(ServiceTypes(e.Service)!.Value.In, e.Path, name, Json);          // a route value with no property to bind to stops the start
            if (e.Area == Area.System) throw new InvalidOperationException($"{name} is a System service: it is only called from inside the server and is never mapped to an address.");
            if (RawDoors.Reserved.Any(path => string.Equals(path, e.Path, StringComparison.OrdinalIgnoreCase) || RouteBinding.Shape(path) == RouteBinding.Shape(e.Path))) throw new InvalidOperationException($"{name}: the path '{e.Path}' is one of the raw doors of the base.");
            if (!seen.Add(e.Method + " " + RouteBinding.Shape(e.Path))) throw new InvalidOperationException($"{name}: {e.Method} {e.Path} is declared twice.");
            var door = doors.FirstOrDefault(d => d.Covers(e.Path));
            if (e.Area == Area.Door && door is null) throw new InvalidOperationException($"{name} is a Door service but '{e.Path}' lies under none of the app's Doors.");
            if (e.Area != Area.Door && door is not null) throw new InvalidOperationException($"{name}: '{e.Path}' lies under the door '{door.Prefix}', where only Door services may be (the door skips the session).");
        }
        return found;
    }

    /// <summary>Maps every declared service. Called by <c>MapBase</c>.</summary>
    public static IEndpointRouteBuilder MapServiceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var sp = endpoints.ServiceProvider;
        var options = sp.GetRequiredService<BaseAppOptions>();
        var app = sp.GetRequiredService<AppId>();
        foreach (var e in Declared(sp, options.Doors))
        {
            var (tin, tout) = ServiceTypes(e.Service)!.Value;
            var at = e.Service.GetCustomAttribute<ServiceEndpointAttribute>()!;
            var service = sp.GetRequiredService(e.Service);
            var door = options.Doors.FirstOrDefault(d => d.Covers(e.Path));
            var handler = (IEndpointHandler)Activator.CreateInstance(typeof(Handler<,>).MakeGenericType(tin, tout), service, at, door, app, sp.GetService<IClientReader>())!;
            endpoints.MapMethods(e.Path, [e.Method], handler.HandleAsync).ExcludeFromDescription();
        }
        return endpoints;
    }

    internal interface IEndpointHandler
    {
        Task HandleAsync(HttpContext ctx);
    }

    private sealed class Handler<TIn, TOut>(Service<TIn, TOut> service, ServiceEndpointAttribute at, ApiDoor? door, AppId app, IClientReader? clients) : IEndpointHandler
    {
        private readonly ServiceInfo _info = service.Info;
        private readonly RouteBinding _route = RouteBinding.Plan(typeof(TIn), at.Path, service.GetType().Name, Json);
        private readonly bool _changes = !HttpMethods.IsGet(at.Method);

        public async Task HandleAsync(HttpContext ctx)
        {
            var request = ctx.Request;
            Base.Service.SecurityHeaders.Apply(ctx);
            ctx.Response.Headers.CacheControl = "no-store";
            var ct = ctx.RequestAborted;
            var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
            scope.Enter();
            scope.SetClient(clients?.Read(ctx) ?? new ClientInfo(ctx.Connection.RemoteIpAddress?.ToString() ?? "?", request.Headers.UserAgent.ToString(), ClientInfo.Plain(ctx.Connection.RemoteIpAddress)));
            long max = Math.Min(at.MaxBody, ServiceEndpointAttribute.DefaultMaxBody);

            if (_info.Area == Area.Door)
            {
                // an own door (SEC-07): its limit, then its check; no Origin, no X-Base, no cookie, no caller
                max = door!.MaxBodyBytes;
                if (!LimitBody(ctx, max)) { await HttpErrors.WriteAsync(ctx, TooLarge); return; }
                // DoorGuard (the middleware of UseBase) has run this very check already and marked the scope; a host without it runs it here, so no way in skips it
                if (!scope.DoorPassed)
                {
                    bool pass;
                    try { pass = await door.Check(ctx); }
                    catch (Exception e) when (e is not OperationCanceledException and not BadHttpRequestException) { pass = false; }     // a check that fails never lets anybody in
                    if (!pass) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return; }
                    scope.MarkDoorPassed();
                }
            }
            else
            {
                // SEC-04: a changing request comes from the app's own page (a custom header a foreign page cannot send without a preflight, and an Origin of this host), by headers alone
                if (_changes && (request.Headers[RequestChecks.Header] != "1" || !RequestChecks.SameOrigin(request) || !RequestChecks.FetchSiteOk(request))) { await HttpErrors.WriteAsync(ctx, Refused); return; }
                // before the caller is known a declared length up to the endpoint's own limit is not refused (the refusal would come before the session and the permission were looked at, so a
                // larger limit could never be reached); the stream stays cut at the default until the caller is allowed, and nothing of the body is read before
                if (!LimitBody(ctx, max, _info.Area != Area.Public ? at.MaxBody : max)) { await HttpErrors.WriteAsync(ctx, TooLarge); return; }
                if (_info.Area != Area.Public)
                {
                    var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(app, request.IsHttps)], ct);
                    if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, request.IsHttps), fresh, Cookies.Options(request, TimeSpan.FromDays(Cookies.SessionDays)));
                    if (caller is null) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return; }
                    if (!scope.Allows(_info.Permission)) { await HttpErrors.WriteAsync(ctx, Error.Forbidden()); return; }
                    // a larger limit the endpoint declares counts only behind a session and the permission: an anonymous caller never gets it
                    if (at.MaxBody > max) { max = at.MaxBody; if (!LimitBody(ctx, max)) { await HttpErrors.WriteAsync(ctx, TooLarge); return; } }
                }
            }

            (RouteBinding.Slot Slot, string Text, object Value)[] bound = [];
            if (_route.Any && !_route.TryRead(request.RouteValues, out bound)) { await HttpErrors.WriteAsync(ctx, Error.NotFound()); return; }          // a value that does not parse is no such address

            TIn input;
            try { input = await ReadInputAsync(request, bound, ct); }
            catch (RouteMismatch e) { await HttpErrors.WriteAsync(ctx, Error.Invalid("invalid", e.Message)); return; }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { await HttpErrors.WriteAsync(ctx, TooLarge); return; }
            catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidDataException or NotSupportedException) { await HttpErrors.WriteAsync(ctx, Error.Invalid("invalid", "The input is not valid JSON of the expected shape.")); return; }
            if (input is null && typeof(TIn) != typeof(None)) { await HttpErrors.WriteAsync(ctx, Error.Invalid("invalid", "The input is missing.")); return; }

            var result = await scope.Run(service, input!, ct);
            if (!result.Ok) { await HttpErrors.WriteAsync(ctx, result.Error!); return; }
            if (typeof(TOut) == typeof(None)) { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return; }
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            await JsonSerializer.SerializeAsync(ctx.Response.Body, result.Value, Json, ct);
        }

        /// <summary>The body is cut off at the limit however it is sent (a declared length over it is refused at once).</summary>
        private static bool LimitBody(HttpContext ctx, long max) => LimitBody(ctx, max, max);

        /// <summary>The stream is cut at <paramref name="max"/>; a declared length is refused only above <paramref name="declaredMax"/> (never below <paramref name="max"/>).</summary>
        private static bool LimitBody(HttpContext ctx, long max, long declaredMax)
        {
            var request = ctx.Request;
            if (request.ContentLength > Math.Max(max, declaredMax)) return false;
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = max;
            if (request.Body is not LimitedBody) request.Body = new LimitedBody(request.Body, max);
            else request.Body = new LimitedBody(((LimitedBody)request.Body).Inner, max);
            return true;
        }

        private sealed class RouteMismatch(string message) : Exception(message);

        private async ValueTask<TIn> ReadInputAsync(HttpRequest request, (RouteBinding.Slot Slot, string Text, object Value)[] bound, CancellationToken ct)
        {
            if (typeof(TIn) == typeof(None)) return default!;
            if (_route.Any)
            {
                // the values of the address are put into the input: the body (or the query) may name them again, but only with the same value
                JsonObject node;
                if (!_changes)
                {
                    node = new JsonObject();
                    foreach (var (key, value) in request.Query) node[key] = value.ToString();
                }
                else if (request.ContentType is null)
                {
                    if (request.ContentLength is > 0) throw new InvalidDataException("Not JSON.");
                    node = new JsonObject();                  // a call that carries everything in its address (DELETE /api/routes/{id}) has no body
                }
                else
                {
                    if (!request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Not JSON.");
                    node = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json, ct) ?? throw new JsonException("Not an object.");
                }
                string? mismatch;
                try { mismatch = RouteBinding.Merge(node, bound, Json); }
                catch (ArgumentException) { mismatch = "A name is written twice in the input (two spellings of one name)."; }          // the object is read lazily: a body with two spellings of one name fails here
                if (mismatch is not null) throw new RouteMismatch(mismatch);
                return node.Deserialize<TIn>(Json)!;
            }
            if (!_changes)
            {
                // a GET: the query as one object of text values, read as the type asks (numbers from their text)
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in request.Query) values[key] = value.ToString();
                return JsonSerializer.Deserialize<TIn>(JsonSerializer.SerializeToUtf8Bytes(values), Json)!;
            }
            if (request.ContentType is not { } type || !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Not JSON.");
            return (await JsonSerializer.DeserializeAsync<TIn>(request.Body, Json, ct))!;
        }
    }

    private static readonly Error Refused = Error.Forbidden("request.refused", "Request refused.");
    private static readonly Error TooLarge = new(ErrorKind.TooLarge, "too_large", "The request is too large.");
}
