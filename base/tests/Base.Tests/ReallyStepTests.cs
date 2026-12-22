using System.Net;
using Base.Service;

namespace Base.Tests;

/// <summary>
/// AUTH-15 (decision 762, the owner of 15 Dec 2026): a critical step asks "Really?" in a dialog on the same page and runs the action at once on the press; it never asks for a sign-in again, never leads to another page and never goes round the hub.
/// The step here is the deletion of a person (<c>people.delete</c>), posted as a browser posts it, with a real database and no script.
/// </summary>
public class ReallyStepTests
{
    private static async Task<(StartAppKit Kit, RealPerson Admin)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddRealPersonAsync("root", "admin"));
    }

    [Fact]
    public async Task A_critical_step_posted_without_the_confirm_field_shows_Really_on_the_same_page_and_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var url = $"/people/{mia.Id}/delete";

        var asked = await kit.SendFormAsync(url, admin.Who);
        Assert.Equal(HttpStatusCode.OK, asked.Response.StatusCode);                                    // the same page, no redirect
        Assert.Null(asked.Response.Headers.Location);
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Contains("name=\"_confirms\" value=\"people.delete\"", asked.Html);                      // the dialog's form carries the purpose
        Assert.Contains($"action=\"{url}\"", asked.Html);                                             // and posts to the same address
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'stepup.confirmed'"));
    }

    [Fact]
    public async Task With_the_confirm_field_a_critical_step_runs_at_once_and_answers_like_any_form()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var anna = await kit.AddPersonAsync("anna", "member");

        // the field in the first post: no question, the answer is the page's own (303 to the list)
        var direct = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, (StepUpRule.ButtonField, "people.delete"));
        Assert.Equal(HttpStatusCode.SeeOther, direct.Response.StatusCode);
        Assert.Equal("/people", StartAppKit.Location(direct.Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", mia.Id));

        // the button of "Really?": the same form is posted again and the step runs, with the same answer
        var asked = await kit.SendFormAsync($"/people/{anna.Id}/delete", admin.Who);
        var pressed = await kit.PressReallyAsync(admin.Who, asked.Html);
        Assert.Equal(HttpStatusCode.SeeOther, pressed.Response.StatusCode);
        Assert.Equal("/people", StartAppKit.Location(pressed.Response));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from users where id = $1", anna.Id));
        Assert.Equal(2, await db.ScalarAsync<long>("select count(*) from account_audit where event = 'stepup.confirmed'"));
    }

    [Fact]
    public async Task Nothing_redirects_to_a_confirm_page_or_the_hub_and_no_such_page_exists()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        // even a session that signed in long ago is asked nothing but "Really?"
        await db.ExecAsync("update sessions set confirmed_at = null where user_id = $1", admin.Id);
        var asked = await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who);
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.DoesNotContain("/confirm", asked.Html);
        Assert.DoesNotContain("/api/auth/hub", asked.Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/confirm", admin.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync("/confirm?purpose=people.delete&next=%2Fpeople", admin.Who)).Response.StatusCode);
    }

    [Fact]
    public async Task The_press_serves_one_post_and_the_next_post_without_the_field_asks_Really_again()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, admin) = await StartAsync(db);
        await using var _ = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var anna = await kit.AddPersonAsync("anna", "member");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.SendFormAsync($"/people/{mia.Id}/delete", admin.Who, (StepUpRule.ButtonField, "people.delete"))).Response.StatusCode);
        var again = await kit.SendFormAsync($"/people/{anna.Id}/delete", admin.Who);
        Assert.True(StartAppKit.IsReally(again.Response, again.Html));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from users where id = $1", anna.Id));
    }
}
