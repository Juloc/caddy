using System.Net;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>
/// The catalogue's stable ids and its isolated preview (plan of the UI layer, step 3): an id never changes (<c>catalogue-ids.txt</c>), the bare answer of one example may be framed by its own origin only,
/// and only the single view frames it. Every other page keeps <c>frame-ancestors 'none'</c> (SEC-02).
/// </summary>
public class CataloguePreviewTests
{
    private static readonly string IdsPath = Repo.Path_("src", "Base.Web", "Catalogue", "catalogue-ids.txt");

    private const string Removed = "# removed: ";

    /// <summary>What is wrong between the ids of the code and the lines of the file: an id of the file that is neither an entry nor marked removed, an entry the file lacks, a removed id that is an entry again.</summary>
    internal static List<string> Problems(IEnumerable<string> entries, IEnumerable<string> lines)
    {
        var ids = entries.ToHashSet();
        var listed = new HashSet<string>();
        var removed = new HashSet<string>();
        var problems = new List<string>();
        foreach (var raw in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (raw.StartsWith(Removed, StringComparison.Ordinal))
            {
                var rest = raw[Removed.Length..];
                var at = rest.IndexOf(" - ", StringComparison.Ordinal);
                if (at <= 0 || rest[(at + 3)..].Trim().Length == 0) problems.Add("a removed line needs '<id> - <reason>': " + raw);
                else removed.Add(rest[..at]);
            }
            else if (raw.StartsWith('#')) continue;
            else if (!listed.Add(raw)) problems.Add("listed twice: " + raw);
        }
        foreach (var id in listed.Where(i => !ids.Contains(i))) problems.Add($"'{id}' is in catalogue-ids.txt but no example has it: a renamed title needs Id = \"{id}\" on the example, a removed example a line '{Removed}{id} - <reason>'");
        foreach (var id in removed.Where(ids.Contains)) problems.Add($"'{id}' is marked removed but an example has it again");
        foreach (var id in ids.Where(i => !listed.Contains(i))) problems.Add($"'{id}' is an example but not in catalogue-ids.txt: add the line");
        return problems;
    }

    [Fact]
    public void Every_id_of_the_file_is_an_example_or_marked_removed_and_every_example_is_in_the_file()
    {
        var ids = Catalogue.Entries.Select(e => e.Id).ToList();
        if (Environment.GetEnvironmentVariable("CATALOGUE_IDS_WRITE") == "1")
        {
            var kept = File.Exists(IdsPath) ? File.ReadAllLines(IdsPath).Where(l => l.StartsWith(Removed, StringComparison.Ordinal)) : [];
            File.WriteAllText(IdsPath, string.Join('\n', ids.Order(StringComparer.Ordinal).Concat(kept.Order(StringComparer.Ordinal))) + "\n");
        }
        var lines = File.ReadAllLines(IdsPath);
        var problems = Problems(ids, lines);
        Assert.True(problems.Count == 0, string.Join("\n", problems) + "\n(CATALOGUE_IDS_WRITE=1 writes the file from the examples; look at the diff before you commit it)");
        var listed = lines.Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(listed.Order(StringComparer.Ordinal), listed);       // sorted, so a diff shows one line
    }

    [Fact]
    public void The_id_rule_on_a_small_sample()
    {
        string[] entries = ["badge", "chips"];
        Assert.Empty(Problems(entries, ["badge", "chips"]));
        Assert.Empty(Problems(entries, ["badge", "chips", "# removed: old-card - folded into badge", "# a comment"]));
        // a title that changed (the id is no longer an entry)
        Assert.Contains(Problems(["badge", "chip-row"], ["badge", "chips"]), p => p.Contains("'chips' is in catalogue-ids.txt") && p.Contains("Id = \"chips\""));
        // a new example without its line
        Assert.Contains(Problems(entries, ["badge"]), p => p.Contains("'chips' is an example but not in catalogue-ids.txt"));
        // removed with a reason is fine; without a reason, or an id that came back, it is not
        Assert.DoesNotContain(Problems(["badge"], ["badge", "# removed: chips - gone"]), p => p.Contains("chips"));
        Assert.Contains(Problems(["badge"], ["badge", "# removed: chips"]), p => p.Contains("needs '<id> - <reason>'"));
        Assert.Contains(Problems(entries, ["badge", "chips", "# removed: chips - back again"]), p => p.Contains("marked removed but an example has it again"));
        Assert.Contains(Problems(entries, ["badge", "badge", "chips"]), p => p.Contains("listed twice"));
    }

    [Fact]
    public void A_title_that_changes_keeps_its_id_through_the_attribute()
    {
        var withId = new ExampleAttribute("Actions", "New title", "note") { Id = "old-title" };
        Assert.Equal("old-title", withId.Id);
        Assert.Null(new ExampleAttribute("Actions", "Plain", "note").Id);
        Assert.Equal("toggle-chip", Catalogue.Slug("Toggle chip"));
    }

    private static string Csp(HttpResponseMessage r) => r.Headers.GetValues("Content-Security-Policy").Single();

