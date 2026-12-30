using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>
/// The document the proxy check loads into the real proxy (<c>dev/document-check.sh</c>) is the one the builder makes today. After a change of the builder: run this test once with <c>CADDY_WRITE_SAMPLE=1</c>.
/// </summary>
public class ProxyDocumentSampleTests
{
    private static readonly DomainData Domain = new(Guid.Parse("00000000-0000-7000-8000-0000000000d1"), "example.com", "single", true, "http", null, true);

    private static RouteData Route(int n, string label, string kind, string? host = null, int? port = null, string? redirect = null, int? status = null, string? body = null, bool signIn = false) =>
        new(Guid.Parse($"00000000-0000-7000-8000-{n:x12}"), Domain.Id, label, "/", kind, n, true, "inherit", host, port, false, false, false, redirect, false, null, null, status, body, "", signIn);

    /// <summary>A fixed answer, a redirect, a dead target and a protected route, with the gate and the upstream of the check as their targets.</summary>
    private static string Document() => ConfigBuilder.Build(new Snapshot([], [Domain],
        [
            Route(1, "hi", "answer", status: 200, body: "hi"),
            Route(2, "go", "redirect", redirect: "https://example.org{uri}"),
            Route(3, "dead", "proxy", "127.0.0.1", 1),
            Route(4, "p", "proxy", "echo", 8080, signIn: true),
        ]), new ProxySettings(AcmeIssuer: "internal", AppUrl: "https://a.example.com", AppUpstream: "gate:8080")).Value.Json;

    [Fact]
    public void The_sample_of_the_proxy_check_is_what_the_builder_makes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Caddy.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var file = Path.Combine(dir.FullName, "caddy", "testdata", "document.json");
        if (Environment.GetEnvironmentVariable("CADDY_WRITE_SAMPLE") == "1") File.WriteAllText(file, Document() + "\n");
        Assert.Equal(Document(), File.ReadAllText(file).TrimEnd('\n'));
    }
}
