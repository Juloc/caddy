using System.Collections.Concurrent;
using System.Net;
using Base.Core;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// The guided setup per person (decision 797): the pure plan (who sees which steps, Applies, confirm-only steps) and the pages on the start app: a person sees only their own steps and banner, an administrator both kinds, two people's states are separate,
/// <c>?setup=key</c> brings the way back to a page and <see cref="SetupFrame.AfterStep"/> leads on, and a confirm-only step needs the form token. Throwaway values only.
/// </summary>
public class GuidedSetupPersonTests
{
    private static SetupStep App(string key) => new(key, new Localized("App " + key), null, "/x", true, _ => ValueTask.FromResult(false));

    private static SetupStep Person(string key, string? permission = null, bool confirmOnly = false) =>
        new(key, new Localized("Person " + key), null, "/x", true, confirmOnly ? null : _ => ValueTask.FromResult(false)) { Scope = SetupScope.Person, Permission = permission };

    private static IReadOnlySet<string> Keys(params string[] keys) => new HashSet<string>(keys);

    [Fact]
    public void An_administrator_sees_the_app_steps_first_and_then_their_own_and_a_person_only_the_steps_of_their_permission()
    {
        SetupStep[] steps = [Person("p1"), App("a1"), Person("p2", "items.write"), App("a2")];
        Assert.Equal(["a1", "a2", "p1", "p2"], SetupPlan.ForViewer(steps, true, _ => true).Select(s => s.Key));
        Assert.Equal(["p1"], SetupPlan.ForViewer(steps, false, p => p == "session").Select(s => s.Key));                    // no base.settings: no App step; p2 needs items.write
        Assert.Equal(["p1", "p2"], SetupPlan.ForViewer(steps, false, p => p is "session" or "items.write").Select(s => s.Key));
        Assert.Empty(SetupPlan.ForViewer(steps, false, _ => false));
    }

    [Fact]
    public void A_step_that_does_not_apply_is_left_out_and_not_counted()
    {
        SetupStep[] steps = [App("a1"), Person("p1"), Person("p2")];
        var shown = SetupPlan.ForViewer(steps, true, _ => true, Keys("p1"));
        Assert.Equal(["a1", "p2"], shown.Select(s => s.Key));
        Assert.Equal(1, SetupPlan.DoneCount(shown, Keys("a1", "p1")));          // a done step that does not apply is not counted
        Assert.True(SetupPlan.Finished(shown, Keys("a1", "p2"), SetupState.None));
        Assert.Equal("p2", SetupPlan.Next(shown, Keys("a1"), SetupState.None)!.Key);
    }

    [Fact]
    public void A_step_without_a_check_is_done_by_the_press_and_only_such_a_step_can_be_confirmed()
    {
        SetupStep[] steps = [Person("ok", confirmOnly: true), Person("check")];
        Assert.False(SetupPlan.IsDone(steps[0], true, SetupState.None));            // the live answer means nothing for it
        var confirmed = SetupPlan.Confirm(steps, SetupState.None, "ok")!;
        Assert.True(confirmed.Started);
        Assert.True(SetupPlan.IsDone(steps[0], false, confirmed));
        Assert.Equal(["ok"], SetupPlan.Confirm(steps, confirmed, "ok")!.ConfirmedKeys);      // kept once
        Assert.Null(SetupPlan.Confirm(steps, SetupState.None, "check"));
        Assert.Null(SetupPlan.Confirm(steps, SetupState.None, "nope"));
        // the stored state keeps the confirmed keys of confirm-only steps and drops the others
        var back = SetupPlan.Parse("""{"started":true,"confirmed":["ok","check","gone"]}""", steps);
        Assert.Equal(["ok"], back.ConfirmedKeys);
        Assert.Equal(SetupPlan.ToJson(confirmed), SetupPlan.ToJson(SetupPlan.Parse(SetupPlan.ToJson(confirmed), steps)));
        Assert.Equal("p1", SetupPlan.Next([Person("p1", confirmOnly: true)], Keys(), SetupState.None)!.Key);
    }

