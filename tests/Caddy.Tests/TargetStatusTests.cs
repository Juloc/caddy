using Caddy.Proxy;
using Caddy.Statistics;

namespace Caddy.Tests;

/// <summary>The one state of a route's target (TEST-01, pure logic): the probe and the access log become green, yellow, red or grey; redirects and fixed answers show their kind.</summary>
public class TargetStatusTests
{
    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static ProbeState Ok(int ms = 12) => new(ProbeResult.Ok, ms, 0, null, Now);
    private static ProbeState Failed(int fails, int sinceMinutes = 3) => new(ProbeResult.Failed, 0, fails, Now.AddMinutes(-sinceMinutes), Now);
    private static ProbeState Unresolved() => new(ProbeResult.Unresolved, 0, 0, null, Now);
    private static HostSignal Sig(int errors = 0, int goodMinutesAgo = -1) => new(errors + 1, errors, goodMinutesAgo < 0 ? null : Now.AddMinutes(-goodMinutesAgo));
    private static TargetStatus C(ProbeState? p, HostSignal s) => TargetRules.Combine(RouteKinds.Proxy, p, s, Now);

    [Fact]
    public void A_probe_that_took_the_connection_is_green_with_its_time()
    {
        var s = C(Ok(12), HostSignal.None);
        Assert.Equal(TargetState.Answers, s.State);
        Assert.Equal(12, s.Ms);
    }

    [Fact]
    public void A_route_that_is_switched_off_is_off_whatever_the_probe_says_and_never_red()
    {
        Assert.Equal(TargetState.Off, TargetRules.Combine(RouteKinds.Proxy, Failed(5), HostSignal.None, Now, active: false).State);
        Assert.Equal(TargetState.Off, TargetRules.Combine(RouteKinds.Redirect, null, HostSignal.None, Now, active: false).State);
        Assert.Equal(TargetState.Down, TargetRules.Combine(RouteKinds.Proxy, Failed(5), HostSignal.None, Now, active: true).State);
    }

    [Fact]
    public void Five_upstream_errors_make_an_answering_target_yellow_four_do_not()
    {
        Assert.Equal(TargetState.Errors, C(Ok(), Sig(errors: 5)).State);
        Assert.Equal(TargetState.Answers, C(Ok(), Sig(errors: 4)).State);
    }

    [Fact]
    public void Two_failed_probes_in_a_row_without_a_good_answer_are_red_since_the_first_failure()
    {
        var s = C(Failed(2, 3), HostSignal.None);
        Assert.Equal(TargetState.Down, s.State);
        Assert.Equal(Now.AddMinutes(-3), s.Since);
        Assert.Equal(TargetState.Down, C(Failed(5), Sig(errors: 9, goodMinutesAgo: 11)).State);   // a good answer older than ten minutes does not count
    }

    [Fact]
    public void One_failed_probe_is_still_unknown()
    {
        Assert.Equal(TargetState.Unknown, C(Failed(1), HostSignal.None).State);
        Assert.Equal(TargetState.Unknown, C(null, HostSignal.None).State);
    }

    [Fact]
    public void A_good_answer_in_the_log_within_ten_minutes_wins_over_failed_probes()
    {
        Assert.Equal(TargetState.Answers, C(Failed(4), Sig(goodMinutesAgo: 9)).State);
        Assert.Equal(TargetState.Answers, C(null, Sig(goodMinutesAgo: 1)).State);
        Assert.Equal(TargetState.Errors, C(Failed(4), Sig(errors: 6, goodMinutesAgo: 2)).State);
    }

    [Fact]
    public void A_name_that_does_not_resolve_is_unknown_never_down()
    {
        Assert.Equal(TargetState.Unknown, C(Unresolved(), HostSignal.None).State);
        Assert.Equal(TargetState.Answers, C(Unresolved(), Sig(goodMinutesAgo: 1)).State);   // the proxy may reach a name the app cannot
    }

    [Theory]
    [InlineData(RouteKinds.Redirect, TargetState.Redirect)]
    [InlineData(RouteKinds.Answer, TargetState.Fixed)]
    [InlineData(RouteKinds.Custom, TargetState.Custom)]
    public void A_route_without_a_target_shows_its_kind(string kind, TargetState expected) =>
        Assert.Equal(expected, TargetRules.Combine(kind, Failed(9), HostSignal.None, Now).State);

