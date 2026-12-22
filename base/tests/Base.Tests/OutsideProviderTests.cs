using Base.Web;

namespace Base.Tests;

/// <summary>The configuration of an outside provider (decision 367): what stops the start, the Google config, and the one address a person lands on afterwards. Pure: no server, no database.</summary>
public class OutsideProviderTests
{
    private static Task<OutsideIdentity?> Who(OutsideAccountRequest r, CancellationToken ct) => Task.FromResult<OutsideIdentity?>(new("label"));

    private static OutsideProvider Good(string returnPath = "/settings/google") => OutsideProviders.Google(["https://scope.example/a"], returnPath, Who);

    [Fact]
    public void Google_is_the_first_config_with_offline_access_and_the_account_choice()
    {
        var g = Good();
        Assert.Null(g.Problem(development: false));
        Assert.Equal("google", g.Name);
        Assert.Equal("accounts.google.com", g.AuthorizeHost);
        Assert.StartsWith("https://", g.TokenUrl);
        Assert.StartsWith("https://", g.RevokeUrl);
        Assert.Equal("offline", g.AuthorizeParams["access_type"]);
        Assert.Equal("consent select_account", g.AuthorizeParams["prompt"]);
        Assert.Equal("/outside/google/callback", g.CallbackPath);
        Assert.Equal("/outside/google/connect", g.ConnectPath);
    }

    [Theory]
    [InlineData("https://evil.example/x")]       // another host
    [InlineData("//evil.example/x")]             // a scheme-relative address
    [InlineData("/\\evil.example")]              // a backslash
    [InlineData("settings")]                     // not a path
    [InlineData("")]
    public void A_return_path_that_is_not_a_local_path_stops_the_start(string path)
    {
        var p = Good(path);
        Assert.Contains("ReturnPath", p.Problem(false));
        Assert.Throws<InvalidOperationException>(() => new OutsideOptions([p]).Check(false));
    }

    [Fact]
    public void A_provider_that_cannot_be_used_stops_the_start()
    {
        Assert.NotNull((Good() with { Name = "Google" }).Problem(false));                                   // not lower case
        Assert.NotNull((Good() with { Name = "g/o" }).Problem(false));
        Assert.NotNull((Good() with { TokenUrl = "http://accounts.example/token" }).Problem(false));       // plain http
        Assert.Null((Good() with { TokenUrl = "http://localhost:8080/token" }).Problem(development: true)); // http to this machine, only in Development
        Assert.NotNull((Good() with { TokenUrl = "http://localhost:8080/token" }).Problem(development: false));
        Assert.NotNull((Good() with { AuthorizeUrl = "https://accounts.example@host.example/auth" }).Problem(false));
        Assert.NotNull((Good() with { Scopes = [] }).Problem(false));
        Assert.NotNull((Good() with { Scopes = ["a b"] }).Problem(false));                                  // a space would split one scope into two
        Assert.NotNull((Good() with { ReadAccount = null }).Problem(false));                                // without a hook "one account, one person" cannot be checked
        Assert.NotNull((Good() with { AuthorizeParams = new Dictionary<string, string> { ["state"] = "x" } }).Problem(false));         // a field the base writes itself
        Assert.NotNull((Good() with { AuthorizeParams = new Dictionary<string, string> { ["Redirect_URI"] = "x" } }).Problem(false));
        Assert.Throws<InvalidOperationException>(() => new OutsideOptions([Good(), Good()]).Check(false));                              // a name twice
        new OutsideOptions([Good()]).Check(false);
    }

    [Fact]
    public void The_landing_address_is_the_local_path_with_the_provider_and_a_fixed_word_only()
    {
        var g = Good("/settings/google?tab=sync");
        Assert.Equal("/settings/google?tab=sync&outside=google&result=ready", g.LandingFor("ready"));
        Assert.Equal("/settings/google?outside=google&result=denied", Good().LandingFor("denied"));
        Assert.Throws<ArgumentOutOfRangeException>(() => g.LandingFor("https://evil.example"));        // never a word the provider sent
    }

    [Fact]
    public void Without_a_provider_no_door_is_listed_and_with_one_the_two_doors_are()
    {
        var none = new BaseAppOptions("x", "X", typeof(OutsideProviderTests).Assembly);
        Assert.Equal(RawDoors.All, RawDoors.Of(none));
        Assert.Equal(RawDoors.All, RawDoors.Of(none with { Outside = OutsideOptions.Off }));
        var on = RawDoors.Of(none with { Outside = new OutsideOptions([Good()]) });
        Assert.Equal(["GET /outside/{provider}/callback", "POST /outside/{provider}/connect"], on.Except(RawDoors.All).Select(d => d.Method + " " + d.Path).Order().ToArray());
        Assert.Equal(DoorProof.Session, RawDoors.Outside.Single(d => d.Method == "POST").Proof);
        Assert.Equal(DoorProof.State, RawDoors.Outside.Single(d => d.Method == "GET").Proof);
        Assert.DoesNotContain(RawDoors.Reserved, p => p.StartsWith("/outside", StringComparison.Ordinal));      // they lie outside /api: no own door can meet them
    }
}