    [Fact]
    public void A_wrong_person_declaration_is_named_and_a_step_without_a_check_is_fine()
    {
        SetupPlan.Check([Person("ok", confirmOnly: true), App("a")]);
        Assert.Contains("Permission", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([App("a") with { Permission = "items.read" }])).Message);
        Assert.Contains("Permission", Assert.Throws<InvalidOperationException>(() => SetupPlan.Check([Person("p", " ")])).Message);
    }

    private sealed class Flags
    {
        public volatile bool PickApplies = true;
        public readonly ConcurrentDictionary<Guid, bool> PickDone = new();
        public readonly ConcurrentBag<Guid?> Asked = [];
    }

    private static async Task<(StartAppKit Kit, Flags Flags, TestPerson Admin, TestPerson Mia, TestPerson Ann, TestPerson Viewer)> StartAsync(TestDb db)
    {
        var flags = new Flags();
        var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup =
            [
                new("plan", new Localized("Plan job"), null, "/settings", false, call => { flags.Asked.Add(call.PersonId); return ValueTask.FromResult(false); }),
                new("intro", new Localized("Intro job", "Einführung"), new Localized("Look around."), "/overview", false) { Scope = SetupScope.Person, Permission = "items.read" },
                new("pick", new Localized("Pick job"), null, "/settings", true, call => { flags.Asked.Add(call.PersonId); return ValueTask.FromResult(flags.PickDone.ContainsKey(call.PersonId!.Value)); })
                { Scope = SetupScope.Person, Permission = "items.write", Applies = _ => ValueTask.FromResult(flags.PickApplies) },
            ],
        });
        return (kit, flags, await kit.AddPersonAsync("root", "admin"), await kit.AddPersonAsync("mia", "member"), await kit.AddPersonAsync("ann", "member"), await kit.AddPersonAsync("vic", "viewer"));
    }

    [Fact]
    public async Task A_person_sees_only_their_own_steps_and_banner_and_an_administrator_both_kinds()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, admin, mia, _, viewer) = await StartAsync(db);
        await using var _ = kit;

        // the member is led to the setup once from the home and sees two steps, no App step
        var home = await GuidedSetupTests.OpenAsync(kit, "/", mia);
        Assert.Equal("/setup/steps", StartAppKit.Location(home.Response));
        var page = StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", mia)).Html);
        Assert.Contains("Step 1 of 2", page);
        Assert.Contains("Intro job", page);
        Assert.DoesNotContain("Plan job", page);
        Assert.Contains("Setup: Step 1 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/setup/steps?step=plan", mia)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendFormAsync("/setup/steps", mia, ("do", "skip"), ("key", "plan"))).Response.StatusCode);       // not their step

        // a viewer holds items.read only: one step
        Assert.Contains("Step 1 of 1", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", viewer)).Html));

        // the administrator sees App steps first, then their own: 3 steps, and a badge says which is which
        var adminPage = (await kit.VisitAsync("/setup/steps?overview=1", admin)).Html;
        var adminText = StartAppKit.Plain(adminPage);
        Assert.Contains("Step 3 of 6", adminText);
        Assert.Contains("Plan job", adminText);
        Assert.Contains("For the whole installation", adminText);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/setup/steps?step=pick", admin)).Response.StatusCode);
        Assert.Contains("Setup: Step 3 of 6", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        Assert.Contains(null, flags.Asked);                                    // the App check ran as the system, without a person
        Assert.Contains(mia.Id, flags.Asked);                                  // the Person check ran for the person
    }

    [Fact]
    public async Task A_step_that_does_not_apply_shows_up_when_it_starts_to_apply()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, _, mia, _, _) = await StartAsync(db);
        await using var _ = kit;
        flags.PickApplies = false;
        Assert.Contains("Step 1 of 1", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", mia)).Html));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/setup/steps?step=pick", mia)).Response.StatusCode);
        flags.PickApplies = true;
        Assert.Contains("Step 1 of 2", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", mia)).Html));
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/setup/steps?step=pick", mia)).Response.StatusCode);
    }

    [Fact]
    public async Task Two_people_have_their_own_state_and_a_confirm_only_step_needs_the_form_token()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, admin, mia, ann, _) = await StartAsync(db);
        await using var _ = kit;
        Task<long> Rows() => db.ScalarAsync<long>("select count(*) from user_settings where key = 'base.setup'");

        // a post without the token is refused and confirms nothing
        var noToken = await kit.Client.SendAsync(kit.Post("/setup/steps", mia, null, [new("do", "done"), new("key", "intro")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, noToken.StatusCode);
        Assert.Equal(0, await Rows());

        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "intro"))).Response));
        // mia moves to the next step; ann and the administrator still have the first
        Assert.Contains("Pick job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", mia)).Html));
        Assert.Contains("Intro job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", ann)).Html));
        Assert.Contains("Setup: Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));
        Assert.Contains("Setup: Step 1 of 2", StartAppKit.Plain((await kit.VisitAsync("/", ann)).Html));
        // a skip is the person's own too
        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", ann, ("do", "skip"), ("key", "pick"))).Response));
        Assert.Contains("Intro job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", ann)).Html));
        Assert.Contains("Pick job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?step=pick", mia)).Html));
        var miaJson = await db.ScalarAsync<string>($"select value::text from user_settings where key = 'base.setup' and user_id = '{mia.Id}'");
        var annJson = await db.ScalarAsync<string>($"select value::text from user_settings where key = 'base.setup' and user_id = '{ann.Id}'");
        Assert.Contains("\"intro\"", miaJson);
        Assert.DoesNotContain("\"pick\"", miaJson);
        Assert.Contains("\"pick\"", annJson);
        Assert.DoesNotContain("\"intro\"", annJson);
        // a step with a check is not confirmed by a press: it is asked again
        Assert.Equal("/setup/steps?step=pick", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "pick"))).Response));
        flags.PickDone[mia.Id] = true;
        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "pick"))).Response));
        Assert.Contains("All set", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", mia)).Html));
        // the administrator's own list is separate again; nothing of the App state is in the people's settings
        Assert.Contains("Plan job", StartAppKit.Plain((await kit.VisitAsync("/setup/steps?overview=1", admin)).Html));
        Assert.DoesNotContain("\"plan\"", miaJson);
    }

    [Fact]
    public async Task A_page_opened_from_a_step_carries_the_way_back_and_the_press_that_finishes_it_and_after_step_leads_on()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, _, mia, _, _) = await StartAsync(db);
        await using var _ = kit;

        // the step's Open link carries the key
        Assert.Contains("href=\"/overview?setup=intro\"", (await kit.VisitAsync("/setup/steps?overview=1", mia)).Html);
        // the page shows the banner even before the setup was begun and without it being visible elsewhere
        var opened = await kit.VisitAsync("/overview?setup=intro", mia);
        var text = StartAppKit.Plain(opened.Html);
        Assert.Contains("Step 1 of 2", text);
        Assert.Contains("Intro job", text);
        Assert.DoesNotContain("Back to setup", text);          // no grey notice and no second counter (decision 803)
        Assert.DoesNotContain("Setup · Step", text);
        Assert.DoesNotContain(" of 2 done", text);
        Assert.Contains("name=\"key\" value=\"intro\"", opened.Html);
        Assert.Contains("Done, next", text);
        // a key the person does not have, or a wrong one, gives the page without the banner
        Assert.DoesNotContain("step-head", (await kit.VisitAsync("/overview?setup=plan", mia)).Html);
        Assert.DoesNotContain("step-head", (await kit.VisitAsync("/overview?setup=NOPE", mia)).Html);
        // the press of the banner confirms and the next step follows
        Assert.Equal("/setup/steps", StartAppKit.Location((await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "intro"))).Response));
        Assert.Contains("Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/overview?setup=pick", mia)).Html));

        // AfterStep leads straight to the page of the next open step (decision 803): the same step again while it is not done, the next one when it is
        Assert.Equal("/setup/steps?after=pick", SetupFrame.AfterStep("pick"));
        Assert.Equal("/settings?setup=pick", StartAppKit.Location((await kit.VisitAsync(SetupFrame.AfterStep("pick"), mia)).Response));
        flags.PickDone[mia.Id] = true;
        var after = await kit.VisitAsync(SetupFrame.AfterStep("pick"), mia);
        Assert.Equal(HttpStatusCode.OK, after.Response.StatusCode);
        Assert.Contains("All set", StartAppKit.Plain(after.Html));
    }

    [Fact]
    public async Task The_frame_leads_straight_to_the_page_of_the_open_step_and_a_step_page_numbers_like_the_door_without_a_second_counter()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, admin, mia, _, _) = await StartAsync(db);
        await using var _ = kit;

        // the frame without ?step: a 303 to the step's page, no card
        var go = await kit.VisitAsync("/setup/steps", mia);
        Assert.Equal(HttpStatusCode.SeeOther, go.Response.StatusCode);
        Assert.Equal("/overview?setup=intro", StartAppKit.Location(go.Response));
        Assert.Equal("/settings?setup=plan", StartAppKit.Location((await kit.VisitAsync("/setup/steps", admin)).Response));
        // the list stays at ?overview=1 and the card at ?step=
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/setup/steps?overview=1", mia)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/setup/steps?step=intro", mia)).Response.StatusCode);

        // the page of a step: "Step n of m" in the door numbering (an administrator's steps follow the two door steps), the step's title, the bar, no second counter
        var page = await kit.VisitAsync("/settings?setup=plan", admin);
        var text = StartAppKit.Plain(page.Html);
        Assert.Contains("Step 3 of 6", text);
        Assert.Contains("Plan job", text);
        Assert.Contains("class=\"step-head\"", page.Html);
        Assert.Contains("class=\"meter\"", page.Html);
        Assert.DoesNotContain("Setup · Step", text);
        Assert.DoesNotContain("Setup: Step", text);
        Assert.DoesNotContain(" of 6 done", text);
        // the person's own steps start at 1
        Assert.Contains("Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/settings?setup=pick", mia)).Html));

        // the banner of a page without ?setup counts the same way: the number of the open step
        Assert.Contains("Setup: Step 3 of 6", StartAppKit.Plain((await kit.VisitAsync("/", admin)).Html));
        await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "intro"));
        Assert.Contains("Setup: Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));
        Assert.Equal("/settings?setup=pick", StartAppKit.Location((await kit.VisitAsync("/setup/steps", mia)).Response));
        flags.PickDone[mia.Id] = true;
        Assert.Contains("All set", StartAppKit.Plain((await kit.VisitAsync("/setup/steps", mia)).Html));           // the end page is not redirected
    }

    [Fact]
    public void The_open_link_gets_setup_before_a_fragment_and_as_an_extra_parameter_after_a_query()
    {
        string Open(string link) => SetupFrame.OpenLink(App("k") with { Link = link });
        Assert.Equal("/a?setup=k", Open("/a"));
        Assert.Equal("/a?x=1&setup=k", Open("/a?x=1"));
        Assert.Equal("/a?setup=k#top", Open("/a#top"));
        Assert.Equal("/a?x=1&setup=k#top", Open("/a?x=1#top"));
    }

    [Fact]
    public async Task Pressing_done_on_a_step_that_is_not_done_says_so_in_words_and_a_person_with_no_applying_step_gets_403()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _, mia, _, _) = await StartAsync(db);
        await using var _ = kit;
        var pressed = await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "pick"));
        Assert.Equal("/setup/steps?step=pick", StartAppKit.Location(pressed.Response));
        var hint = StartAppKit.SetCookie(pressed.Response, "startapp_hint").Value;
        var back = await kit.Client.SendAsync(kit.Get("/setup/steps?step=pick", mia.Token, extraCookie: "startapp_hint=" + hint), TestContext.Current.CancellationToken);
        var text = StartAppKit.Plain(await back.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(text.Contains("This step is not done yet.") || text.Contains("Dieser Schritt ist noch nicht erledigt."), text[..Math.Min(300, text.Length)]);
        Assert.DoesNotContain("guided.not_done", text);

        // steps exist but none applies: as for a person with no step
        await using var db2 = await TestDb.CreateAsync(migrate: false);
        await using var none = await StartAppKit.StartAsync(db2, options: o => o with
        {
            Setup = [new("only", new Localized("Only job"), null, "/x", true, null) { Scope = SetupScope.Person, Applies = _ => ValueTask.FromResult(false) }],
        });
        var who = await none.AddPersonAsync("mia", "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await none.VisitAsync("/setup/steps?overview=1", who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.SendFormAsync("/setup/steps", who, ("do", "skip"), ("key", "only"))).Response.StatusCode);
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await none.VisitAsync("/", who)).Html));
    }

    [Fact]
    public async Task A_step_with_its_own_form_has_one_button_its_page_and_its_card_carry_no_done_press()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, options: o => o with
        {
            Setup = [
                new("form", new Localized("Fill the form"), null, "/overview", true, _ => ValueTask.FromResult(false)) { Scope = SetupScope.Person, HasForm = true },
                new("look", new Localized("Look around"), null, "/overview", true, null) { Scope = SetupScope.Person },
            ],
        });
        var mia = await kit.AddPersonAsync("mia", "member");
        // the card of a form step: only "Open"; the page opened from it: only the way back, its own form is the "weiter"
        var card = await kit.VisitAsync("/setup/steps?step=form", mia);
        Assert.DoesNotContain("value=\"done\"", card.Html);
        var page = StartAppKit.Plain((await kit.VisitAsync("/overview?setup=form", mia)).Html);
        Assert.Contains("Step 1 of 2", page);
        Assert.DoesNotContain("Done, next", page);
        Assert.DoesNotContain("value=\"skip\"", (await kit.VisitAsync("/overview?setup=form", mia)).Html);                                       // its own form has "Später": no second skip row (decision 803)
        // a step without a form keeps the press on both
        Assert.Contains("value=\"done\"", (await kit.VisitAsync("/setup/steps?step=look", mia)).Html);
        var look = await kit.VisitAsync("/overview?setup=look", mia);
        Assert.Contains("Done, next", StartAppKit.Plain(look.Html));
        Assert.Contains("value=\"skip\"", look.Html);
    }

    [Fact]
    public async Task The_banner_reuses_the_view_for_30_seconds_but_a_press_shows_the_new_state_at_once()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, flags, _, mia, _, _) = await StartAsync(db);
        await using var _ = kit;
        await GuidedSetupTests.OpenAsync(kit, "/", mia);
        Assert.Contains("Setup: Step 1 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));
        await kit.SendFormAsync("/setup/steps", mia, ("do", "done"), ("key", "intro"));
        Assert.Contains("Setup: Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));      // our own write ended the cache
        flags.PickApplies = false;                                                                           // a change outside the frame is seen when the 30 seconds are over
        Assert.Contains("Setup: Step 2 of 2", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));
        kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.DoesNotContain("Setup: ", StartAppKit.Plain((await kit.VisitAsync("/", mia)).Html));          // finished: intro done, pick does not apply
    }
}
