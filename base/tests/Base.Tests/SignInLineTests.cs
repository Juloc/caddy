using System.Net;

namespace Base.Tests;

/// <summary>The line under the sign-in card ("Afterwards you go on to {host}"): a fixed text, a host name the app's own code made for the visit, shown encoded and only when it is a plain host name; never read from the address.</summary>
public class SignInLineTests
{
    [Theory]
    [InlineData("a.example.com", true)]
    [InlineData("a.example.com:8443", true)]
    [InlineData("192.0.2.7", true)]
    [InlineData("<b>x</b>", false)]
    [InlineData("example.com/path", false)]
    [InlineData("user@example.com", false)]
    [InlineData("example.com:", false)]
    [InlineData("example.com:80a", false)]
    [InlineData(".example.com", false)]
    [InlineData("a..example.com", false)]
    [InlineData("", false)]
    public void Only_a_plain_host_name_is_shown(string value, bool shown) =>
        Assert.Equal(shown ? value : null, Base.Web.Door.HostName.OrNull(value));

    [Fact]
    public async Task The_line_comes_from_the_apps_provider_and_never_from_the_address()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { SignInHost = r => r.Cookies["visit_host"] });
        await kit.AddPersonAsync("mia", "member");

        async Task<string> Page(string url, string? cookie)
        {
            var req = kit.Get(url);
            req.Headers.Add("Accept-Language", "en");
            if (cookie is not null) req.Headers.Add("Cookie", cookie);
            return await (await kit.Client.SendAsync(req, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        var with = await Page("/sign-in", "visit_host=a.example.com");
        Assert.Contains("<p class=\"auth-after\">Afterwards you go on to a.example.com.</p>", with);
        // the address says what it likes: nothing of it is shown
        Assert.DoesNotContain("auth-after", await Page("/sign-in?host=evil.example.com&go_on=evil.example.com", null));
        // a value that is no host name is dropped
        Assert.DoesNotContain("auth-after", await Page("/sign-in", "visit_host=evil.example.com%2Fx"));
        Assert.DoesNotContain("auth-after", await Page("/sign-in", null));
    }
}
