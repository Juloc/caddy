using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The pure rules of the apps (TEST-01): the ask as a table of cases, the pattern matcher, the key, the limits, the state of a host and the plan of an apply.</summary>
public class AppRuleTests
{
    private static readonly Guid G = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), Other = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly DomainData Example = new(Guid.Parse("00000000-0000-7000-8000-0000000000d1"), "example.com", "single", true, "http", null, true);
    private static readonly DomainData Pages = new(Guid.Parse("00000000-0000-7000-8000-0000000000d2"), "pages.example.com", "wildcard", true, "dns", Guid.NewGuid(), true);
    private static readonly DomainData Off = new(Guid.Parse("00000000-0000-7000-8000-0000000000d3"), "example.org", "single", true, "http", null, false);
    private static readonly DomainData Foreign = new(Guid.Parse("00000000-0000-7000-8000-0000000000d4"), "foreign.net", "single", true, "http", null, true);

    private static GrantRule Grant(bool enabled = true, string mode = "public", string[]? patterns = null, bool any = false, int max = 3, int perDay = 5) =>
        new(G, enabled, mode, [Example.Id, Pages.Id, Off.Id], patterns ?? ["site-*", "preview"], any, max, perDay);

    private static AppWorld World(int inUse = 0, int today = 0, int single = 0, string[]? reserved = null, params WorldRoute[] routes) =>
        new([Example, Pages, Off, Foreign], routes, reserved ?? ["www", "caddy"], inUse, today, single);

    [Theory]
    [InlineData("site-a.example.com", false, null)]
    [InlineData("preview.example.com", false, null)]
    [InlineData("site-a.pages.example.com", false, null)]                    // the longest domain wins: label "site-a" of pages.example.com, not "site-a.pages" of example.com
    [InlineData("preview.pages.example.com", false, null)]
    // invalid_host: the shape of the name
    [InlineData("Site-a.example.com", false, "invalid_host")]                // upper case
    [InlineData("site-a.example.com:443", false, "invalid_host")]            // a port
    [InlineData("*.example.com", false, "invalid_host")]                     // a wildcard host
    [InlineData("site-*.example.com", false, "invalid_host")]
    [InlineData("example.com", false, "invalid_host")]                       // the apex of a domain of the grant
    [InlineData("pages.example.com", false, "invalid_host")]                 // the apex of the longer domain
    [InlineData("a.b.example.com", false, "invalid_host")]                   // a dot in the label part (longest domain is example.com)
    [InlineData("x.y.pages.example.com", false, "invalid_host")]
    [InlineData("site-.example.com", false, "invalid_host")]                 // not a name at all
    [InlineData("site-a.example.com.", false, "invalid_host")]
    [InlineData("", false, "invalid_host")]
    [InlineData("localhost", false, "invalid_host")]
    // the grant's domains and public or protected
    [InlineData("site-a.foreign.net", false, "not_in_grant")]                // a domain of the owner that is not in the grant
    [InlineData("site-a.nowhere.test", false, "not_in_grant")]
    [InlineData("site-a.example.org", false, "domain_disabled")]
    [InlineData("site-a.example.com", true, "mode_not_allowed")]             // the grant is public
    // the patterns
    [InlineData("other.example.com", false, "name_not_allowed")]
    [InlineData("site.example.com", false, "name_not_allowed")]              // site-* needs a character after the dash
    [InlineData("previews.example.com", false, "name_not_allowed")]          // an exact label is exact
    public void The_ask_is_checked_in_the_order_of_the_contract(string host, bool wantProtected, string? expected) =>
        Assert.Equal(expected, AppRules.Check(Grant(), host, wantProtected, World()));

    // ---------- a move of an address (ARCHITECTURE.md, section 13)

    private static GrantRule Installer(int max = 2, int perDay = 2) => new(G, true, "any", [Example.Id], [], true, max, perDay, GrantKinds.Installer);

    private static WorldRoute Held(string host, string upstream) => new(host, G, upstream);

    [Fact]
    public void A_move_is_one_route_more_for_the_moment_and_takes_no_new_name_slot()
    {
        var world = World(2, 2, 0, null, Held("a.example.com", "x:80"), Held("b.example.com", "y:80"));
        Assert.Null(AppRules.Check(Installer(), "c.example.com", false, world, "x:80"));                 // the new host of an upstream it holds: max and new names are full, a move passes
        Assert.Null(AppRules.Check(Installer(), "c.example.com", false, world, "X:80"));                 // the host of an upstream is compared without case
        Assert.Equal("limit_reached", AppRules.Check(Installer(), "c.example.com", false, world, "z:80"));   // another upstream at the maximum: refused
        Assert.Equal("limit_reached", AppRules.Check(Installer(), "c.example.com", false, world));       // no upstream named: as before
        Assert.Equal("limit_reached", AppRules.Check(Installer(), "c.example.com", false, world, "x:81"));   // the port is part of the upstream
        // an app grant has no such thing, whatever it is asked
        Assert.Equal("limit_reached", AppRules.Check(Installer() with { Kind = GrantKinds.App, Mode = "public" }, "c.example.com", false, world, "x:80"));
    }

    [Fact]
    public void A_third_route_with_the_same_upstream_is_not_free_one_move_at_a_time()
    {
        var world = World(3, 2, 0, null, Held("a.example.com", "x:80"), Held("b.example.com", "x:80"), Held("c.example.com", "y:80"));
        Assert.Equal("limit_reached", AppRules.Check(Installer(), "d.example.com", false, world, "x:80"));
        Assert.False(AppRules.IsMove(Installer(), "x:80", world.Routes));
        // a route of another grant with that upstream does not make a move
        Assert.False(AppRules.IsMove(Installer(), "x:80", [new WorldRoute("a.example.com", Other, "x:80")]));
        Assert.True(AppRules.IsMove(Installer(), "x:80", [Held("a.example.com", "x:80")]));
    }

    [Fact]
    public void A_new_installer_has_wide_limits_and_an_app_keeps_its_old_ones()
    {
        var domains = new[] { Example };
        var (installer, e1) = GrantChecks.Check(new GrantRequest("docker", "Docker", null, null, null, null, [Example.Id], [], true, null, null, Kind: GrantKinds.Installer), domains, true);
        Assert.Null(e1);
        Assert.Equal((100, 30, 100), (installer!.MaxRoutes, installer.NewNamesPerDay, installer.ChangesPerDay));
        var (app, e2) = GrantChecks.Check(new GrantRequest("pages", "Pages", "up", 9000, false, "public", [Example.Id], [], true, null, null), domains, true);
        Assert.Null(e2);
        Assert.Equal((20, 20, 100), (app!.MaxRoutes, app.NewNamesPerDay, app.ChangesPerDay));
        // what the owner types is kept
        var (typed, _) = GrantChecks.Check(new GrantRequest("docker", "Docker", null, null, null, null, [Example.Id], [], true, 7, 9, 20, Kind: GrantKinds.Installer), domains, true);
        Assert.Equal((7, 9, 20), (typed!.MaxRoutes, typed.NewNamesPerDay, typed.ChangesPerDay));
    }

    [Fact]
    public void A_switched_off_grant_refuses_everything_that_is_a_name()
    {
        Assert.Equal("grant_disabled", AppRules.Check(Grant(enabled: false), "site-a.example.com", false, World()));
        Assert.Equal("grant_disabled", AppRules.Check(Grant(enabled: false), "site-a.foreign.net", false, World()));   // before not_in_grant
        Assert.Equal("invalid_host", AppRules.Check(Grant(enabled: false), "Site-a.example.com", false, World()));      // a bad name is a bad name first
    }

    [Fact]
    public void A_protected_grant_takes_protected_asks_only()
    {
        Assert.Null(AppRules.Check(Grant(mode: "protected"), "site-a.example.com", true, World()));
        Assert.Equal("mode_not_allowed", AppRules.Check(Grant(mode: "protected"), "site-a.example.com", false, World()));
    }

    [Fact]
    public void A_name_that_is_taken_reserved_or_covered_is_one_answer_for_all_of_it()
    {
        Assert.Equal("name_unavailable", AppRules.Check(Grant(), "site-b.example.com", false, World(routes: new WorldRoute("site-b.example.com", null))));      // the owner's route
        Assert.Equal("name_unavailable", AppRules.Check(Grant(), "site-b.example.com", false, World(routes: new WorldRoute("site-b.example.com", Other))));     // another app's route
        Assert.Equal("name_unavailable", AppRules.Check(Grant(), "site-b.example.com", false, World(routes: new WorldRoute("*.example.com", null))));           // the owner's wildcard covers it
        Assert.Equal("name_unavailable", AppRules.Check(Grant(any: true), "www.example.com", false, World()));                                                  // reserved, even with "any free name"
        Assert.Equal("name_unavailable", AppRules.Check(Grant(any: true), "caddy.example.com", false, World()));
        Assert.Equal("name_unavailable", AppRules.Check(Grant(any: true), "www.pages.example.com", false, World()));                                            // reserved on every domain
        Assert.Null(AppRules.Check(Grant(), "site-b.example.com", false, World(routes: new WorldRoute("*.os.example.com", null))));                            // a wildcard of another depth covers nothing here
        Assert.Null(AppRules.Check(Grant(), "site-b.example.com", false, World(routes: new WorldRoute("site-c.example.com", null))));                          // another name is no problem
    }

    [Fact]
    public void A_name_the_grant_holds_already_is_not_taken_and_not_new()
    {
        var mine = new WorldRoute("site-a.example.com", G);
        Assert.Null(AppRules.Check(Grant(max: 1), "site-a.example.com", false, World(inUse: 1, today: 99, single: 99, routes: mine)));   // asking again at every limit changes nothing
        Assert.Equal("limit_reached", AppRules.Check(Grant(max: 1), "site-b.example.com", false, World(inUse: 1, routes: mine)));
    }

    [Fact]
    public void The_maximum_the_new_names_of_a_day_and_the_certificate_orders_end_in_limit_reached()
    {
        Assert.Null(AppRules.Check(Grant(max: 3), "site-a.example.com", false, World(inUse: 2)));
        Assert.Equal("limit_reached", AppRules.Check(Grant(max: 3), "site-a.example.com", false, World(inUse: 3)));
        Assert.Null(AppRules.Check(Grant(perDay: 5), "site-a.example.com", false, World(today: 4)));
        Assert.Equal("limit_reached", AppRules.Check(Grant(perDay: 5), "site-a.example.com", false, World(today: 5)));
        Assert.Null(AppRules.Check(Grant(perDay: 50), "site-a.example.com", false, World(today: 10, single: 4)));
        Assert.Equal("limit_reached", AppRules.Check(Grant(perDay: 50), "site-a.example.com", false, World(today: 10, single: 5)));              // single certificates: five orders a day
        Assert.Null(AppRules.Check(Grant(perDay: 50), "site-a.pages.example.com", false, World(today: 10, single: 5)));                          // a wildcard plan needs no order per name
    }

    [Fact]
    public void Any_name_allows_a_free_name_but_never_an_apex_a_dotted_name_or_a_taken_one()
    {
        Assert.Null(AppRules.Check(Grant(patterns: [], any: true), "whatever.example.com", false, World()));
        Assert.Equal("name_not_allowed", AppRules.Check(Grant(patterns: [], any: false), "whatever.example.com", false, World()));
        Assert.Equal("invalid_host", AppRules.Check(Grant(patterns: [], any: true), "example.com", false, World()));
        Assert.Equal("invalid_host", AppRules.Check(Grant(patterns: [], any: true), "a.b.example.com", false, World()));
        Assert.Equal("name_unavailable", AppRules.Check(Grant(patterns: [], any: true), "taken.example.com", false, World(routes: new WorldRoute("taken.example.com", null))));
    }

    [Theory]
    [InlineData("site-*", "site-a", true)] [InlineData("site-*", "site-", false)] [InlineData("site-*", "site", false)] [InlineData("site-*", "site-a-b", true)]
    [InlineData("site-*", "Site-a", false)] [InlineData("site-*", "xsite-a", false)] [InlineData("*-site", "a-site", true)] [InlineData("*-site", "-site", false)]
    [InlineData("a*b", "axb", true)] [InlineData("a*b", "ab", false)] [InlineData("a*b", "axbx", false)] [InlineData("preview", "preview", true)] [InlineData("preview", "previews", false)]
    [InlineData("*", "anything", false)]                  // a bare * in the list is not "any name": that is the owner's separate tick
    [InlineData("a*b*c", "axbxc", false)]                 // one star at most
    [InlineData("site-*", "site-a.b", false)]             // a star never stands for a dot
    public void A_star_stands_for_one_or_more_characters_of_one_label(string pattern, string label, bool match) => Assert.Equal(match, AppRules.Matches([pattern], false, label));

    [Fact]
    public void The_matcher_refuses_a_label_with_a_dot_or_nothing_even_for_any_name()
    {
        Assert.False(AppRules.Matches([], true, "a.b")); Assert.False(AppRules.Matches([], true, "")); Assert.True(AppRules.Matches([], true, "a"));
    }

    [Theory]
    [InlineData("site-*", true)] [InlineData("preview", true)] [InlineData("*-site", true)] [InlineData("a*b", true)]
    [InlineData("*", false)] [InlineData("", false)] [InlineData("a.b", false)] [InlineData("a**", false)] [InlineData("a*b*", false)] [InlineData("Site-*", false)] [InlineData("-a*", false)] [InlineData("a b", false)]
    public void A_pattern_the_owner_writes_is_a_label_with_at_most_one_star(string pattern, bool valid) => Assert.Equal(valid, AppRules.IsValidPattern(pattern));

    [Theory]
    [InlineData("*.example.com", "a.example.com", true)] [InlineData("*.example.com", "a.b.example.com", false)] [InlineData("*.example.com", "example.com", false)]
    [InlineData("*.os.example.com", "a.os.example.com", true)] [InlineData("*.os.example.com", "a.example.com", false)] [InlineData("a.example.com", "a.example.com", false)]
    public void An_owners_wildcard_covers_one_label(string route, string host, bool covers) => Assert.Equal(covers, AppRules.WildcardCovers(route, host));

    [Fact]
    public void A_key_at_its_limit_learns_nothing_about_taken_names_and_the_name_of_any_domain_is_taken()
    {
        var taken = new WorldRoute("site-b.example.com", null);
        Assert.Equal("limit_reached", AppRules.Check(Grant(max: 1), "site-b.example.com", false, World(inUse: 1, routes: taken)));          // the limit first: a taken name is not told
        Assert.Equal("name_unavailable", AppRules.Check(Grant(max: 3), "site-b.example.com", false, World(inUse: 1, routes: taken)));
        // a domain of the installation that this grant does not hold: its name as a host under a domain of the grant
        var only = Grant() with { DomainIds = [Example.Id] };
        Assert.Equal("name_unavailable", AppRules.Check(only with { AnyName = true }, "pages.example.com", false, World()));
        Assert.Equal("invalid_host", AppRules.Check(only with { AnyName = true }, "example.com", false, World()));
    }

    [Fact]
    public void A_new_route_whose_name_the_owner_took_meanwhile_is_not_added_and_is_told()
    {
        var owner = Route() with { Id = Guid.NewGuid(), Label = "site-a", MadeBy = null };                       // site-a.example.com, the owner's, live
        var wild = Route() with { Id = Guid.NewGuid(), Label = "*", MadeBy = null };
        var asked = Route() with { Id = Guid.NewGuid() };
        var same = AppApplyPlan.Build(Live(owner), [Row(asked)], new Dictionary<Guid, bool> { [G] = true });
        Assert.Equal([asked.Id], same.Collided.Select(c => c.Id)); Assert.Empty(same.Items); Assert.Single(same.Data.Routes);
        var covered = AppApplyPlan.Build(Live(wild), [Row(asked)], new Dictionary<Guid, bool> { [G] = true });
        Assert.Single(covered.Collided);
    }

    [Fact]
    public void Two_domain_rows_that_make_the_same_host_are_a_duplicate_for_the_validator()
    {
        var inner = new DomainData(Guid.NewGuid(), "a.example.com", "single", true, "http", null, true);
        RouteData R(DomainData d, string label) => new(Guid.NewGuid(), d.Id, label, "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null);
        var snapshot = new Snapshot([], [Example, inner], [R(Example, "x.a"), R(inner, "x")]);                    // both are x.a.example.com
        Assert.NotNull(ProxyValidator.Validate(snapshot));
        Assert.Null(ProxyValidator.Validate(new Snapshot([], [Example, inner], [R(Example, "x.a"), R(inner, "y")])));
    }

    [Fact]
    public void The_digest_the_owner_previews_does_not_change_when_an_app_adds_a_route()
    {
        var d = Example;
        RouteData R(string label, Guid? by) => new(Guid.NewGuid(), d.Id, label, "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null, MadeBy: by);
        var owner = R("own", null);
        var before = new Snapshot([], [d], [owner]);
        var after = new Snapshot([], [d], [owner, R("site-a", G)]);
        string Expect(Snapshot x) => ConfigBuilder.ExpectDigest(x, new ProxySettings(), ConfigBuilder.Build(x, new ProxySettings()).Value.Digest);
        Assert.Equal(Expect(before), Expect(after));
        Assert.NotEqual(ConfigBuilder.Build(before, new ProxySettings()).Value.Digest, ConfigBuilder.Build(after, new ProxySettings()).Value.Digest);
        Assert.NotEqual(Expect(before), Expect(new Snapshot([], [d], [owner, R("other", null)])));                  // a route of the owner's own still changes it
    }

    [Fact]
    public void The_limiter_holds_at_most_a_fixed_number_of_entries_and_the_audit_of_wrong_keys_is_rationed()
    {
        var limiter = new AppLimiter(new ManualTime(DateTimeOffset.Parse("2026-11-27T10:00:10Z")));
        for (var i = 0; i < AppLimiter.MaxEntries; i++) Assert.True(limiter.Request("key" + i, out _));
        Assert.Equal(AppLimiter.RequestsPerMinute, Enumerable.Range(0, 100).Count(i => limiter.Request("invented" + i, out _)));   // the table is full: new keys share one bucket, nothing grows
        var ok = Enumerable.Range(0, 100).Count(_ => limiter.AuditUnauthorized());
        Assert.Equal(AppLimiter.UnauthorizedAuditPerMinute, ok);
    }

    // ---------- the key

    [Fact]
    public void A_key_has_a_visible_id_a_secret_of_256_bits_and_only_its_hash_is_kept()
    {
        var (key, id, hash) = AppKeys.Create();
        Assert.StartsWith($"cdy_{id}_", key);
        Assert.Equal(id, AppKeys.KeyIdOf(key));
        Assert.Equal(43, key[(4 + id.Length + 1)..].Length);          // 256 bits in base64url
        Assert.True(AppKeys.Matches(key, hash));
        Assert.False(AppKeys.Matches(key + "x", hash)); Assert.False(AppKeys.Matches(key[..^1], hash)); Assert.False(AppKeys.Matches(key, null)); Assert.False(AppKeys.Matches(key, hash[..16]));
        Assert.NotEqual(key, AppKeys.Create().Key);
        Assert.Equal(32, hash.Length);
    }

    [Fact]
    public void A_rotated_key_keeps_the_id_and_has_a_new_secret()
    {
        var (key, id, _) = AppKeys.Create();
        var (next, sameId, _) = AppKeys.Create(id);
        Assert.Equal(id, sameId); Assert.NotEqual(key, next); Assert.Equal(id, AppKeys.KeyIdOf(next));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("cdy_")] [InlineData("cdy__x")] [InlineData("cdy_zzzzzzzz_x")] [InlineData("abc_0123456789_x")] [InlineData("cdy_0123456789_")]
    public void Anything_that_is_not_the_shape_of_a_key_has_no_id(string? key) => Assert.Null(AppKeys.KeyIdOf(key));

    [Fact]
    public void The_key_is_read_from_a_bearer_header_only()
    {
        Assert.Equal("cdy_x", AppKeys.FromHeader("Bearer cdy_x")); Assert.Equal("cdy_x", AppKeys.FromHeader("bearer cdy_x"));
        Assert.Null(AppKeys.FromHeader("Basic abc")); Assert.Null(AppKeys.FromHeader(null)); Assert.Null(AppKeys.FromHeader("Bearer ")); Assert.Null(AppKeys.FromHeader("Bearer " + new string('a', 500)));
    }

    // ---------- the limits of the door

    [Fact]
    public void Thirty_requests_and_ten_changes_a_minute_per_key()
    {
        var clock = new ManualTime(DateTimeOffset.Parse("2026-11-27T10:00:10Z"));
        var limiter = new AppLimiter(clock);
        for (var i = 0; i < 30; i++) Assert.True(limiter.Request("k1", out _));
        Assert.False(limiter.Request("k1", out var wait, out var first)); Assert.True(first); Assert.InRange(wait, 1, 60);
        Assert.False(limiter.Request("k1", out _, out first)); Assert.False(first);          // only the first over the limit is written down
        Assert.True(limiter.Request("k2", out _));                                          // another key has its own count
        for (var i = 0; i < 10; i++) Assert.True(limiter.Change("k1", out _));
        Assert.False(limiter.Change("k1", out _));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.Request("k1", out _)); Assert.True(limiter.Change("k1", out _));   // the next minute
    }

    [Fact]
    public void More_than_ten_wrong_keys_from_one_address_close_the_door_for_a_minute()
    {
        var clock = new ManualTime(DateTimeOffset.Parse("2026-11-27T10:00:10Z"));
        var limiter = new AppLimiter(clock);
        for (var i = 0; i < 10; i++) Assert.False(limiter.WrongKey("203.0.113.5"));
        Assert.False(limiter.Blocked("203.0.113.5", out _));
        Assert.True(limiter.WrongKey("203.0.113.5"));                                       // the eleventh closes it
        Assert.True(limiter.Blocked("203.0.113.5", out var wait)); Assert.InRange(wait, 1, 60);
        Assert.False(limiter.Blocked("203.0.113.6", out _));                                // another address is not touched
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(limiter.Blocked("203.0.113.5", out _));
    }

    // ---------- the state of a host

    private static RouteData Route(bool enabled = true, bool prot = false, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), Example.Id, "site-a", "/", "proxy", 0, enabled, "inherit", "up", 9000, false, false, true, null, false, null, null, null, null, Protected: prot, MadeBy: G);
    private static AppRouteRow Row(RouteData r, bool removing = false) => new(r, "site-a.example.com", removing, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_host_goes_through_asked_pending_and_active_and_the_refusals_have_their_reasons()
    {
        var r = Route();
        Assert.Null(AppStates.Of(true, null, null, null, false, false));                                                                   // not this app's host: 404
        Assert.Equal(new HostState("refused", "removed_by_owner"), AppStates.Of(true, null, null, new("h", "removed_by_owner", DateTimeOffset.UnixEpoch), false, false));
        Assert.Equal(new HostState("refused", "apply_failed"), AppStates.Of(true, null, null, new("h", "apply_failed", DateTimeOffset.UnixEpoch), false, false));
        Assert.Equal(new HostState("asked", null), AppStates.Of(true, Row(r), null, null, false, false));                                   // in the tables, not live
        Assert.Equal(new HostState("asked", "blocked_by_drift"), AppStates.Of(true, Row(r), null, null, true, false));                      // the code comes with the state asked
        Assert.Equal(new HostState("asked", null), AppStates.Of(true, Row(r), r with { Protected = true }, null, false, true));             // live, but not as asked: a change waits
        Assert.Equal(new HostState("cert_pending", null), AppStates.Of(true, Row(r), r, null, false, false));
        Assert.Equal(new HostState("active", null), AppStates.Of(true, Row(r), r, null, false, true));
        Assert.Equal(new HostState("removing", null), AppStates.Of(true, Row(r, removing: true), r, null, false, true));
        Assert.Equal(new HostState("refused", "grant_disabled"), AppStates.Of(false, Row(r with { Enabled = false }), r, null, false, true));
        Assert.Equal(new HostState("refused", "removed_by_owner"), AppStates.Of(true, Row(r with { Enabled = false }), r, null, false, true));   // the owner switched it off
    }

    // ---------- the plan of an apply: the live data plus the changes of apps only

    private static Snapshot Live(params RouteData[] routes) => new([], [Example], routes);

    [Fact]
    public void The_plan_adds_changes_and_removes_only_what_apps_did_and_leaves_the_owners_data_as_it_is()
    {
        var owner = Route() with { Id = Guid.NewGuid(), Label = "owner", MadeBy = null };
        var liveMine = Route(prot: false);
        var asked = Route() with { Id = Guid.NewGuid(), Label = "site-b" };
        var plan = AppApplyPlan.Build(Live(owner, liveMine), [Row(liveMine), Row(asked) with { Host = "site-b.example.com" }], new Dictionary<Guid, bool> { [G] = true });
        Assert.Equal(["added"], plan.Items.Select(i => i.Kind));
        Assert.Equal(3, plan.Data.Routes.Count);
        Assert.Contains(owner, plan.Data.Routes);                                           // the owner's route as it is live
        Assert.Contains(asked, plan.Data.Routes);

        var changed = AppApplyPlan.Build(Live(owner, liveMine), [Row(liveMine with { Protected = true })], new Dictionary<Guid, bool> { [G] = true });
        Assert.Equal(["changed"], changed.Items.Select(i => i.Kind)); Assert.True(changed.Data.Routes.Single(r => r.Id == liveMine.Id).Protected);

        var removed = AppApplyPlan.Build(Live(owner, liveMine), [Row(liveMine, removing: true)], new Dictionary<Guid, bool> { [G] = true });
        Assert.Equal(["removed"], removed.Items.Select(i => i.Kind)); Assert.DoesNotContain(removed.Data.Routes, r => r.Id == liveMine.Id); Assert.Equal([liveMine.Id], removed.RemovedRouteIds);
    }

    [Fact]
    public void A_route_the_owner_switched_off_or_deleted_in_the_draft_is_not_carried_along()
    {
        var liveMine = Route();
        var plan = AppApplyPlan.Build(Live(liveMine), [Row(liveMine with { Enabled = false })], new Dictionary<Guid, bool> { [G] = true });   // the owner's unapplied switch-off
        Assert.True(plan.IsEmpty); Assert.True(plan.Data.Routes.Single().Enabled);
        Assert.True(AppApplyPlan.Build(Live(liveMine), [], new Dictionary<Guid, bool>()).IsEmpty);                                              // the owner's unapplied delete: no row, nothing to do
    }

    [Fact]
    public void A_switched_off_grant_switches_its_live_routes_off_and_adds_nothing()
    {
        var liveMine = Route();
        var asked = Route() with { Id = Guid.NewGuid(), Label = "site-b" };
        var plan = AppApplyPlan.Build(Live(liveMine), [Row(liveMine with { Enabled = false }), Row(asked with { Enabled = false })], new Dictionary<Guid, bool> { [G] = false });
        Assert.Equal(["switched_off"], plan.Items.Select(i => i.Kind));
        Assert.False(plan.Data.Routes.Single().Enabled);
    }

    [Fact]
    public void A_new_route_waits_for_its_domain_to_be_live()
    {
        var asked = Route() with { DomainId = Guid.NewGuid() };                              // a domain the owner made but did not apply yet
        Assert.True(AppApplyPlan.Build(Live(), [Row(asked)], new Dictionary<Guid, bool> { [G] = true }).IsEmpty);
    }

    [Fact]
    public void The_reason_stores_who_asked_for_what_as_data_and_not_as_a_sentence()
    {
        var names = new Dictionary<Guid, string> { [G] = "pages" };
        var one = RevisionReason.Parse(AppApplyPlan.Reason([new("added", G, "site-x.example.com", false)], names))!;
        Assert.Equal([new ReasonItem("added", "pages", "site-x.example.com", false)], one.Items);
        Assert.Equal(0, one.More);
        Assert.Equal([new ReasonItem("changed", "pages", "p.example.com", true)], RevisionReason.Parse(AppApplyPlan.Reason([new("changed", G, "p.example.com", true)], names))!.Items);
        var many = RevisionReason.Parse(AppApplyPlan.Reason([.. Enumerable.Range(0, 7).Select(i => new PlanItem("added", G, $"s{i}.example.com", false))], names))!;
        Assert.Equal(5, many.Items!.Count);
        Assert.Equal(2, many.More);
    }

    // ---------- the door is not reachable from outside

    [Fact]
    public void The_proxy_answers_404_for_the_door_of_the_apps_only_on_hosts_that_lead_to_this_app_and_the_gate_everywhere()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        RouteData R(string label, string host, int port) => new(Guid.NewGuid(), d.Id, label, "/", "proxy", 0, true, "inherit", host, port, false, false, false, null, false, null, null, null, null);
        var built = ConfigBuilder.Build(new Snapshot([], [d], [R("self", "caddy-app", 8080), R("hub", "hub", 3000)]), new ProxySettings());
        Assert.True(built.Ok);
        var routes = JsonNode.Parse(built.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
        var firstHostRoute = routes.Select((x, i) => (x, i)).First(t => t.x!["match"]?[0]?["host"] is not null && t.x["match"]![0]!["path"] is null).i;   // the first real route
        // the gate: every host
        var gate = routes.Single(x => x!["match"]?[0]?["path"]?.AsArray().Any(p => (string?)p == "/api/gate/*") == true)!;
        Assert.Null(gate["match"]![0]!["host"]);
        // the door of the apps: only the host of the route that leads to this app (caddy-app:8080, the default), before any real route; the hub's host passes it through to its upstream
        var door = routes.Where(x => x!["match"]?[0]?["path"]?.AsArray().Any(p => (string?)p == "/api/apps/*") == true).ToList();
        var only = Assert.Single(door)!;
        Assert.Equal(["self.example.com"], only["match"]![0]!["host"]!.AsArray().Select(h => (string)h!).ToArray());
        Assert.Equal(["/api/apps", "/api/apps/*"], only["match"]![0]!["path"]!.AsArray().Select(p => (string)p!).ToArray());
        Assert.Equal(404, (int)only["handle"]![0]!["status_code"]!);
        Assert.True((bool)only["terminal"]!);
        Assert.True(routes.IndexOf(only) < firstHostRoute);
        Assert.DoesNotContain("hub.example.com\"],\"path\":[\"/api/apps", built.Value.Json);
    }
}
