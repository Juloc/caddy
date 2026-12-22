using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>The host a request was made to (<see cref="ClientInfo.Host"/>, decision 614): lower case, the port only when it is not the default of the scheme, null without HTTP.</summary>
public class ClientHostTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [ServiceEndpoint("GET", "/api/probe-host")]
    private sealed class ProbeHost : Service<None, string>
    {
        public override ServiceInfo Info => new(Op.Execute, Permissions.Session);
        protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>(c.Client.Host ?? "(none)");
    }

    [Theory]
    [InlineData("Example.COM", false, "example.com")]
    [InlineData("example.com:80", false, "example.com")]
    [InlineData("example.com:443", false, "example.com:443")]
    [InlineData("example.com:443", true, "example.com")]
    [InlineData("example.com:80", true, "example.com:80")]
    [InlineData("App.Example.com:8080", true, "app.example.com:8080")]
    [InlineData("[::1]:5000", false, "[::1]:5000")]
    public void The_host_is_lower_case_and_keeps_a_port_only_when_it_is_not_the_default_of_the_scheme(string host, bool https, string expected)
    {
        var request = new DefaultHttpContext().Request;
        request.Host = new HostString(host);
        request.IsHttps = https;
        Assert.Equal(expected, ClientInfo.HostOf(request));
    }

    [Fact]
    public void A_request_that_names_no_host_has_none()
    {
        Assert.Null(ClientInfo.HostOf(new DefaultHttpContext().Request));
    }

    [Fact]
    public async Task A_page_a_service_endpoint_and_the_reader_of_every_door_see_the_host_and_a_call_without_http_sees_none()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, configure: b =>
        {
            b.Services.AddSingleton<ProbeHost>();
            b.Services.AddSingleton<IService>(sp => sp.GetRequiredService<ProbeHost>());
        });
        var mia = await kit.AddPersonAsync("Mia Test", "member");

        // a page: told to the hook after the request
        var seen = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = kit.App.Services.GetRequiredService<PersonRequestNotifier>().Subscribe(r => { seen.TrySetResult(r.Client.Host); return ValueTask.CompletedTask; });
        var page = kit.Get("/", mia.Token);
        page.Headers.Host = "Example.COM:8080";
        Assert.Equal(System.Net.HttpStatusCode.OK, (await kit.Client.SendAsync(page, Ct)).StatusCode);
        Assert.Equal("example.com:8080", await seen.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));

        // a service endpoint
        var call = new HttpRequestMessage(HttpMethod.Get, "/api/probe-host");
        call.Headers.Add("Cookie", StartAppKit.Cookie + "=" + mia.Token);
        call.Headers.Host = "App.Example.com";
        var answer = await kit.Client.SendAsync(call, Ct);
        Assert.Equal("\"app.example.com\"", await answer.Content.ReadAsStringAsync(Ct));

        // the tool door, the hub door, the file door and the others read the client with this reader
        var ctx = new DefaultHttpContext();
        ctx.Request.Host = new HostString("Tools.Example.com", 8443);
        ctx.Request.Scheme = "https";
        Assert.Equal("tools.example.com:8443", kit.App.Services.GetRequiredService<IClientReader>().Read(ctx).Host);

        // a job, or a call without HTTP, has none
        var job = new Call<None>(default, new Caller(Guid.NewGuid(), "member", "Test Person", "de", "auto", null, Guid.NewGuid(), "token", false), Ct);
        Assert.Null(job.Client.Host);
    }
}
