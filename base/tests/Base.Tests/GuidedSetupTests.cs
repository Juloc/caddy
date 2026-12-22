using System.Text.RegularExpressions;
using System.Net;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The guided setup (decision 796): the pure logic (next step, count, finished, skip, unknown stored keys), the check of the declaration at the start, and the pages on the start app: administrators only, the form token, skip and the end page, the banner and its hiding. Throwaway values only.
/// </summary>
public class GuidedSetupTests
{
    private static SetupStep Step(string key, bool maySkip = true, string link = "/x") => new(key, new Localized("Step " + key, "Schritt " + key), null, link, maySkip, _ => ValueTask.FromResult(false));

    private static IReadOnlySet<string> Done(params string[] keys) => new HashSet<string>(keys);

    [Fact]
    public void The_next_step_is_the_first_that_is_neither_done_nor_skipped_and_the_count_and_the_end_follow()
    {
        SetupStep[] steps = [Step("a"), Step("b"), Step("c", maySkip: false)];
        var none = SetupState.None;
        Assert.Equal("a", SetupPlan.Next(steps, Done(), none)!.Key);
        Assert.Equal("b", SetupPlan.Next(steps, Done("a"), none)!.Key);
        var skipped = new SetupState(true, false, ["b"]);
        Assert.Equal("c", SetupPlan.Next(steps, Done("a"), skipped)!.Key);
        Assert.Equal(1, SetupPlan.DoneCount(steps, Done("a")));           // a skipped step is not done
        Assert.False(SetupPlan.Finished(steps, Done("a"), skipped));
        Assert.True(SetupPlan.Finished(steps, Done("a", "c"), skipped));
        Assert.Equal(["b"], SetupPlan.SkippedOpen(steps, Done("a", "c"), skipped).Select(s => s.Key));
        // resume: the open step first, else the first one put off, else nothing
        Assert.Equal("c", SetupPlan.Resume(steps, Done("a"), skipped)!.Key);
        Assert.Equal("b", SetupPlan.Resume(steps, Done("a", "c"), skipped)!.Key);
        Assert.Null(SetupPlan.Resume(steps, Done("a", "b", "c"), skipped));
        // a step put off that is done in the meantime is not listed as put off
        Assert.Empty(SetupPlan.SkippedOpen(steps, Done("a", "b", "c"), skipped));
    }

    [Fact]
    public void A_step_that_may_not_be_skipped_is_refused_and_a_skip_is_kept_once()
    {
        SetupStep[] steps = [Step("a"), Step("b", maySkip: false)];
        Assert.Null(SetupPlan.Skip(steps, SetupState.None, "b"));
        Assert.Null(SetupPlan.Skip(steps, SetupState.None, "nope"));
        var once = SetupPlan.Skip(steps, SetupState.None, "a")!;
        Assert.Equal(["a"], once.Skipped);
        Assert.True(once.Started);
        Assert.Equal(["a"], SetupPlan.Skip(steps, once, "a")!.Skipped);
    }

    [Fact]
    public void Unknown_keys_and_unskippable_steps_in_the_stored_state_are_ignored_and_a_broken_state_is_not_started()
    {
        SetupStep[] steps = [Step("a"), Step("b", maySkip: false)];
        var state = SetupPlan.Parse("""{"started":true,"dismissed":true,"skipped":["a","gone","b",7,"a"]}""", steps);
        Assert.True(state.Started);
        Assert.True(state.Dismissed);
        Assert.Equal(["a"], state.Skipped);
        foreach (var broken in new[] { null, "not json", "[1]", "" })
            Assert.False(SetupPlan.Parse(broken, steps).Started);
        Assert.Equal(SetupPlan.ToJson(state), SetupPlan.ToJson(SetupPlan.Parse(SetupPlan.ToJson(state), steps)));
    }

