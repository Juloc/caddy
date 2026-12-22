using System.Net;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// Route values in <c>[ServiceEndpoint]</c> paths (<c>/api/probe/{id}</c>) bind to properties of the input record: typed, a value that does not parse is a 404, the body naming it too must agree (the route wins). And the real client address
/// in <see cref="ClientInfo"/> as <c>ProxyTrust</c> resolved it, for a trusted and an untrusted proxy.
/// </summary>
public class RouteValueEndpointTests
{
    public sealed record ProbeIn(Guid Id, string? Note);
    public sealed record CountIn(int N, bool Flag = false);
    public sealed record KindIn(Kind Kind);
    public enum Kind { Small, Large }

    [ServiceEndpoint("PUT", "/api/probe/{id}")]
    private sealed class ProbePut : Service<ProbeIn, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<ProbeIn> c) => ValueTask.FromResult<Result<string>>($"{c.In.Id}|{c.In.Note}");
    }

    [ServiceEndpoint("DELETE", "/api/probe/{id}")]
    private sealed class ProbeDelete : Service<ProbeIn, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<ProbeIn> c) => ValueTask.FromResult<Result<string>>($"deleted {c.In.Id}");
    }

    [ServiceEndpoint("GET", "/api/probe-count/{n}")]
    private sealed class ProbeCount : Service<CountIn, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<CountIn> c) => ValueTask.FromResult<Result<string>>($"n={c.In.N}");
    }

    [ServiceEndpoint("GET", "/api/probe-kind/{kind}")]
    private sealed class ProbeKind : Service<KindIn, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<KindIn> c) => ValueTask.FromResult<Result<string>>(c.In.Kind.ToString());
    }

    [ServiceEndpoint("GET", "/api/probe-ip")]
    private sealed class ProbeIp : Service<None, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>($"{c.Client.Ip}|{c.Client.Address}");
    }

    private static void Add<T>(WebApplicationBuilder b) where T : class, IService
    {
        b.Services.AddSingleton<T>();
        b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<T>());
    }

    private static Task<StartAppKit> StartAsync(TestDb db, Action<WebApplicationBuilder>? more = null) => StartAppKit.StartAsync(db, configure: b =>
    {
        Add<ProbePut>(b); Add<ProbeDelete>(b); Add<ProbeCount>(b); Add<ProbeKind>(b); Add<ProbeIp>(b);
        more?.Invoke(b);
    });

    private static HttpRequestMessage Api(HttpMethod method, string url, TestPerson who, string? json = null)
    {
        var r = new HttpRequestMessage(method, url);
        r.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
        if (method != HttpMethod.Get)
        {
            r.Headers.Add("Origin", "http://localhost");
            r.Headers.Add("X-Base", "1");
            if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return r;
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(StartAppKit kit, HttpRequestMessage r)
    {
        var res = await kit.Client.SendAsync(r, TestContext.Current.CancellationToken);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_route_value_binds_to_the_property_of_the_input_and_the_listed_address_is_the_plain_pattern()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var id = Guid.NewGuid();

        // the id of the address reaches the input; the body may carry the rest; a DELETE has no body at all
        var put = await SendAsync(kit, Api(HttpMethod.Put, $"/api/probe/{id}", member, "{\"note\":\"hello\"}"));
        Assert.Equal((HttpStatusCode.OK, $"\"{id}|hello\""), put);
        var del = await SendAsync(kit, Api(HttpMethod.Delete, $"/api/probe/{id}", member));
        Assert.Equal((HttpStatusCode.OK, $"\"deleted {id}\""), del);
        // typed by the property: a number, an enum by its name (never by its number)
        Assert.Equal((HttpStatusCode.OK, "\"n=42\""), await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-count/42", member)));
        Assert.Equal((HttpStatusCode.OK, "\"Large\""), await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-kind/large", member)));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-kind/1", member))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-kind/Medium", member))).Status);

        // the one list: what the host maps is what the services declare (the pattern with {id}, not a constraint)
        var mapped = kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/probe", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => m + " " + e.RoutePattern.RawText)).Order().ToArray();
        var declared = ServiceEndpoints.Declared(kit.App.Services, kit.App.Services.GetRequiredService<BaseAppOptions>().Doors)
            .Where(d => d.Path.StartsWith("/api/probe", StringComparison.Ordinal)).Select(d => d.Method + " " + d.Path).Order().ToArray();
        Assert.Equal(declared, mapped);
        Assert.Contains("PUT /api/probe/{id}", declared);
    }

    [Fact]
    public async Task A_value_of_the_wrong_type_is_a_404_and_runs_nothing_and_the_guard_still_comes_first()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(kit, Api(HttpMethod.Put, "/api/probe/not-a-guid", member, "{}"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-count/many", member))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-count/4.5", member))).Status);
        // nobody gets a 404 or a 200 from the address: the session is asked first
        var anonymous = new HttpRequestMessage(HttpMethod.Get, "/api/probe-count/many");
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(anonymous, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task A_body_that_names_the_route_value_again_must_agree_and_the_route_wins()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member");
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();

        // the same value (in any spelling of the name): fine, one value reaches the service
        Assert.Equal((HttpStatusCode.OK, $"\"{id}|x\""), await SendAsync(kit, Api(HttpMethod.Put, $"/api/probe/{id}", member, $"{{\"id\":\"{id}\",\"note\":\"x\"}}")));
        Assert.Equal((HttpStatusCode.OK, $"\"{id}|x\""), await SendAsync(kit, Api(HttpMethod.Put, $"/api/probe/{id}", member, $"{{\"ID\":\"{id}\",\"note\":\"x\"}}")));
        // another value, another spelling of the name that hides one, or a value of the wrong shape: refused, not "the route wins quietly"
        foreach (var body in new[] { $"{{\"id\":\"{other}\"}}", $"{{\"Id\":\"{other}\",\"id\":\"{id}\"}}", "{\"id\":\"nope\"}", "{\"id\":null}", "{\"id\":7}" })
        {
            var (status, text) = await SendAsync(kit, Api(HttpMethod.Put, $"/api/probe/{id}", member, body));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            using var doc = JsonDocument.Parse(text);
            Assert.Equal("invalid", doc.RootElement.GetProperty("error").GetString());
        }
        // a GET names it in the query as well: the same rule
        Assert.Equal((HttpStatusCode.OK, "\"n=5\""), await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-count/5?n=5", member)));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-count/5?n=6", member))).Status);
    }

    // ---- the declaration is checked at start ----

    private sealed record NoIdIn(string Title);

    [ServiceEndpoint("GET", "/api/bad/{id}")]
    private sealed class NoProperty : Service<NoIdIn, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<NoIdIn> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    private sealed record ObjIn(object Id);

    [ServiceEndpoint("GET", "/api/bad/{id}")]
    private sealed class NotReadableFromText : Service<ObjIn, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<ObjIn> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [ServiceEndpoint("GET", "/api/probe/{id}")]
    private sealed class SameShapeAsPut : Service<ProbeIn, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<ProbeIn> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [ServiceEndpoint("GET", "/api/bad/x{id}")]
    private sealed class PartOfASegment : Service<ProbeIn, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<ProbeIn> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [ServiceEndpoint("GET", "/api/bad/{id}")]
    private sealed class NoRecord : Service<string, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<string> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [Fact]
    public void A_route_value_that_cannot_bind_stops_the_start_with_a_sentence()
    {
        IService[] Of(params IService[] s) => s;
        Assert.Contains("no property of that name", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new NoProperty()), [])).Message);
        Assert.Contains("cannot be read from text", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new NotReadableFromText()), [])).Message);
        Assert.Contains("whole segment", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new PartOfASegment()), [])).Message);
        Assert.Contains("not a record of properties", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new NoRecord()), [])).Message);
        // two addresses of the same shape are one address
        Assert.Contains("declared twice", Assert.Throws<InvalidOperationException>(() => ServiceEndpoints.Declared(Of(new ProbePut(), new SamePut()), [])).Message);
        Assert.Equal(2, ServiceEndpoints.Declared(Of(new ProbePut(), new SameShapeAsPut()), []).Count);        // other methods: fine
    }

    [ServiceEndpoint("PUT", "/api/probe/{other}")]
    private sealed class SamePut : Service<OtherIn, None>
    {
        public override ServiceInfo Info => new(Op.Read, Permissions.Session);
        protected override ValueTask<Result<None>> Run(Call<OtherIn> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    private sealed record OtherIn(Guid Other);

    // ---- the real client address ----

    [Fact]
    public async Task The_service_sees_the_real_address_the_one_ProxyTrust_resolved_never_a_raw_header()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        // an untrusted peer (a public address) sends X-Forwarded-For: the header is not believed, the address of the connection counts
        await using (var kit = await StartAsync(db))
        {
            var member = await kit.AddPersonAsync("Test Person", "member");
            var request = Api(HttpMethod.Get, "/api/probe-ip", member);
            request.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal((HttpStatusCode.OK, $"\"{TestAccounts.Ip}|{TestAccounts.Ip}\""), await SendAsync(kit, request));
        }
        // a private address nobody named is no proxy: the header is not believed there either
        await using (var kit = await StartAsync(db, b => b.Services.AddTransient<IStartupFilter, PrivatePeer>()))
        {
            var member = await kit.AddPersonAsync("Test Person Three", "member");
            var request = Api(HttpMethod.Get, "/api/probe-ip", member);
            request.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal((HttpStatusCode.OK, "\"10.0.0.1|10.0.0.1\""), await SendAsync(kit, request));
        }
        // a proxy that is named (BASE_PROXY_TRUSTED) forwards a client: its address is the client's, and the key follows it (an IPv6 as its /64)
        await using (var kit = await StartAsync(db, b => { b.Configuration[ProxyTrust.EnvName] = "10.0.0.1"; b.Services.AddTransient<IStartupFilter, PrivatePeer>(); }))       // the proxy is named: nothing is trusted by default
        {
            var member = await kit.AddPersonAsync("Test Person Two", "member");
            var v4 = Api(HttpMethod.Get, "/api/probe-ip", member);
            v4.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal((HttpStatusCode.OK, "\"203.0.113.50|203.0.113.50\""), await SendAsync(kit, v4));
            var v6 = Api(HttpMethod.Get, "/api/probe-ip", member);
            v6.Headers.Add("X-Forwarded-For", "2001:db8:1:2:3:4:5:6");
            Assert.Equal((HttpStatusCode.OK, "\"2001:db8:1:2:3:4:5:6|2001:db8:1:2::/64\""), await SendAsync(kit, v6));
            // no forwarded header: the proxy's own address
            Assert.Equal((HttpStatusCode.OK, "\"10.0.0.1|10.0.0.1\""), await SendAsync(kit, Api(HttpMethod.Get, "/api/probe-ip", member)));
        }
    }

    private sealed class PrivatePeer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1"); return n(ctx); });
            next(app);
        };
    }

    [Fact]
    public void An_address_inside_an_ipv6_one_is_written_as_ipv4()
    {
        Assert.Equal("192.0.2.1", ClientInfo.Plain(IPAddress.Parse("::ffff:192.0.2.1")));
        Assert.Null(ClientInfo.Plain(null));
        Assert.Equal("2001:db8::1", ClientInfo.Plain(IPAddress.Parse("2001:db8::1")));
    }
}
