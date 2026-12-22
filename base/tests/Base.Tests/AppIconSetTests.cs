using System.Net;
using System.Reflection;
using System.Text.Json;
using Base.Web;
using StartApp;

namespace Base.Tests;

/// <summary>The designed icons are opt-in (<see cref="BaseAppOptions.AppIcon"/>): the app serves its own set, an app without the option is unchanged, an unknown id stops the start.</summary>
public class AppIconSetTests
{
    private static readonly string[] Paths =
        ["/icon.svg", "/icon-maskable.svg", "/icon-192.png", "/icon-512.png", "/icon-maskable-512.png", "/apple-touch-icon.png", "/favicon.svg", "/favicon-32.png", "/favicon.ico"];

    private static byte[] Own(string id, string path)
    {
        using var s = typeof(AppIcons).Assembly.GetManifestResourceStream("appicons/" + id + path)!;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    private static string Type(string path) => path.EndsWith(".svg") ? "image/svg+xml" : path.EndsWith(".ico") ? "image/x-icon" : "image/png";

    [Fact]
    public async Task An_opted_in_app_serves_every_file_of_its_own_set_with_its_content_type()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { AppIcon = "finance" });
        foreach (var path in Paths)
        {
            var r = await kit.Client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(Type(path), r.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Own("finance", path), await r.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Two_ids_serve_different_pictures()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { AppIcon = "paper" });
        var bytes = await kit.Client.GetByteArrayAsync("/icon-512.png", TestContext.Current.CancellationToken);
        Assert.Equal(Own("paper", "/icon-512.png"), bytes);
        Assert.NotEqual(Own("finance", "/icon-512.png"), bytes);
    }

    [Fact]
    public async Task The_manifest_of_an_opted_in_app_lists_the_same_icons_as_before()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { AppIcon = "finance" });
        var m = JsonDocument.Parse(await kit.Client.GetStringAsync("/manifest.webmanifest", TestContext.Current.CancellationToken)).RootElement;
        var icons = m.GetProperty("icons").EnumerateArray().Select(i => (i.GetProperty("src").GetString(), i.GetProperty("sizes").GetString(), i.GetProperty("type").GetString(), i.GetProperty("purpose").GetString())).ToArray();
        Assert.Equal([("/icon-192.png", "192x192", "image/png", "any"), ("/icon-512.png", "512x512", "image/png", "any"), ("/icon-maskable-512.png", "512x512", "image/png", "maskable"), ("/icon.svg", "any", "image/svg+xml", "any")], icons);
    }

    [Fact]
    public async Task The_head_of_an_opted_in_app_links_the_favicons_and_the_apple_touch_icon()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with { AppIcon = "finance" });
        var member = await kit.AddPersonAsync("mia", "member");
        var html = (await kit.VisitAsync("/items/new", member)).Html;
        Assert.Contains("<link rel=\"icon\" type=\"image/svg+xml\" href=\"/favicon.svg\">", html);
        Assert.Contains("<link rel=\"icon\" type=\"image/png\" sizes=\"32x32\" href=\"/favicon-32.png\">", html);
        Assert.Contains("href=\"/favicon.ico\"", html);
        Assert.Contains("<link rel=\"apple-touch-icon\" href=\"/apple-touch-icon.png\">", html);
        Assert.DoesNotContain("href=\"/icon.svg\"", html);
    }

    [Fact]
    public async Task An_app_without_the_option_keeps_its_drawn_icons_its_manifest_and_its_head()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var member = await kit.AddPersonAsync("mia", "member");
        var html = (await kit.VisitAsync("/items/new", member)).Html;
        Assert.Contains("<link rel=\"icon\" type=\"image/svg+xml\" href=\"/icon.svg\"><link rel=\"apple-touch-icon\" href=\"/apple-touch-icon.png\">", html);
        Assert.DoesNotContain("favicon", html);
        foreach (var path in new[] { "/favicon.svg", "/favicon.ico", "/favicon-32.png" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
        var icon = await kit.Client.GetByteArrayAsync("/icon-512.png", TestContext.Current.CancellationToken);
        Assert.NotEqual(Own("finance", "/icon-512.png"), icon);
        // the manifest of an opted-in app is byte for byte the one of a plain app
        await using var set = await StartAppKit.StartAsync(db, options: o => o with { AppIcon = "finance" });
        Assert.Equal(await kit.Client.GetStringAsync("/manifest.webmanifest", TestContext.Current.CancellationToken), await set.Client.GetStringAsync("/manifest.webmanifest", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_unknown_icon_id_stops_the_start_with_a_clear_message()
    {
        var e = Assert.Throws<InvalidOperationException>(() => AppIcons.Check(StartAppHost.Options with { AppIcon = "nope" }));
        Assert.Contains("AppIcon \"nope\"", e.Message);
        Assert.Contains("BaseAppIcon", e.Message);
        AppIcons.Check(StartAppHost.Options with { AppIcon = "finance" });
        AppIcons.Check(StartAppHost.Options);
    }
}
