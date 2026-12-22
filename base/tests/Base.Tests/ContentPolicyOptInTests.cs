using System.Net;
using Base.Service;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// The two named opt-ins of the content policy (SEC-02, decision 450): <c>BaseAppOptions.AllowWasm</c> (<c>'wasm-unsafe-eval'</c> in <c>script-src</c> and nothing else) and <c>BaseAppOptions.ConnectSources</c> (extra https origins after
/// <c>connect-src 'self'</c>, from the app's own code only). Both are off by default and then the policy is exactly <see cref="SecurityHeaders.Csp"/>.
/// </summary>
public class ContentPolicyOptInTests
{
    private static async Task<List<string>> PoliciesAsync(StartAppKit kit)
    {
        var ct = TestContext.Current.CancellationToken;
        var list = new List<string>();
        foreach (var url in new[] { "/", "/api/about", "/sw.js", "/nowhere-at-all", "/manifest.webmanifest" })
        {
            var r = await kit.Client.GetAsync(url, ct);
            list.Add(r.Headers.GetValues("Content-Security-Policy").Single());
        }
        return list;
    }

    [Fact]
    public async Task By_default_the_policy_is_exactly_the_one_of_the_base_on_every_answer()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        Assert.All(await PoliciesAsync(kit), p => Assert.Equal(SecurityHeaders.Csp, p));
        Assert.DoesNotContain("wasm", SecurityHeaders.Csp);
    }

    [Fact]
    public async Task AllowWasm_adds_wasm_unsafe_eval_to_script_src_and_changes_nothing_else_also_for_a_file_of_the_app()
    {
        var root = Directory.CreateTempSubdirectory("base-webroot-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "worker.js"), "// a worker of the app");
            await using var db = await TestDb.CreateAsync(migrate: false);
            await using var kit = await StartAppKit.StartAsync(db, options: o => o with { AllowWasm = true }, webRoot: root.FullName);
            var expected = SecurityHeaders.Csp.Replace("script-src 'self';", "script-src 'self' 'wasm-unsafe-eval';");
            Assert.NotEqual(SecurityHeaders.Csp, expected);
            Assert.All(await PoliciesAsync(kit), p => Assert.Equal(expected, p));
            var worker = await kit.Client.GetAsync("/worker.js", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
            Assert.Equal(expected, worker.Headers.GetValues("Content-Security-Policy").Single());
            Assert.DoesNotContain("unsafe-inline", expected);
            Assert.DoesNotContain("'unsafe-eval'", expected);
        }
        finally { root.Delete(recursive: true); }
    }

    private static readonly string[] Given =
    [
        "https://vault.example.com",
        "http://vault.example.com",                  // not https
        "https://vault.example.com/path",            // a path
        "https://vault.example.com?x=1",
        "https://vault.example.com#x",
        "https" + "://user@vault.example.com",       // a user
        "https" + "://user:pw@vault.example.com",
        "javascript:alert(1)",
        "*.example.com",
        "https://*.example.com",
        "https://a.example.com; script-src *",
        "https" + "://a b.example.com",
        "https://example.com:443/",                  // default port and one slash: fine
        "https://VAULT.example.com:8443",
        "https://example.com",                       // repeated after the normalisation
        "",
        "'self'",
        "https://\u00fcber.example.com",                // an international host
        "wss://vault.example.com",
    ];

    [Fact]
    public void Only_https_origins_are_taken_and_written_in_their_one_form()
    {
        Assert.Equal(["https://vault.example.com", "https://example.com", "https://vault.example.com:8443", "https://xn--ber-goa.example.com"], SecurityHeaders.CleanConnect(Given));
        Assert.Equal("https://example.com", SecurityHeaders.ConnectOrigin("https://example.com/"));
        Assert.Equal("https" + "://192.0.2.7:8443", SecurityHeaders.ConnectOrigin("https" + "://192.0.2.7:8443"));
        Assert.Null(SecurityHeaders.ConnectOrigin("https://example.com//"));
        Assert.Null(SecurityHeaders.ConnectOrigin("https://example.com/%2f"));
        Assert.Null(SecurityHeaders.ConnectOrigin(null));
    }

    [Fact]
    public void At_most_ten_origins_are_taken()
    {
        var many = Enumerable.Range(1, 15).Select(i => "https" + "://h" + i + ".example.com").ToList();
        var clean = SecurityHeaders.CleanConnect(many);
        Assert.Equal(10, clean.Count);
        Assert.Equal(many.Take(10), clean);
    }

    [Fact]
    public async Task The_policy_has_the_listed_origins_after_self_and_nothing_else_changes()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { ConnectSources = _ => Given });
        var expected = SecurityHeaders.Csp.Replace("connect-src 'self';", "connect-src 'self' https://vault.example.com https://example.com https://vault.example.com:8443 https://xn--ber-goa.example.com;");
        Assert.All(await PoliciesAsync(kit), p => Assert.Equal(expected, p));

        // both opt-ins together
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        await using var both = await StartAppKit.StartAsync(db2, options: o => o with { AllowWasm = true, ConnectSources = _ => ["https://vault.example.com"] });
        var p = (await PoliciesAsync(both))[0];
        Assert.Equal(SecurityHeaders.Csp.Replace("script-src 'self';", "script-src 'self' 'wasm-unsafe-eval';").Replace("connect-src 'self';", "connect-src 'self' https://vault.example.com;"), p);
    }

    [Fact]
    public async Task A_function_that_throws_gives_the_default_policy()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { ConnectSources = _ => throw new InvalidOperationException("no settings") });
        var ct = TestContext.Current.CancellationToken;
        Assert.NotEqual(HttpStatusCode.InternalServerError, (await kit.Client.GetAsync("/", ct)).StatusCode);       // the request is answered, not broken by the app's function
        Assert.All(await PoliciesAsync(kit), p => Assert.Equal(SecurityHeaders.Csp, p));
    }

    [Fact]
    public async Task A_request_can_not_add_an_origin_to_the_policy()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { ConnectSources = _ => ["https://vault.example.com"] });
        var ct = TestContext.Current.CancellationToken;
        var req = kit.Get("/?connect-src=https://evil.example.com&origin=https://evil.example.com", extraCookie: "connect=https://evil.example.com");
        req.Headers.Add("X-Connect-Src", "https://evil.example.com");
        req.Headers.Add("Referer", "https://evil.example.com/");
        req.Headers.Add("Origin", "https://evil.example.com");
        req.Headers.Add("Host", "evil.example.com");
        var csp = (await kit.Client.SendAsync(req, ct)).Headers.GetValues("Content-Security-Policy").Single();
        Assert.DoesNotContain("evil", csp);
        Assert.Contains("connect-src 'self' https://vault.example.com;", csp);
    }
}
