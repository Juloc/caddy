using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>
/// The catalogue of the base at <c>/base/catalog</c> (KIT-02): every component of Base.Ui has a living example with its C#, and the page keeps the guard and its own budget.
/// A component is anything public in Base.Ui that implements <see cref="IComponent"/>, plus the few public non-components a page is built from (<see cref="Catalogue"/>.Required).
/// </summary>
public class CatalogueTests
{
    [Fact]
    public void Every_public_component_of_Base_Ui_has_an_entry_in_the_catalogue()
    {
        var covered = Catalogue.Entries.SelectMany(e => e.Covers).Select(Catalogue.Open).ToHashSet();
        var missing = Catalogue.Required(typeof(Page).Assembly).Select(Catalogue.Open).Where(t => !covered.Contains(t)).Select(t => t.Name).Order().ToArray();
        Assert.True(missing.Length == 0, "No entry in the catalogue (KIT-02; add an example to CatalogueExamples.cs) for: " + string.Join(", ", missing));
        // the rule is not empty: the components that are certainly there are found
        var required = Catalogue.Required(typeof(Page).Assembly).Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "Button", "Table`1", "Notice", "DialogCard", "Confirm", "ErrorCard", "FormControl", "Icon", "RowAction" }, required);
    }

    [Fact]
    public void Every_example_shows_its_code_and_covers_something()
    {
        Assert.True(Catalogue.Entries.Count >= 20);
        foreach (var e in Catalogue.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Code), e.Title);
            Assert.NotEmpty(e.Covers);
            Assert.DoesNotContain("// show", e.Code);
        }
        // the code under an example is the text of the example itself: here the first button of the first example
        Assert.Contains("new Button(\"catalog.btn.primary\", ButtonKind.Primary)", Catalogue.Entries.Single(e => e.Id == "buttons").Code);
    }

    [Fact]
    public async Task The_page_needs_a_session_and_shows_every_example_living_with_its_code()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "de");        // any role; the page is English whatever the person's language

        var anonymous = await kit.Client.SendAsync(kit.Get("/base/catalog"));
        Assert.Equal(HttpStatusCode.SeeOther, anonymous.StatusCode);
        Assert.StartsWith("/sign-in", anonymous.Headers.Location!.OriginalString);

        // one page per group (decision 816): each holds only its group's examples and links every group; together they hold every example
        var response = await kit.Client.SendAsync(kit.Get("/base/catalog", viewer.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = "";
        var largest = 0;
        foreach (var group in Catalogue.Groups)
        {
            var page = await kit.Client.SendAsync(kit.Get("/base/catalog?group=" + Catalogue.GroupSlug(group), viewer.Token));
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var text = await StartAppKit.Html(page);
            foreach (var e in Catalogue.Entries) Assert.Equal(e.Group == group, text.Contains($"id=\"c-{e.Id}\""));
            foreach (var other in Catalogue.Groups) Assert.Contains($"href=\"/base/catalog?group={Catalogue.GroupSlug(other)}\"", text);
            Assert.Contains($"href=\"/base/catalog?group={Catalogue.GroupSlug(group)}\" aria-current=\"page\"", text);
            Assert.Equal("calls=3, trips=3, kb=220, declared=1", page.Headers.GetValues("X-Base-Budget").Single());
            var bytes = int.Parse(Regex.Match(StartAppKit.Counts(page), @"bytes=(\d+)").Groups[1].Value);
            Assert.InRange(bytes, 1, 220_000);        // every group page stays under the page's budget
            largest = Math.Max(largest, bytes);
            html += text;
        }
        Console.WriteLine("catalogue: largest group page " + largest + " bytes");
        Assert.Equal(await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?group=" + Catalogue.GroupSlug(Catalogue.Groups[0]), viewer.Token))), await StartAppKit.Html(response));   // no group: the first
        var odd = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?group=nope%3Cb%3E", viewer.Token)));
        Assert.Equal(await StartAppKit.Html(response), odd);                                       // an unknown group shows the first, nothing is echoed
        foreach (var e in Catalogue.Entries)
        {
            Assert.Contains($"id=\"c-{e.Id}\"", html);
            Assert.Contains(System.Net.WebUtility.HtmlEncode(e.Code.Split('\n')[0]), html);          // the first line of its C#, encoded
        }
        // living: real components, in their kinds and states
        Assert.Contains("class=\"btn dgo\"", html);
        Assert.Contains("class=\"field invalid\"", html);                                            // the field in error
        Assert.Contains("class=\"field-error\"", html);
        Assert.Contains("<table class=\"table rich\"", html);
        Assert.Contains("class=\"notice danger\" role=\"alert\"", html);
        Assert.Contains("<dialog class=\"sheet as-page", html);
        Assert.Contains("class=\"state\"", html);                                                    // the error card
        Assert.Contains("&lt;b&gt;Encoded&lt;/b&gt; &amp; safe", html);
        Assert.DoesNotContain("<b>Encoded</b>", html);
        // every icon of the sprite, in both packs
        foreach (var name in IconSprite.Names.Where(n => !n.EndsWith("-filled")))
        {
            Assert.Contains($"icons.svg#{name}\"", html);
            Assert.Contains($"icons.svg#{name}-filled\"", html);
        }
        Assert.Contains("lang=\"de\"", html);                                                        // (the frame follows the person; the examples' texts are the same words in both languages)
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/)", html);                     // the catalogue shows the parts that need script, which are module files under the build id; nothing inline

        // its own budget: the declared size and the usual counts
        var m = Regex.Match(StartAppKit.Counts(response), @"calls=(\d+), trips=(\d+), statements=\d+, bytes=(\d+)");
        Assert.Equal("0", m.Groups[1].Value);
        Assert.InRange(int.Parse(m.Groups[2].Value), 0, 3);
        Assert.InRange(int.Parse(m.Groups[3].Value), 1, 220_000);

        // the page tells its budget, so the walkthrough compares the counts with the page's own (TEST-04); another page has the default
        Assert.Equal("calls=3, trips=3, kb=220, declared=1", response.Headers.GetValues("X-Base-Budget").Single());
        Assert.Equal("calls=3, trips=3, kb=100", (await kit.Client.SendAsync(kit.Get("/settings", viewer.Token))).Headers.GetValues("X-Base-Budget").Single());

        // a form of the page comes back to it with a hint, so the forms and the hint can be tried
        var token = viewer.FormToken;
        var sent = await kit.Client.SendAsync(kit.Post("/base/catalog", viewer, token, []));
        Assert.Equal(HttpStatusCode.SeeOther, sent.StatusCode);
        Assert.Equal("/base/catalog", sent.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/base/catalog", viewer, "wrong", []))).StatusCode);
    }

    [Fact]
    public async Task One_example_alone_with_a_way_back_and_no_example_steals_the_focus()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        var whole = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?group=" + Catalogue.GroupSlug(Catalogue.Entries.Single(e => e.Id == "auth-card").Group), viewer.Token)));
        Assert.DoesNotContain("autofocus", whole);                                                  // an example would scroll the whole page to itself
        Assert.Contains("href=\"/base/catalog?only=auth-card\"", whole);                           // each title links to its own view

        var one = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?only=auth-card", viewer.Token)));
        Assert.Contains("id=\"c-auth-card\"", one);
        Assert.DoesNotContain("id=\"c-buttons\"", one);
        Assert.Contains($"href=\"/base/catalog?group={Catalogue.GroupSlug(Catalogue.Entries.Single(e => e.Id == "auth-card").Group)}#c-auth-card\"", one);      // the way back leads to the group page of the example
        Assert.Contains("The whole catalogue", one);

        var unknown = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?only=nope", viewer.Token)));
        Assert.Contains($"id=\"c-{Catalogue.Entries.First(e => e.Group == Catalogue.Groups[0]).Id}\"", unknown);      // an unknown name shows the first group
        var anonymous = await kit.Client.SendAsync(kit.Get("/base/catalog?only=auth-card"));
        Assert.Equal(HttpStatusCode.SeeOther, anonymous.StatusCode);                                // the same permission
    }
}
