using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The apply pages reuse a built document (PERF-01): the same text as the builder gives, and a change of data or settings is never served from an older result.</summary>
public class BuildCacheTests
{
    private static Snapshot Big(int n)
    {
        var d = new DomainData(Guid.Parse("00000000-0000-7000-8000-000000000012"), "example.org", "single", true, "http", null, true);
        var routes = Enumerable.Range(1, n).Select(i => new RouteData(Guid.Parse($"00000000-0000-7000-8000-{i:000000000000}"), d.Id, "app" + i, "/", "proxy", 0, true, "inherit", "upstream-a", 9000 + i % 50, false, false, false, null, false, null, null, null, null)).ToList();
        return new Snapshot([], [d], routes);
    }

    [Fact]
    public void The_cached_build_gives_the_same_text_as_the_builder_and_follows_a_change()
    {
        var s = Big(30); var set = new ProxySettings();
        var direct = ConfigBuilder.Build(s, set).Value;
        var first = BuildCache.Build(s, set).Value;
        var again = BuildCache.Build(s with { Routes = [.. s.Routes] }, set).Value;   // another object, the same content
        Assert.Equal(direct.Json, first.Json); Assert.Equal(direct.Digest, first.Digest);
        Assert.Equal(direct.Json, again.Json);
        Assert.Equal(Changes.Pretty(direct.Json), BuildCache.Pretty(first)); Assert.Same(BuildCache.Pretty(first), BuildCache.Pretty(again));
        var changed = s with { Routes = [.. s.Routes.Skip(1)] };
        Assert.Equal(ConfigBuilder.Build(changed, set).Value.Digest, BuildCache.Build(changed, set).Value.Digest);
        Assert.NotEqual(direct.Digest, BuildCache.Build(changed, set).Value.Digest);
        var other = set with { AcmeEmail = "ops@example.com" };
        Assert.Equal(ConfigBuilder.Build(s, other).Value.Json, BuildCache.Build(s, other).Value.Json);
        var bad = s with { Routes = [.. s.Routes, s.Routes[0]] };   // the same route twice: refused by the builder, so also here, every time
        Assert.False(BuildCache.Build(bad, set).Ok); Assert.False(BuildCache.Build(bad, set).Ok);
    }

    [Fact]
    public void Two_placeholders_with_and_without_ranges_are_not_one_cache_entry()
    {
        var s = Big(3);
        var choice = Caddy.Shield.Shield.None with { Lists = ["list-a"] };
        var without = new ProxySettings { Shield = choice.Placeholder() };
        var with = new ProxySettings { Shield = (choice with { ListRanges = ["198.51.100.0/24"] }).Placeholder() };
        var a = BuildCache.Build(s, without).Value;
        var b = BuildCache.Build(s, with).Value;
        Assert.NotEqual(a.Digest, b.Digest);
        Assert.Equal(ConfigBuilder.Build(s, with).Value.Digest, b.Digest);
    }
}
