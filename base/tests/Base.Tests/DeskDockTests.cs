using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// The windows an app asks the desk for (decision 501, SEC-05; the pills of decision 475 are gone): the filter that decides which messages the desk takes runs in node (it is one pure function, <c>DeskOpenFilter.js</c>); the desk and the
/// helper are read here for the things that must never be there (markup from a message, a target origin of "*", a message listener that does not check its source).
/// </summary>
public class DeskDockTests
{
    private static string Desk => Repo.Read("src", "Base.Ui", "Components", "DeskFrame", "Desk.js");
    private static string Helper => Repo.Read("src", "Base.Ui", "Kit", "dock.js");

    [Fact]
    public async Task The_message_filter_takes_only_the_windows_own_frame_and_origin_and_an_address_of_that_origin()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the desk and the helper are still read by the tests beside this one");
        var dir = Directory.CreateTempSubdirectory("base-desk-open-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "DeskFrame", "DeskOpenFilter.js"), Path.Combine(dir.FullName, "DeskOpenFilter.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "desk-open-filter.test.mjs"), Path.Combine(dir.FullName, "desk-open-filter.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "desk-open-filter.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_desk_draws_titles_from_text_only_and_listens_once_to_the_frames_it_made()
    {
        var desk = Desk;
        Assert.DoesNotContain("innerHTML", desk);
        Assert.DoesNotContain("outerHTML", desk);
        Assert.DoesNotContain("insertAdjacentHTML", desk);
        Assert.DoesNotContain("DOMParser", desk);
        Assert.DoesNotContain("createContextualFragment", desk);
        Assert.Single(Regex.Matches(desk, @"addEventListener\('message'"));                    // ONE listener
        Assert.Contains("acceptOpen(e, ", desk);
        Assert.Contains("f.contentWindow === e.source", desk);
        Assert.DoesNotContain("postMessage", desk);                                            // the desk answers nobody: no pill, no pick
        Assert.DoesNotContain("base.dock", desk);                                              // the pills are gone: base.dock messages are never read
        Assert.Contains("textContent", desk);
    }

    [Fact]
    public void The_helper_posts_to_the_parent_at_the_desk_origin_only_and_keeps_the_old_calls_as_no_ops()
    {
        var helper = Helper;
        Assert.DoesNotContain("'*'", helper);
        Assert.DoesNotContain("\"*\"", helper);
        Assert.DoesNotContain("innerHTML", helper);
        Assert.Matches(@"window\.parent\.postMessage\(message, desk\)", helper);
        Assert.Contains("window.parent !== window", helper);                                   // not framed: nothing
        Assert.Contains("base.desk.open", helper);
        Assert.Contains("base.desk.title", helper);
        Assert.Contains("window.baseDock = baseDock", helper);                                 // kept, harmless
        Assert.DoesNotContain("addEventListener", helper);                                     // the helper hears nobody
    }

    [Fact]
    public void A_window_follows_the_title_of_its_page_and_nodesk_is_taken_out_of_the_address_before_the_hash()
    {
        var desk = Desk;
        Assert.Contains("#follow(win, frame)", desk);
        Assert.Contains("MutationObserver", desk);
        Assert.DoesNotContain("'nodesk=1'", desk.Replace("searchParams.set('nodesk', '1')", ""));      // the mark goes through the one function that keeps the #hash last (decision 509)
        var kit = Repo.Read("src", "Base.Ui", "Kit", "kit.js");
        Assert.Contains("searchParams.delete('nodesk')", kit);
        Assert.Contains("history.replaceState", kit);
    }

    [Fact]
    public void A_window_of_an_own_place_is_matched_to_its_pinned_taskbar_entry_by_address_so_no_extra_icon_is_made()
    {
        var desk = Desk;
        Assert.Contains("#shows(item, win)", desk);
        Assert.Contains("covered.has(win)", desk);                                             // an extra icon only for a window no pinned entry shows
        Assert.Contains("list.includes(front)", desk);                                        // the front bar goes to the entry that shows the front window
    }

    [Fact]
    public void A_folder_icon_on_the_wall_is_selected_by_one_click_and_opened_once_by_a_double_click_or_enter()
    {
        var desk = Desk;
        Assert.Contains(".d-icons button.tl.folder", desk);
        Assert.Contains("!panel.matches(':popover-open')", desk);                              // never toggled: the two clicks of a double-click must not open and shut it
        Assert.Contains("showPopover", desk);
    }
}