    [Fact]
    public void A_wrong_declaration_is_named_at_the_start()
    {
        SetupPlan.Check([Step("one"), Step("two-2", link: "/people/new")]);
        Assert.Contains("at least one", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([])).Message);
        Assert.Contains("used twice", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Step("one"), Step("one")])).Message);
        foreach (var key in new[] { "", "Upper", "with space", "under_score", "-dash" })
            Assert.Contains("lower-case", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Step(key)])).Message);
        foreach (var text in new[] { new Localized(""), new Localized("Fine", " ") })
            Assert.Contains("Text", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Step("one") with { Text = text }])).Message);
        Assert.Contains("HasForm", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Step("one") with { HasForm = true, Done = null }])).Message);     // nothing could ever mark it done
        foreach (var link in new[] { "people", "//example.com/x", "https://example.com/", "/a\\b" })
            Assert.Contains("Link", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Step("one", link: link)])).Message);
    }

    [Fact]
    public async Task An_app_with_a_duplicate_key_does_not_start()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await using var kit = await StartAppKit.StartAsync(db, options: o => o with { Setup = [Step("same"), Step("same")] }); });
        Assert.Contains("used twice", e.Message);
    }

    /// <summary>A visit as a browser makes it when a person opens the page: it says so (a document), unlike a tool or a prefetch.</summary>
    internal static async Task<(HttpResponseMessage Response, string Html)> OpenAsync(StartAppKit kit, string url, TestPerson who, params (string Name, string Value)[] headers)
    {
        var req = kit.Get(url, who.Token);
        req.Headers.Add("Sec-Fetch-Dest", "document");
        req.Headers.Add("Sec-Fetch-Mode", "navigate");
        req.Headers.Add("Accept-Language", "en");
        foreach (var (name, value) in headers) req.Headers.Add(name, value);
        var response = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        return (response, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private sealed class Flags { public volatile bool AlphaDone; }

    private static async Task<(StartAppKit Kit, Flags Flags, TestPerson Admin, TestPerson Member)> StartAsync(TestDb db)
    {
        var flags = new Flags();
        var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup =
            [
                new("alpha", new Localized("Alpha job", "Alpha-Aufgabe"), new Localized("Do the alpha job."), "/settings", false, _ => ValueTask.FromResult(flags.AlphaDone)),
                new("beta", new Localized("Beta job", "Beta-Aufgabe"), null, "/people", true, _ => ValueTask.FromResult(false)),
            ],
        });
        return (kit, flags, await kit.AddPersonAsync("root", "admin"), await kit.AddPersonAsync("mia", "member"));
    }

    [Fact]
    public async Task Only_an_administrator_has_the_setup_page_and_the_banner_and_a_post_needs_the_form_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, admin, member) = await StartAsync(db);
        await using var _ = kit;

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync("/setup/steps", member)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendFormAsync("/setup/steps", member, ("do", "dismiss"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/setup/steps", null)).Response.StatusCode);
        // a post without the token is refused, from an administrator too, and changes nothing
        var noToken = await kit.Client.SendAsync(kit.Post("/setup/steps", admin, null, [new("do", "skip"), new("key", "beta")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, noToken.StatusCode);

        // the administrator is sent to the setup once, from the home; the member never
        var home = await OpenAsync(kit, "/", admin);
        Assert.Equal(HttpStatusCode.SeeOther, home.Response.StatusCode);
        Assert.Equal("/setup/steps", StartAppKit.Location(home.Response));
        var again = await OpenAsync(kit, "/", admin);
        Assert.Equal(HttpStatusCode.OK, again.Response.StatusCode);
        Assert.Contains("Setup: Step 3 of 5", StartAppKit.Plain(again.Html));
        var memberHome = await kit.VisitAsync("/", member);
        Assert.Equal(HttpStatusCode.OK, memberHome.Response.StatusCode);
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain(memberHome.Html));
        // never on the setup page itself
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", admin)).Html));
    }

    [Fact]
    public async Task Done_is_asked_again_a_step_that_must_be_done_cannot_be_skipped_and_a_skip_shows_on_the_end_page_and_the_banner_goes_after_hiding()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, admin, _) = await StartAsync(db);
        await using var _ = kit;

        var first = await kit.VisitAsync("/setup/steps?overview=1", admin);
        var text = StartAppKit.Plain(first.Html);
        Assert.Contains("Alpha job", text);
        Assert.Contains("Step 3 of 5", text);
        Assert.DoesNotContain("value=\"skip\"", first.Html);                        // the first step must be done
        Assert.Contains("href=\"/settings?setup=alpha\"", first.Html);

        // a skip of a step that may not be skipped is refused
        Assert.NotEqual(HttpStatusCode.SeeOther, (await kit.SendFormAsync("/setup/steps", admin, ("do", "skip"), ("key", "alpha"))).Response.StatusCode);
        // "Done, next" while the check says no: back to the step
        var notYet = await kit.SendFormAsync("/setup/steps", admin, ("do", "done"), ("key", "alpha"));
        Assert.Equal("/setup/steps?step=alpha", StartAppKit.Location(notYet.Response));
        flags.AlphaDone = true;
        var banner = await kit.VisitAsync("/", admin);
        Assert.Contains("Setup: Step 4 of 5", StartAppKit.Plain(banner.Html));
        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", admin, ("do", "done"), ("key", "alpha"))).Response));

        var second = await kit.VisitAsync("/setup/steps?overview=1", admin);
        Assert.Contains("Beta job", StartAppKit.Plain(second.Html));
        Assert.Contains("value=\"skip\"", second.Html);
        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", admin, ("do", "skip"), ("key", "beta"))).Response));

        var end = await kit.VisitAsync("/setup/steps?overview=1", admin);
        var endText = StartAppKit.Plain(end.Html);
        Assert.Contains("Beta job", endText);
        Assert.Contains("Alpha job", endText);                                                // done: in the list of the done steps
        Assert.Contains("href=\"/people?setup=beta\"", end.Html);                             // one button for the step put off, no second link
        Assert.DoesNotContain("href=\"/setup/steps?step=beta\"", end.Html);
        // finished (done or skipped): no banner; ?step= opens the step again
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        Assert.Contains("Beta job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?step=beta", admin)).Html));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/setup/steps?step=nope", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task The_end_page_lists_done_and_skipped_steps_with_one_button_each_and_a_full_bar()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup =
            [
                new("one", new Localized("Done job", "Erledigt-Aufgabe"), new Localized("It is finished."), "/settings", true, _ => ValueTask.FromResult(true)),
                new("two", new Localized("Skipped two"), new Localized("Text of two."), "/people", true, _ => ValueTask.FromResult(false)),
                new("three", new Localized("Skipped three"), null, "/items", true, _ => ValueTask.FromResult(false)),
            ],
        });
        var admin = await kit.AddPersonAsync("root", "admin");
        await kit.VisitAsync("/setup/steps?overview=1", admin);
        foreach (var key in new[] { "two", "three" }) await kit.SendFormAsync("/setup/steps", admin, ("do", "skip"), ("key", key));

        var end = await kit.VisitAsync("/setup/steps", admin);                      // no ?overview: the end page is the page itself
        Assert.Equal(HttpStatusCode.OK, end.Response.StatusCode);
        var text = StartAppKit.Plain(end.Html);
        Assert.Contains("Step 6 of 6", text);
        Assert.Contains("meter-w-100", end.Html);                                    // the bar is full
        Assert.Contains("is set up", text);
        Assert.Contains("Done job", text);
        Assert.Contains("It is finished.", text);
        Assert.Contains("All good", text);
        Assert.Contains("Skipped: Skipped two, Skipped three", text);
        Assert.Contains("Text of two.", text);
        Assert.Contains("Any time under Settings", text);                            // a step without a text
        Assert.Equal(2, Regex.Matches(end.Html, "Set up now").Count);                // one button per skipped step
        Assert.Contains("href=\"/people?setup=two\"", end.Html);
        Assert.Contains("href=\"/items?setup=three\"", end.Html);
        Assert.DoesNotContain("href=\"/setup/steps?step=", end.Html);
        Assert.DoesNotContain("Review", text);
        Assert.Contains("To the start page", text);
        Assert.DoesNotContain("meter-w-100", (await kit.VisitAsync("/setup/steps?step=two", admin)).Html);   // a step's own page is not at the end
    }

    [Fact]
    public async Task A_page_opened_with_setup_shows_the_step_header_in_a_desk_window_and_the_general_banner_never()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Desk = new DeskOptions { OwnPlaces = true }, Connect = StartAppHost.ConnectDemo,
            Setup =
            [
                new("alpha", new Localized("Alpha job"), null, "/settings", false, _ => ValueTask.FromResult(true)),
                new("beta", new Localized("Beta job"), null, "/people", true, _ => ValueTask.FromResult(false)),
            ],
        });
        var admin = await kit.AddPersonAsync("root", "admin");
        await kit.VisitAsync("/setup/steps?overview=1", admin);                      // begins the setup
        async Task<string> Window(string path)
        {
            var r = kit.Get(path, admin.Token);
            r.Headers.Add("Sec-Fetch-Dest", "iframe"); r.Headers.Add("Sec-Fetch-Mode", "navigate"); r.Headers.Add("Sec-Fetch-Site", "same-origin");
            return StartAppKit.Plain(await (await kit.Client.SendAsync(r, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        Assert.Contains("Schritt 4 von 5", await Window("/people?setup=beta"));
        Assert.DoesNotContain("Schritt ", await Window("/people"));
        Assert.DoesNotContain("Einrichtung: ", await Window("/people"));
        Assert.DoesNotContain("Schritt ", await Window("/people?setup=nope"));
    }

    [Fact]
    public async Task Hiding_the_banner_sets_dismissed_and_the_banner_stays_gone()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, admin, _) = await StartAsync(db);
        await using var _ = kit;
        await OpenAsync(kit, "/", admin);
        var shown = await kit.VisitAsync("/", admin);
        Assert.Contains("Setup: Step 3 of 5", StartAppKit.Plain(shown.Html));
        var hide = await kit.SendFormAsync("/setup/steps", admin, ("do", "dismiss"), ("back", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, hide.Response.StatusCode);
        Assert.Equal("/", StartAppKit.Location(hide.Response));
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        // an address that is no path of this server falls back to the home
        var away = await kit.SendFormAsync("/setup/steps", admin, ("do", "dismiss"), ("back", "https://example.com/"));
        Assert.Equal("/", StartAppKit.Location(away.Response));
    }

    [Fact]
    public void A_hidden_banner_comes_back_for_a_step_the_app_declared_later()
    {
        SetupStep[] before = [Step("a"), Step("b")];
        SetupStep[] after = [Step("a"), Step("b"), Step("c")];
        var hidden = SetupState.None.Hide(before);
        Assert.True(hidden.HiddenFor(before));
        Assert.False(hidden.HiddenFor(after));
        Assert.True(SetupPlan.Parse(SetupPlan.ToJson(hidden), after).HiddenFor(before));
        Assert.True(SetupPlan.Parse("""{"started":true,"dismissed":true}""", after).HiddenFor(after));       // written without the keys: hidden for all
    }

    [Fact]
    public async Task A_hanging_and_a_throwing_check_do_not_stop_the_page_or_the_banner()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup =
            [
                new("hang", new Localized("Hang"), null, "/x", true, _ => new ValueTask<bool>(new TaskCompletionSource<bool>().Task)),
                new("boom", new Localized("Boom"), null, "/x", true, _ => throw new InvalidOperationException("made up")),
                new("fine", new Localized("Fine"), null, "/x", true, _ => ValueTask.FromResult(true)),
            ],
        });
        var admin = await kit.AddPersonAsync("root", "admin");
        await OpenAsync(kit, "/", admin);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var home = await kit.VisitAsync("/", admin);
        Assert.Equal(HttpStatusCode.OK, home.Response.StatusCode);
        Assert.Contains("Setup: Step 3 of 6", StartAppKit.Plain(home.Html));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(8), "the checks run together and none holds the page longer than its limit");
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/setup/steps?overview=1", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task A_prefetch_a_tool_and_a_frame_do_not_start_the_setup_and_a_failing_write_still_shows_the_home()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, admin, _) = await StartAsync(db);
        await using var _ = kit;
        Task<long> Rows() => db.ScalarAsync<long>("select count(*) from instance_settings where key = 'base.setup'");

        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/", admin)).Response.StatusCode);                                   // says nothing: no visit
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(kit, "/", admin, ("Sec-Purpose", "prefetch;prerender"))).Response.StatusCode);
        var frame = kit.Get("/", admin.Token);
        frame.Headers.Add("Sec-Fetch-Dest", "iframe"); frame.Headers.Add("Sec-Fetch-Mode", "navigate"); frame.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(frame, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(0, await Rows());

        // the write fails: the home page is shown, nothing is marked, the next visit tries again
        await db.ExecAsync("create function no_setup_write() returns trigger language plpgsql as $$ begin if new.key = 'base.setup' then raise exception 'made up'; end if; return new; end $$");
        await db.ExecAsync("create trigger no_setup_write before insert or update on instance_settings for each row execute function no_setup_write()");
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(kit, "/", admin)).Response.StatusCode);
        Assert.Equal(0, await Rows());
        await db.ExecAsync("drop trigger no_setup_write on instance_settings");
        Assert.Equal(HttpStatusCode.SeeOther, (await OpenAsync(kit, "/", admin)).Response.StatusCode);
        Assert.Equal(1, await Rows());
    }

    [Fact]
    public async Task A_dialog_fetch_and_a_probe_carry_no_banner()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, admin, _) = await StartAsync(db);
        await using var _ = kit;
        await OpenAsync(kit, "/", admin);
        Assert.Contains("Setup: Step 3 of 5", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        var dialog = kit.Get("/", admin.Token);
        dialog.Headers.Add("X-Base-Dialog", "1");
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain(await (await kit.Client.SendAsync(dialog, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
        var probe = kit.Get("/", admin.Token);
        probe.Headers.Add("X-Base-Probe", "1");
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain(await (await kit.Client.SendAsync(probe, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task Two_administrators_pressing_at_once_do_not_lose_each_others_skip()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup = [new("one", new Localized("One"), null, "/x", true, _ => ValueTask.FromResult(false)), new("two", new Localized("Two"), null, "/x", true, _ => ValueTask.FromResult(false)), new("three", new Localized("Three"), null, "/x", true, _ => ValueTask.FromResult(false))],
        });
        var a = await kit.AddPersonAsync("root", "admin");
        var b = await kit.AddPersonAsync("ann", "admin");
        await Task.WhenAll(kit.SendFormAsync("/setup/steps", a, ("do", "skip"), ("key", "one")), kit.SendFormAsync("/setup/steps", b, ("do", "skip"), ("key", "two")), kit.SendFormAsync("/setup/steps", a, ("do", "skip"), ("key", "three")));
        var json = await db.ScalarAsync<string>("select value::text from instance_settings where key = 'base.setup'");
        foreach (var key in new[] { "one", "two", "three" }) Assert.Contains($"\"{key}\"", json);
    }

    [Fact]
    public async Task A_step_declared_after_the_banner_was_hidden_brings_it_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        TestPerson admin;
        var (kit, _, first, _) = await StartAsync(db);
        admin = first;
        await using (kit)
        {
            await OpenAsync(kit, "/", admin);
            await kit.SendFormAsync("/setup/steps", admin, ("do", "dismiss"), ("back", "/"));
            Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        }
        await using var again = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup =
            [
                new("alpha", new Localized("Alpha job"), null, "/settings", false, _ => ValueTask.FromResult(false)),
                new("beta", new Localized("Beta job"), null, "/people", true, _ => ValueTask.FromResult(false)),
                new("gamma", new Localized("Gamma job"), null, "/people", true, _ => ValueTask.FromResult(false)),
            ],
        });
        Assert.Contains("Setup: Step 3 of 6", StartAppKit.Plain((await again.VisitAsync("/", admin)).Html));
    }
}
