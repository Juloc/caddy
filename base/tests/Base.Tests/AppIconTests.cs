using System.Net;
using System.Text;
using Base.Ui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace Base.Tests;

/// <summary>An app's own symbols join the one icon file at start (KIT-01, decision 677); the file is served as same-origin SVG, so what may join is checked strictly (SEC-02).</summary>
public sealed class AppIconTests
{
    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    private static byte[] Kit()
    {
        using var stream = typeof(IconSprite).Assembly.GetManifestResourceStream(IconSprite.Resource)!;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string Pair(string name, string line = "<path d=\"M4 4h16v16H4z\" fill=\"var(--icon-area,none)\"/>") =>
        $"<symbol id=\"{name}\" viewBox=\"0 0 24 24\">{line}</symbol><symbol id=\"{name}-filled\" viewBox=\"0 0 24 24\">{line}</symbol>";

    private static byte[] File(string symbols) => Bytes($"<svg xmlns=\"http://www.w3.org/2000/svg\">{symbols}</svg>");

    private static Assets Build(string? app)
    {
        var files = new Dictionary<string, byte[]>();
        if (app is not null) files["icons.app.svg"] = Bytes(app);
        return new Assets([typeof(Page).Assembly], files);
    }

    private static async Task<byte[]> ServedAsync(Assets assets)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var host = builder.Build();
        assets.Map(host);
        await host.StartAsync(TestContext.Current.CancellationToken);
        return await host.GetTestClient().GetByteArrayAsync(assets.Url("icons.svg"), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task No_app_file_leaves_the_sprite_unchanged()
    {
        Assert.Equal(Kit(), await ServedAsync(Build(null)));
    }

    [Fact]
    public async Task App_symbol_is_served_and_known_to_Has_Require_Glyph()
    {
        var assets = Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-a")}</svg>");
        var text = Encoding.UTF8.GetString(await ServedAsync(assets));
        Assert.Contains("<symbol id=\"apptest-a\" viewBox=\"0 0 24 24\">", text);
        Assert.Contains("<symbol id=\"apptest-a-filled\"", text);
        Assert.Contains("<symbol id=\"home\"", text);
        Assert.True(IconSprite.Has("apptest-a"));
        Assert.Equal("apptest-a", IconSprite.Require("apptest-a"));
        Assert.Contains("apptest-a-filled", IconSprite.Names);
        Assert.Equal("<path d=\"M4 4h16v16H4z\"/>", IconSprite.Glyph("apptest-a"));
        Assert.True(IconSprite.Has("home"));
        Assert.Throws<ArgumentException>(() => IconSprite.Require("apptest-nope"));
    }

    [Fact]
    public void A_second_registration_with_the_same_drawing_is_fine_and_another_drawing_is_refused()
    {
        Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-twice")}</svg>");
        Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-twice")}</svg>");
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair("apptest-twice", "<circle cx=\"12\" cy=\"12\" r=\"5\"/>"))));
        Assert.Contains("apptest-twice", e.Message);
    }

    [Fact]
    public void Name_of_the_base_is_refused()
    {
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair("home"))));
        Assert.Contains("home", e.Message);
        Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair("Bad_Name"))));
        Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair(new string('a', 41)))));
    }

    [Fact]
    public void Missing_filled_pack_is_refused()
    {
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File("<symbol id=\"apptest-lonely\" viewBox=\"0 0 24 24\"><path d=\"M1 1\"/></symbol>")));
        Assert.Contains("apptest-lonely", e.Message);
        Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File("<symbol id=\"apptest-lonely2-filled\" viewBox=\"0 0 24 24\"><path d=\"M1 1\"/></symbol>")));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<path d=\"M1 1\" onload=\"alert(1)\"/>")]
    [InlineData("<path d=\"M1 1\" style=\"fill:red\"/>")]
    [InlineData("<style>a{}</style>")]
    [InlineData("<foreignObject><div/></foreignObject>")]
    [InlineData("<use href=\"/x.svg#a\"/>")]
    [InlineData("<path d=\"M1 1\" xlink:href=\"x\"/>")]
    [InlineData("<path d=\"M1 1\" fill=\"url(https://example.com/a.svg#b)\"/>")]
    [InlineData("<path d=\"M1 1\" fill=\"red\"/>")]
    [InlineData("<path d=\"M1 1\" id=\"loose\"/>")]
    [InlineData("<defs><path id=\"x\" d=\"M1 1\"/></defs><path d=\"M1 1\" mask=\"url(#other)\"/>")]
    [InlineData("<path d=\"M1 1 &amp; 2\"/>")]
    [InlineData("<![CDATA[x]]>")]
    [InlineData("<g><text>hi</text></g>")]
    [InlineData("<image href=\"data:image/png;base64,AAAA\"/>")]
    public void Script_style_href_on_attributes_and_entities_are_refused(string body)
    {
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair("apptest-bad", body))));
        Assert.True(e.Message.Length > 0);
    }

    [Fact]
    public void A_doctype_with_an_entity_is_refused()
    {
        var text = "<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY e \"x\">]><svg xmlns=\"http://www.w3.org/2000/svg\">" + Pair("apptest-ent") + "</svg>";
        Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), Bytes(text)));
    }

    [Fact]
    public void Defs_with_mask_and_clip_path_of_the_own_symbol_are_accepted()
    {
        var filled = "<defs><clipPath id=\"apptest-m-c\"><path d=\"M4 4h16v16H4z\"/></clipPath><mask id=\"apptest-m-m\" maskUnits=\"userSpaceOnUse\" x=\"-2\" y=\"-2\" width=\"28\" height=\"28\"><rect x=\"-2\" y=\"-2\" width=\"28\" height=\"28\" fill=\"white\" stroke=\"none\"/><g clip-path=\"url(#apptest-m-c)\" fill=\"none\" stroke=\"black\"></g></mask></defs><g mask=\"url(#apptest-m-m)\"><path d=\"M4 4h16v16H4z\" fill=\"var(--icon-area,none)\"/></g>";
        var merged = Encoding.UTF8.GetString(IconSprite.Merge(Kit(), File($"<symbol id=\"apptest-m\" viewBox=\"0 0 24 24\"><path d=\"M4 4h16v16H4z\"/></symbol><symbol id=\"apptest-m-filled\" viewBox=\"0 0 24 24\">{filled}</symbol>")));
        Assert.Contains("mask=\"url(#apptest-m-m)\"", merged);
    }

    [Fact]
    public void An_id_that_is_taken_in_the_merged_file_is_refused()
    {
        var kitId = System.Text.RegularExpressions.Regex.Match(Encoding.UTF8.GetString(Kit()), "<clipPath id=\"([a-z0-9]+)\"").Groups[1].Value;
        var body = $"<defs><clipPath id=\"{kitId}\"><path d=\"M1 1\"/></clipPath></defs><path d=\"M1 1\"/>";
        Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File(Pair("apptest-dupid", body))));
    }

    [Fact]
    public void A_defs_id_equal_to_another_symbols_id_is_refused()
    {
        var body = "<defs><clipPath id=\"apptest-clash-filled\"><path d=\"M1 1\"/></clipPath></defs><path d=\"M1 1\"/>";
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File($"<symbol id=\"apptest-clash\" viewBox=\"0 0 24 24\">{body}</symbol><symbol id=\"apptest-clash-filled\" viewBox=\"0 0 24 24\"><path d=\"M1 1\"/></symbol>")));
        Assert.Contains("apptest-clash", e.Message);
    }

    [Fact]
    public void A_harmless_name_with_a_word_of_the_block_list_is_accepted()
    {
        IconSprite.Merge(Kit(), File(Pair("description")));
        IconSprite.Merge(Kit(), File(Pair("style-a")));
        Assert.True(IconSprite.Has("description"));
    }

    [Fact]
    public void A_byte_order_mark_is_ignored()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(File(Pair("apptest-bom"))).ToArray();
        Assert.Contains("apptest-bom-filled", Encoding.UTF8.GetString(IconSprite.Merge(Kit(), bytes)));
    }

    [Fact]
    public void A_dot_is_marked_whatever_the_attribute_order()
    {
        IconSprite.Merge(Kit(), File(Pair("apptest-dot", "<circle cx=\"12\" cy=\"12\" r=\"2\" stroke=\"none\" fill=\"currentColor\"/>")));
        Assert.Equal("<circle cx=\"12\" cy=\"12\" r=\"2\" class=\"d\"/>", IconSprite.Glyph("apptest-dot"));
    }

    [Fact]
    public void Other_viewbox_is_refused()
    {
        var e = Assert.Throws<InvalidOperationException>(() => IconSprite.Merge(Kit(), File("<symbol id=\"apptest-vb\" viewBox=\"0 0 32 32\"><path d=\"M1 1\"/></symbol><symbol id=\"apptest-vb-filled\" viewBox=\"0 0 24 24\"><path d=\"M1 1\"/></symbol>")));
        Assert.Contains("apptest-vb", e.Message);
    }

    [Fact]
    public async Task App_file_is_not_served_alone()
    {
        var assets = Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-alone")}</svg>");
        Assert.False(assets.Has("icons.app.svg"));
        Assert.True(assets.Has("icons.svg"));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var host = builder.Build();
        assets.Map(host);
        await host.StartAsync(TestContext.Current.CancellationToken);
        var client = host.GetTestClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(assets.Url("icons.svg").Replace("icons.svg", "icons.app.svg"), TestContext.Current.CancellationToken)).StatusCode);
        var sprite = await client.GetAsync(assets.Url("icons.svg"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, sprite.StatusCode);
        Assert.Contains("apptest-alone-filled", await sprite.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Build_id_changes_with_the_app_file()
    {
        var none = Build(null).BuildId;
        var a = Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-id1")}</svg>").BuildId;
        var b = Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-id2")}</svg>").BuildId;
        Assert.NotEqual(none, a);
        Assert.NotEqual(a, b);
        Assert.Equal(a, Build($"<svg xmlns=\"http://www.w3.org/2000/svg\">{Pair("apptest-id1")}</svg>").BuildId);
    }
}
