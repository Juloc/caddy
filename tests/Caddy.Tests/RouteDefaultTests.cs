using System.Text.RegularExpressions;
using Base.Data;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>A new route is behind the sign-in unless the person or the tool says otherwise; who reaches a route that exists is not a tool's to change.</summary>
public class RouteDefaultTests
{
    [Fact]
    public void A_tool_s_new_route_asks_for_a_sign_in_unless_it_says_no_and_a_change_keeps_what_the_route_has()
    {
        var domain = Guid.NewGuid();
        Assert.True(RouteToolRules.Request(new StageRouteIn(Domain: "example.com"), domain, null).Protected);
        Assert.False(RouteToolRules.Request(new StageRouteIn(Domain: "example.com", SignIn: false), domain, null).Protected);
        var held = new RouteData(Guid.NewGuid(), domain, "app", "/", "proxy", 0, true, "inherit", "up", 80, false, false, false, null, false, null, null, null, null);
        Assert.False(RouteToolRules.Request(new StageRouteIn(Id: held.Id), domain, held).Protected);
        Assert.True(RouteToolRules.Request(new StageRouteIn(Id: held.Id), domain, held with { Protected = true }).Protected);
    }

    [Fact]
    public async Task The_window_of_a_new_route_starts_behind_the_sign_in_and_saves_what_is_chosen()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var window = (await kit.VisitAsync("/routes/new", admin)).Html;
        Assert.Matches("<input[^>]*name=\"access\"[^>]*value=\"login\"[^>]*checked", window);

        async Task<(bool, bool)> Made(string label, params (string, string)[] more)
        {
            await kit.PostAsync("/routes/new", admin, [("hostMode", "sub"), ("label", label), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", "80"), ("certSource", "inherit"), ("then", "save"), .. more]);
            return (await kit.Data.QueryAsync("select protected, home_only from routes where label = $1", r => (r.GetBoolean(0), r.GetBoolean(1)), default, label)).Single();
        }

        Assert.Equal((true, false), await Made("unsaid"));
        Assert.Equal((false, false), await Made("open", ("access", "open")));
        Assert.Equal((false, true), await Made("home", ("access", "home")));
        Assert.Equal((true, true), await Made("both", ("access", "login"), ("homeToo", "1")));
    }
}
