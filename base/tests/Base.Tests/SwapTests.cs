using System.Buffers;
using System.Text;
using Base.Ui;
using Base.Web;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>Post and swap (decision 731) and the bottom sheet with its add bar (decision 732): what the server writes, and what the scripts must never do.</summary>
public class SwapTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);

    private static string Render(IComponent c, PageUses? uses = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "tok-123", null, uses);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_swap_form_is_still_a_plain_post_form_with_the_token_inside_an_element_that_names_its_parts()
    {
        var uses = new PageUses();
        var html = Render(new Form("/today/add", new Button("common.save", ButtonKind.Primary)) { SwapParts = ["today", "side", "today"] }, uses);
        Assert.StartsWith("<b-swap data-parts=\"today side\"><form", html);
        Assert.EndsWith("</form></b-swap>", html);
        Assert.Contains("method=\"post\"", html);
        Assert.Contains("action=\"/today/add\"", html);
        Assert.Contains($"<input type=\"hidden\" name=\"{Base.Service.RequestChecks.TokenField}\" value=\"tok-123\">", html);       // SEC-04: the background post carries the very body the form would send
        Assert.Equal(["c/Swap.js"], uses.Files);
        // a form that names no parts is as before: no element, no script
        var plainUses = new PageUses();
        var plain = Render(new Form("/today/add", new Button("common.save", ButtonKind.Primary)), plainUses);
        Assert.DoesNotContain("b-swap", plain);
        Assert.Empty(plainUses.Files);
        // a form that only asks is never swapped
        Assert.DoesNotContain("b-swap", Render(new Form("/search", new Button("common.save", ButtonKind.Primary)) { Get = true, SwapParts = ["today"] }));
    }

    [Fact]
    public void A_tick_button_swaps_when_it_names_parts_and_keeps_its_token_and_field()
    {
        var html = Render(new TickButton("/t/1/tick", done: false, "common.save") { SwapParts = ["today"], Fields = [("id", "7")] });
        Assert.StartsWith("<b-swap data-parts=\"today\"><form", html);
        Assert.Contains($"name=\"{Base.Service.RequestChecks.TokenField}\" value=\"tok-123\"", html);
        Assert.Contains("name=\"id\" value=\"7\"", html);
        Assert.Contains("name=\"done\" value=\"true\"", html);
        Assert.DoesNotContain("b-swap", Render(new TickButton("/t/1/tick", done: false, "common.save")));
    }

    [Fact]
    public void A_tick_button_writes_the_optional_focus_key_on_its_button_only_when_given()
    {
        var html = Render(new TickButton("/t/1/tick", done: false, "common.save") { SwapParts = ["today"], SwapFocus = "item-7" });
        Assert.Contains("<button class=\"tick-button\" type=\"submit\" data-swap-focus=\"item-7\"", html);
        Assert.DoesNotContain("data-swap-focus", Render(new TickButton("/t/1/tick", done: false, "common.save") { SwapParts = ["today"] }));
    }

    [Fact]
    public void A_part_carries_its_name_written_by_the_server_and_a_bad_name_is_a_mistake_of_the_code()
    {
        Assert.Equal("<div class=\"swap-part\" data-swap=\"today-groups\"><p>x</p></div>", Render(new SwapPart("today-groups", new El(Tag.P, new Text("x")))));
        Assert.Throws<ArgumentException>(() => Render(new SwapPart("Today Groups")));
        Assert.Throws<ArgumentException>(() => Render(new SwapPart("")));
        Assert.Throws<ArgumentException>(() => Render(new Form("/x", new Text("")) { SwapParts = ["a\" onclick=\"x"] }));
        Assert.Throws<ArgumentException>(() => Render(new Form("/x", new Text("")) { SwapParts = [.. Enumerable.Range(0, 21).Select(i => "p" + i)] }));
        Assert.Equal("data-swap", Swap.PartAttr.Name);
    }

    [Fact]
    public void A_bottom_sheet_is_an_element_with_a_scrim_link_back_a_titled_card_and_a_script_and_the_bar_links_to_it()
    {
        var uses = new PageUses();
        var html = Render(new BottomSheet("quick-add", "common.save", new Text("body")), uses);
        Assert.StartsWith("<b-sheet class=\"quick-sheet\" id=\"quick-add\" role=\"dialog\" aria-labelledby=\"quick-add-title\">", html);
        Assert.Contains("<a class=\"qa-scrim\" href=\"#\"", html);
        Assert.Contains("<div class=\"qa-card\"", html);
        Assert.Contains("<h2 class=\"sheet-title\" id=\"quick-add-title\">", html);
        Assert.Contains("href=\"#\"", html[html.IndexOf("sheet-head", StringComparison.Ordinal)..]);       // the close link
        Assert.Contains("<div class=\"sheet-body\">body</div>", html);
        Assert.Equal(["c/BottomSheet.js"], uses.Files);
        Assert.Equal("#quick-add", BottomSheet.Opener("quick-add"));
        Assert.Throws<ArgumentException>(() => BottomSheet.Opener("a b"));
        Assert.Throws<ArgumentException>(() => Render(new BottomSheet("A.b", "common.save")));
        var bar = Render(new AddBar("quick-add", "common.save"));
        Assert.StartsWith("<a class=\"add-bar\" href=\"#quick-add\"><span class=\"plus\">", bar);
        Assert.EndsWith("</a>", bar);
    }

    [Fact]
    public void The_scripts_post_to_this_origin_with_the_forms_own_body_put_in_no_markup_from_a_string_and_never_post_twice()
    {
        var swap = Repo.Read("src", "Base.Ui", "Components", "Swap", "Swap.js");
        Assert.Contains("credentials: 'same-origin'", swap);
        Assert.Contains("new FormData(form, submitter", swap);                // the same body, the token field in it (SEC-04)
        Assert.DoesNotContain("X-Base", swap);                                  // no header takes the token's place
        Assert.DoesNotMatch(@"innerHTML|insertAdjacentHTML|outerHTML|document\.write|eval\(|XMLHttpRequest|sendBeacon", swap);
        Assert.Contains("fallback({ sent: true }) === 'reload'", swap);         // a rejected fetch: the post may have arrived, so a get of the current page, never a second post
        Assert.DoesNotContain("location.assign(answer.url)", swap);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(swap, @"form\.submit\(\)"));
        var sheet = Repo.Read("src", "Base.Ui", "Components", "BottomSheet", "BottomSheet.js");
        Assert.DoesNotMatch(@"innerHTML|insertAdjacentHTML|fetch\(|eval\(", sheet);
    }

    [Fact]
    public async Task What_the_swap_decides_without_the_page_is_checked_in_node()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the script is still read by the test beside this one");
        var dir = Directory.CreateTempSubdirectory("base-swap-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "Swap", "SwapPlan.js"), Path.Combine(dir.FullName, "SwapPlan.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "swap-plan.test.mjs"), Path.Combine(dir.FullName, "swap-plan.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "swap-plan.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }
}