    [Fact]
    public void The_activity_counts_requests_errors_and_the_last_good_answer_of_fifteen_minutes()
    {
        var clock = new FakeTimeProvider(Now);
        var a = new HostActivity(clock);
        a.Add([new("App.Example.com:443", Now.AddMinutes(-14), 502), new("app.example.com", Now.AddMinutes(-5), 200), new("app.example.com", Now.AddMinutes(-2), 503), new("other.example.com", Now.AddMinutes(-1), 200), new("app.example.com", Now.AddMinutes(-20), 502)]);
        var s = a.Get("app.example.com");
        Assert.Equal(3, s.Requests);          // the line of 20 minutes ago says nothing
        Assert.Equal(2, s.UpstreamErrors);
        Assert.Equal(Now.AddMinutes(-5), s.LastGood);
        clock.Advance(TimeSpan.FromMinutes(11));
        s = a.Get("app.example.com");
        Assert.Equal(1, s.Requests);          // only the 503 of two minutes before the start is still inside
        Assert.Equal(1, s.UpstreamErrors);
        Assert.Null(s.LastGood);
        Assert.Equal(HostSignal.None, a.Get("never.example.com"));
    }

    [Theory]
    [InlineData(200, null, false, true)]
    [InlineData(204, null, false, true)]
    [InlineData(302, "/login", false, true)]                         // the upstream's own redirect
    [InlineData(302, "https://caddy.example.com/gate/abc", false, false)]   // to the gate's sign-in: the gate answered
    [InlineData(302, "/__gate/accept", false, false)]
    [InlineData(404, null, false, true)]
    [InlineData(400, null, false, true)]
    [InlineData(401, null, false, false)]
    [InlineData(403, null, false, false)]
    [InlineData(429, null, false, false)]
    [InlineData(200, null, true, false)]                              // a refusal marker: the proxy refused
    [InlineData(500, null, false, false)]
    [InlineData(502, null, false, false)]
    public void Only_an_answer_of_the_upstream_itself_counts_as_good(int status, string? location, bool refused, bool good) =>
        Assert.Equal(good, HostActivity.IsUpstreamAnswer(status, location, refused));

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public void An_answer_the_proxy_makes_does_not_set_the_last_good_time(int status)
    {
        var a = new HostActivity(new FakeTimeProvider(Now));
        a.Add([new("a.example.com", Now.AddMinutes(-1), status)]);
        Assert.Null(a.Get("a.example.com").LastGood);
    }

    [Fact]
    public void A_redirect_to_the_gate_and_a_refused_request_do_not_set_the_last_good_time_but_an_upstream_redirect_does()
    {
        var a = new HostActivity(new FakeTimeProvider(Now));
        a.Add([new("gate.example.com", Now.AddMinutes(-1), 302, "/gate/xyz"), new("ref.example.com", Now.AddMinutes(-1), 200, null, true), new("up.example.com", Now.AddMinutes(-1), 302, "/login")]);
        Assert.Null(a.Get("gate.example.com").LastGood);
        Assert.Null(a.Get("ref.example.com").LastGood);
        Assert.Equal(Now.AddMinutes(-1), a.Get("up.example.com").LastGood);
    }

    [Fact]
    public void The_log_line_keeps_the_path_of_the_location_but_not_its_query()
    {
        var line = """{"ts":1796990000.5,"status":302,"size":0,"duration":0.01,"request":{"client_ip":"192.0.2.9","host":"app.example.com","method":"GET","uri":"/x","headers":{}},"resp_headers":{"Location":["https://caddy.example.com/gate/abc?secret=1"]}}""";
        var e = AccessLine.TryParse(line)!;
        Assert.Equal("https://caddy.example.com/gate/abc", e.Location);
    }

    [Fact]
    public void The_filter_counts_only_routes_that_do_not_answer()
    {
        var clock = new FakeTimeProvider(Now);
        var probes = new TargetProbes();
        var activity = new HostActivity(clock);
        ProbedRoute R(string host, string target) => new(Guid.NewGuid(), host, target);
        var down = R("down.example.com", "192.0.2.1:80");
        var saved = R("saved.example.com", "192.0.2.2:80");      // two failures, but the log shows a good answer
        var once = R("once.example.com", "192.0.2.3:80");        // one failure: unknown
        var fine = R("fine.example.com", "192.0.2.4:80");
        var noname = R("noname.example.com", "gone.example.net:80");
        probes.SetRoutes([down, saved, once, fine, noname]);
        probes.Record(down.Target, ProbeResult.Failed, 0, Now.AddMinutes(-2)); probes.Record(down.Target, ProbeResult.Failed, 0, Now.AddMinutes(-1));
        probes.Record(saved.Target, ProbeResult.Failed, 0, Now.AddMinutes(-2)); probes.Record(saved.Target, ProbeResult.Failed, 0, Now.AddMinutes(-1));
        probes.Record(once.Target, ProbeResult.Failed, 0, Now);
        probes.Record(fine.Target, ProbeResult.Ok, 4, Now);
        probes.Record(noname.Target, ProbeResult.Unresolved, 0, Now);
        activity.Add([new("saved.example.com", Now.AddMinutes(-3), 200)]);
        var ids = new TargetView(probes, activity, clock).DownIds();
        Assert.Single(ids);
        Assert.Contains(down.Id, ids);
    }
}