    [Fact]
    public async Task The_frames_of_the_preview_are_allowed_to_the_bare_answer_and_the_single_view_only()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        // another page of the app: nobody frames it, it frames nothing
        var normal = await kit.Client.SendAsync(kit.Get("/settings", viewer.Token));
        Assert.Contains("frame-ancestors 'none'", Csp(normal));
        Assert.DoesNotContain("frame-src", Csp(normal));
        Assert.Equal("DENY", normal.Headers.GetValues("X-Frame-Options").Single());

        // the long page: never framed, and it gains no frame-src
        var whole = await kit.Client.SendAsync(kit.Get("/base/catalog", viewer.Token));
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Contains("frame-ancestors 'none'", Csp(whole));
        Assert.DoesNotContain("frame-src", Csp(whole));
        Assert.DoesNotContain("<iframe", await StartAppKit.Html(whole));
        // an unknown id is the long page too
        var unknown = await kit.Client.SendAsync(kit.Get("/base/catalog?only=nope&bare=1&scheme=dark", viewer.Token));
        Assert.Contains("frame-ancestors 'none'", Csp(unknown));
        Assert.DoesNotContain("frame-src", Csp(unknown));
        var unknownHtml = await StartAppKit.Html(unknown);
        Assert.Contains("class=\"cat-group\" id=\"g-frame\"", unknownHtml);                          // the first group (decision 816)
        Assert.DoesNotContain("nope", unknownHtml);                                                  // nothing of the query is echoed
        Assert.DoesNotContain("<iframe", unknownHtml);

        // the single view: frame-src 'self' and nothing wider, still never framed itself; four frames of the bare answer
        var single = await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons", viewer.Token));
        var singleCsp = Csp(single);
        Assert.Contains("frame-ancestors 'none'", singleCsp);
        Assert.Contains("; frame-src 'self'", singleCsp);
        Assert.EndsWith("frame-src 'self'", singleCsp);
        Assert.Equal("DENY", single.Headers.GetValues("X-Frame-Options").Single());
        var singleHtml = await StartAppKit.Html(single);
        foreach (var (width, scheme) in new[] { ("375", "light"), ("375", "dark"), ("1280", "light"), ("1280", "dark") })
            Assert.Contains($"src=\"/base/catalog?only=buttons&amp;bare=1&amp;scheme={scheme}\" title=\"{width} px, {scheme}\"", singleHtml);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(singleHtml, "<iframe ").Count);
        Assert.Contains("id=\"c-buttons\"", singleHtml);

        // the bare answer: its own origin may frame it and nobody else; it frames nothing
        var bare = await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons&bare=1&scheme=dark", viewer.Token));
        Assert.Equal(HttpStatusCode.OK, bare.StatusCode);
        var bareCsp = Csp(bare);
        Assert.Contains("frame-ancestors 'self';", bareCsp);
        Assert.DoesNotContain("frame-ancestors 'none'", bareCsp);
        Assert.DoesNotContain("frame-src", bareCsp);
        Assert.DoesNotContain("*", bareCsp);
        Assert.Equal(bareCsp.Replace("frame-ancestors 'self'", "frame-ancestors 'none'"), Csp(normal));        // the one difference to every other page
        Assert.Equal("SAMEORIGIN", bare.Headers.GetValues("X-Frame-Options").Single());
        var bareHtml = await StartAppKit.Html(bare);
        Assert.Contains("<html lang=\"en\" data-scheme=\"dark\"", bareHtml);
        Assert.Contains("class=\"cat-bare\"", bareHtml);
        Assert.Contains("tokens.css", bareHtml);
        Assert.Contains("kit.css", bareHtml);
        Assert.DoesNotContain("cat-code", bareHtml);                                                 // no code block
        Assert.DoesNotContain("cat-index", bareHtml);                                                // no menu
        Assert.DoesNotContain("<nav", bareHtml);                                                     // no shell
        Assert.DoesNotContain("<iframe", bareHtml);
        Assert.DoesNotContain("manifest", bareHtml);

        // the same permission as the catalogue
        var anonymous = await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons&bare=1"));
        Assert.Equal(HttpStatusCode.SeeOther, anonymous.StatusCode);
    }

    [Fact]
    public async Task A_scheme_other_than_light_or_dark_is_ignored_and_never_kept()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        foreach (var odd in new[] { "sepia", "DARK", "dark%22%20onload%3D%22x", "", "light,dark", "%3Cb%3E" })
        {
            var r = await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons&bare=1&scheme=" + odd, viewer.Token));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var html = await StartAppKit.Html(r);
            Assert.DoesNotContain("data-scheme", html);                                              // the person has no choice of their own here
            Assert.DoesNotContain("onload", html);
            Assert.DoesNotContain("sepia", html);
            Assert.DoesNotContain("light,dark", html);
            Assert.False(r.Headers.Contains("Set-Cookie"));
        }

        // light and dark are taken for that answer only: the next page has the person's own (none)
        var light = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons&bare=1&scheme=light", viewer.Token)));
        Assert.Contains("data-scheme=\"light\"", light);
        var after = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/base/catalog?only=buttons&bare=1", viewer.Token)));
        Assert.DoesNotContain("data-scheme", after);
        Assert.DoesNotContain("data-scheme", await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/settings", viewer.Token))));
    }
}
