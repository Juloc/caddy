namespace Base.Tests;

/// <summary>
/// The dialog over the page (decision 483, SEC-05): the check of the address the script fetches a dialog from is one pure function (<c>DialogUrl.js</c>), run in node; the script is read for the things that must never be there.
/// </summary>
public class DialogHostTests
{
    private static string Host => Repo.Read("src", "Base.Ui", "Components", "DialogHost", "DialogHost.js");

    [Fact]
    public async Task The_dialog_is_fetched_from_this_origin_only()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the script is still read by the test beside this one");
        var dir = Directory.CreateTempSubdirectory("base-dialog-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "DialogHost", "DialogUrl.js"), Path.Combine(dir.FullName, "DialogUrl.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "dialog-url.test.mjs"), Path.Combine(dir.FullName, "dialog-url.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "dialog-url.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task The_settings_page_goes_to_its_first_area_only_on_a_wide_screen_and_never_to_itself()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here");
        var dir = Directory.CreateTempSubdirectory("base-settings-");
        try
        {
            File.Copy(Repo.Path_("src", "Base.Ui", "Components", "SettingsLayout", "SettingsLayout.js"), Path.Combine(dir.FullName, "SettingsLayout.mjs"));
            File.Copy(Repo.Path_("tests", "Base.Tests", "js", "settings-first.test.mjs"), Path.Combine(dir.FullName, "settings-first.test.mjs"));
            var start = new System.Diagnostics.ProcessStartInfo(node!, ["--test", "settings-first.test.mjs"]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, string.Join('\n', output.Split('\n').Where(l => l.Contains("not ok") || l.Contains("Error") || l.Contains("expected") || l.Contains("actual")).Take(20)) + error);
        }
        finally { dir.Delete(true); }
        var script = Repo.Read("src", "Base.Ui", "Components", "SettingsLayout", "SettingsLayout.js");
        Assert.Contains("location.replace(to)", script);       // replace: Back does not return to the empty list
        Assert.Contains("(min-width: 900px)", script);
    }

    [Fact]
    public void A_4xx_page_without_a_card_shows_its_alert_words_in_the_dialog_as_text()
    {
        var host = Host;
        Assert.Contains("querySelector('[role=alert]')", host);
        Assert.Contains("n.textContent = say", host);   // plain text, never markup (SEC-05)
    }

    [Fact]
    public void The_script_asks_the_address_check_before_every_fetch_and_inserts_no_markup_from_a_string()
    {
        var host = Host;
        Assert.DoesNotContain("innerHTML", host);
        Assert.DoesNotContain("insertAdjacentHTML", host);
        Assert.DoesNotContain("outerHTML", host);
        Assert.DoesNotContain("document.write", host);
        Assert.Contains("import { dialogUrl } from './DialogUrl.js'", host);
        Assert.Contains("dialogUrl(href, location.href)", host);       // open(): no address of another origin is fetched
        Assert.Contains("querySelectorAll('dialog.sheet.as-page')", host);  // only the card is taken from an answer
        Assert.Contains("querySelector('dialog.sheet:has(form#really-form)')", host);  // and the Really card of decision 762 first, not the page's own card again
    }

    [Fact]
    public void Closing_a_dialog_whose_post_came_back_with_a_card_loads_the_page_under_it_again()
    {
        var host = Host;
        Assert.Contains("if (own === host) { posted = true; show(got.card); }", host);   // a card answered a post of the dialog over the page
        Assert.Contains("if (again) { done(to || location.href); return; }", host);      // closing then reloads the page, or goes where the closing link points
        Assert.Contains("leaveTo = a.href; close();", host);
    }
}
