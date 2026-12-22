using System.Reflection;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// An app names extra assemblies whose parts the base finds like its own (decision 791, <see cref="BaseAppOptions.PartAssemblies"/>). The two fixtures are small real assemblies (a page, texts, a file each,
/// the first also a service); the third clashes with the first on purpose, so every check names two real assemblies.
/// </summary>
public class PartAssembliesTests
{
    private static readonly Assembly A = typeof(Base.PartsFixtureA.PartAPage).Assembly;
    private static readonly Assembly B = typeof(Base.PartsFixtureB.PartBPage).Assembly;
    private static readonly Assembly Clash = typeof(Base.PartsFixtureClash.PartClashPage).Assembly;

    private static string Text(TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));

    private static HttpRequestMessage English(StartAppKit kit, string url)
    {
        var req = kit.Get(url);
        req.Headers.Add("Accept-Language", "en");
        return req;
    }

    [Fact]
    public async Task Two_part_assemblies_with_a_page_each_are_both_served_with_their_texts_files_and_services()
    {
        await using var db = await TestDb.CreateAsync();
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { PartAssemblies = [A, B] });
        var ct = TestContext.Current.CancellationToken;

        var a = await kit.Client.SendAsync(English(kit, "/part-a"), ct);
        var b = await kit.Client.SendAsync(English(kit, "/part-b"), ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, a.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, b.StatusCode);
        Assert.Contains("Hello from part A", await a.Content.ReadAsStringAsync(ct));          // a text of the part is shown
        Assert.Contains("Hello from part B", await b.Content.ReadAsStringAsync(ct));

        var assets = kit.App.Services.GetRequiredService<Assets>();
        Assert.True(assets.Has("parts.css"));                                                 // the part's embedded files are served like the app's
        Assert.True(assets.Has("parts-b.css"));
        Assert.Contains(kit.App.Services.GetServices<IService>(), s => s.GetType().Assembly == A && s.GetType().Name == "PartPing");
    }

    [Fact]
    public async Task Without_the_option_the_pages_of_a_part_are_not_there()
    {
        await using var db = await TestDb.CreateAsync();
        await using var kit = await StartAppKit.StartAsync(db);
        var response = await kit.Client.SendAsync(English(kit, "/part-a"), TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Two_clashing_part_assemblies_stop_the_whole_start_with_both_names()
    {
        await using var db = await TestDb.CreateAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAppKit.StartAsync(db, options: o => o with { PartAssemblies = [A, Clash] }));
        Assert.Contains("Base.PartsFixtureA", error.Message);          // the first clash found (the service) names both
        Assert.Contains("Base.PartsFixtureClash", error.Message);
    }

    [Fact]
    public void A_duplicate_page_path_stops_the_start_and_names_both_assemblies()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PageHost.CheckRoutes([typeof(Base.PartsFixtureA.PartAPage), typeof(Base.PartsFixtureB.PartBPage), typeof(Base.PartsFixtureClash.PartClashPage)], []));
        Assert.Contains("/part-a", error.Message);
        Assert.Contains("Base.PartsFixtureA", error.Message);
        Assert.Contains("Base.PartsFixtureClash", error.Message);
        PageHost.CheckRoutes([typeof(Base.PartsFixtureA.PartAPage), typeof(Base.PartsFixtureB.PartBPage)], []);          // different paths are fine
    }

    [Fact]
    public void A_duplicate_file_stops_with_both_assemblies()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new Assets(A, Clash));
        Assert.Contains("parts.css", error.Message);
        Assert.Contains("Base.PartsFixtureA", error.Message);
        Assert.Contains("Base.PartsFixtureClash", error.Message);
    }

    [Fact]
    public void A_duplicate_service_name_stops_with_both_assemblies()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddServices<Base.Accounts.SessionAccess>("t", new Dictionary<string, string[]>(), A, Clash));
        Assert.Contains("Base.PartsFixtureA.PartPing", error.Message);
        Assert.Contains("Base.PartsFixtureClash", error.Message);
    }

    [Fact]
    public void A_text_key_of_two_parts_stops_the_start_and_one_of_the_app_replaces_a_part_only_when_marked()
    {
        var two = Assert.Throws<InvalidOperationException>(() => Texts.Load(A, Clash));
        Assert.Contains("Base.PartsFixtureClash", two.Message);
        Assert.Contains("Base.PartsFixtureA", two.Message);

        // the app after a part: its key of the same name replaces the part's text when it says so on purpose, and stops the start when it does not
        (string, Func<string, TextReader?>) Part(Assembly a) => (a.GetName().Name!, l => new StreamReader(a.GetManifestResourceStream($"texts/{l}.txt")!));
        (string, Func<string, TextReader?>) App(string mark) => ("TheApp", l => new StringReader($"{mark}parta.shared = {l} of the app\n"));
        var texts = Texts.LoadModules([Part(A), App("#! override\n")]);
        Assert.Equal("de of the app", Text(texts["de"], "parta.shared"));
        Assert.Equal("en of the app", Text(texts["en"], "parta.shared"));
        Assert.Equal("Hello from part A", Text(texts["en"], "parta.greeting"));
        Assert.Contains("TheApp", Assert.Throws<InvalidOperationException>(() => Texts.LoadModules([Part(A), App("")])).Message);
    }

    [Fact]
    public void The_app_itself_a_base_assembly_or_a_part_listed_twice_is_refused()
    {
        var app = typeof(StartApp.StartAppHost).Assembly;
        Assert.Contains("own assembly", Assert.Throws<InvalidOperationException>(() => BaseApp.AppAssemblies(StartApp.StartAppHost.Options with { PartAssemblies = [app] })).Message);
        Assert.Contains("base", Assert.Throws<InvalidOperationException>(() => BaseApp.AppAssemblies(StartApp.StartAppHost.Options with { PartAssemblies = [typeof(BaseApp).Assembly] })).Message);
        Assert.Contains("twice", Assert.Throws<InvalidOperationException>(() => BaseApp.AppAssemblies(StartApp.StartAppHost.Options with { PartAssemblies = [A, A] })).Message);
        Assert.Equal([A, B, app], BaseApp.AppAssemblies(StartApp.StartAppHost.Options with { PartAssemblies = [A, B] }));          // the parts in list order, then the app
        Assert.Equal([app], BaseApp.AppAssemblies(StartApp.StartAppHost.Options));
    }
}
