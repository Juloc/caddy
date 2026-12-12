using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The probe of the targets (TEST-01, pure logic): it asks only what is stored as an enabled proxy route, and keeps what it found in memory.</summary>
public class TargetProbeTests
{
    private static readonly Guid D1 = Guid.NewGuid(), D2 = Guid.NewGuid();

    private static RouteData Route(Guid domain, string label, string kind, bool enabled = true, string? host = null, int? port = null) =>
        new(Guid.NewGuid(), domain, label, "/", kind, 0, enabled, "auto", host, port, false, false, true, kind == RouteKinds.Redirect ? "https://example.net" : null, false, null, null, kind == RouteKinds.Answer ? 200 : null, null);

    private static Snapshot Snap(params RouteData[] routes) => new([],
        [new DomainData(D1, "example.com", "single", false, "http", null, true), new DomainData(D2, "example.org", "single", false, "http", null, false)], routes);

    private sealed class FakeProber(Func<string, int, (ProbeResult, int)> answer) : ITargetProber
    {
        public readonly List<string> Asked = [];
        public int Running, MostAtOnce;
        public async Task<(ProbeResult Result, int Ms)> ProbeAsync(string host, int port, CancellationToken ct)
        {
            lock (Asked) { Asked.Add(host + ":" + port); MostAtOnce = Math.Max(MostAtOnce, ++Running); }
            await Task.Delay(20, ct);
            lock (Asked) Running--;
            return answer(host, port);
        }
    }

    private static TargetProbeBackground Worker(TargetProbes probes, FakeProber prober) => new(null!, probes, prober, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<TargetProbeBackground>.Instance);

    [Fact]
    public void Only_enabled_proxy_routes_of_enabled_domains_are_targets()
    {
        var routes = TargetProbeRules.Routes(Snap(
            Route(D1, "photos", RouteKinds.Proxy, host: "192.0.2.10", port: 8080),
            Route(D1, "off", RouteKinds.Proxy, enabled: false, host: "192.0.2.11", port: 8080),
            Route(D1, "go", RouteKinds.Redirect),
            Route(D1, "hello", RouteKinds.Answer),
            Route(D1, "own", RouteKinds.Custom),
            Route(D2, "dom-off", RouteKinds.Proxy, host: "192.0.2.12", port: 8080)));
        var only = Assert.Single(routes);
        Assert.Equal("photos.example.com", only.Host);
        Assert.Equal("192.0.2.10:8080", only.Target);
    }

    [Fact]
    public async Task A_round_asks_each_stored_target_once_and_nothing_else()
    {
        var probes = new TargetProbes();
        var prober = new FakeProber((h, p) => (ProbeResult.Ok, 3));
        await Worker(probes, prober).RoundAsync(Snap(
            Route(D1, "a", RouteKinds.Proxy, host: "app", port: 80),
            Route(D1, "b", RouteKinds.Proxy, host: "APP", port: 80),     // the same target in other letters
            Route(D1, "c", RouteKinds.Proxy, host: "other", port: 81),
            Route(D1, "r", RouteKinds.Redirect)), CancellationToken.None);
        Assert.Equal(["app:80", "other:81"], prober.Asked.Order());
        Assert.Equal(ProbeResult.Ok, probes.Get("app:80")!.Last);
        Assert.Null(probes.Get("never:1"));
        Assert.Equal(3, probes.Routes.Count);
    }

    [Fact]
    public async Task At_most_eight_probes_run_at_once()
    {
        var probes = new TargetProbes();
        var prober = new FakeProber((h, p) => (ProbeResult.Ok, 1));
        await Worker(probes, prober).RoundAsync(Snap([.. Enumerable.Range(1, 30).Select(i => Route(D1, "h" + i, RouteKinds.Proxy, host: "192.0.2." + i, port: 80))]), CancellationToken.None);
        Assert.Equal(30, prober.Asked.Count);
        Assert.InRange(prober.MostAtOnce, 2, TargetProbeBackground.AtOnce);
    }

    [Fact]
    public void Failures_count_in_a_row_a_success_resets_and_an_unresolved_name_is_no_failure()
    {
        var probes = new TargetProbes();
        var t0 = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        probes.Record("a:1", ProbeResult.Failed, 0, t0);
        probes.Record("a:1", ProbeResult.Failed, 0, t0.AddMinutes(1));
        var s = probes.Get("a:1")!;
        Assert.Equal(2, s.Fails);
        Assert.Equal(t0, s.FailingSince);
        probes.Record("a:1", ProbeResult.Ok, 5, t0.AddMinutes(2));
        Assert.Equal(0, probes.Get("a:1")!.Fails);
        probes.Record("b:1", ProbeResult.Unresolved, 0, t0);
        Assert.Equal(0, probes.Get("b:1")!.Fails);
        probes.Retain(["b:1"]);
        Assert.Null(probes.Get("a:1"));
    }
}
