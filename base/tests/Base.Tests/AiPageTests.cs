using System.Net;
using Base.Data;
using Base.Web;
using Base.Web.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The AI through the hub in the 1.0 host (step 6b, AI-01), page level, against the small gateway of the tests (<see cref="TestAiHub"/>): the person's own switch and limit on the card, the question page of the skeleton (the answer on the page after the post, every
/// fixed code as its words, nothing kept), the order of a call (off, counted BEFORE it is made, sent, mapped) and a log that holds nothing of the question, the answer or the key. <see cref="HubAiTests"/> prove the client itself and stay as they were; these prove that
/// the pages and the service use it right.
/// </summary>
public class AiPageTests
{
    private const string Question = "QUESTION-OF-THE-PERSON <i>x</i>";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestPerson Member;
        public TestAiHub? Hub;

        public static async Task<World> CreateAsync(bool connect = true, bool enable = true)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db);
            var w = new World { Db = db, Kit = kit, Member = await kit.AddPersonAsync("mia", "member", "en") };
            await kit.SeedItemsAsync(w.Member.Id, 3);                                           // g % 3 = 0 is done: two open ones, titles "Item <1> & more" and "Item <2> & more"
            if (connect)
            {
                w.Hub = await TestAiHub.StartAsync();
                await kit.App.Services.GetRequiredService<HubKeyStore>().SaveAsync(w.Hub.Url, null, TestAiHub.Key);
            }
            if (enable) await w.SwitchAsync(true, 20);
            return w;
        }

        /// <summary>The person's own card: the switch and the limit, as the form posts them.</summary>
        public Task<(HttpResponseMessage Response, string Html)> SwitchAsync(bool on, int limit) =>
            on ? Kit.SendFormAsync(AiCard.Address, Member, ("ai_enabled", "1"), ("ai_limit", limit.ToString())) : Kit.SendFormAsync(AiCard.Address, Member, ("ai_limit", limit.ToString()));

        public Task<(HttpResponseMessage Response, string Html)> AskAsync(string question = Question) => Kit.SendFormAsync("/ask", Member, ("question", question));

        public Task<long> CountedAsync() => Db.ScalarAsync<long>("select coalesce(sum(calls), 0)::bigint from ai_calls");

        public string Logs => Kit.Logs.All;

        public async ValueTask DisposeAsync()
        {
            if (Hub is not null) await Hub.DisposeAsync();
            await Kit.DisposeAsync();
            await Db.DisposeAsync();
        }
    }

    // ---- off ----

    [Fact]
    public async Task Without_a_hub_the_question_page_says_the_ai_is_off_in_words_and_nothing_is_counted_or_logged()
    {
        await using var w = await World.CreateAsync(connect: false, enable: true);
        var (page, html) = await w.Kit.VisitAsync("/ask", w.Member);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("calls=1, trips=2, statements=4", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(page), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        Assert.Contains("The AI is not available: no centre is connected.", StartAppKit.Plain(html));
        Assert.Contains("<textarea", html);

        var (answered, answer) = await w.AskAsync();
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);                                   // the words stand on the page, not in an error page
        Assert.Contains("The AI is off. Switch it on in the settings; everything else works without it.", StartAppKit.Plain(answer));
        Assert.Contains("QUESTION-OF-THE-PERSON", answer);                                      // the person's own words stay in the field
        Assert.Equal(0L, await w.CountedAsync());
        Assert.Contains("AI items-ask: ai_off", w.Logs);

        // a hub, but the person has not switched it on: off as well, and the hub hears nothing
        await using var other = await World.CreateAsync(connect: true, enable: false);
        Assert.Contains("Switch on the AI in the settings to ask it.", StartAppKit.Plain((await other.Kit.VisitAsync("/ask", other.Member)).Html));
        Assert.Contains("The AI is off.", StartAppKit.Plain((await other.AskAsync()).Html));
        Assert.Empty(other.Hub!.Chats);
        Assert.Equal(0L, await other.CountedAsync());
    }

    // ---- an answer ----

    [Fact]
    public async Task The_answer_stands_on_the_page_after_the_post_the_context_is_the_open_entries_and_nothing_of_it_is_kept_or_logged()
    {
        await using var w = await World.CreateAsync();
        w.Hub!.Text = "An answer <b>of</b> the AI, ANSWER-MARK.";
        var (response, html) = await w.AskAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);                                   // no redirect: an answer is not kept, so it cannot be fetched again
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("An answer &lt;b&gt;of&lt;/b&gt; the AI, ANSWER-MARK.", html);          // text, never markup (SEC-05)
        Assert.DoesNotContain("<b>of</b>", html);
        Assert.Contains("QUESTION-OF-THE-PERSON &lt;i&gt;x&lt;/i&gt;", html);                   // the question stays in the field, encoded
        Assert.Contains("class=\"pre\"", html);
        // the page reads one service of its own plus the context and the call (and the id of the person, on by default): the counts of a post that asks
        Assert.Equal("calls=3, trips=12, statements=14, wtrips=0, wstatements=0", StartAppKit.Numbers(response));

        // what the hub heard: the key of the app as Bearer, no cookie and no token of the person, the prompt of the app with the titles of the OPEN entries and the question
        var call = Assert.Single(w.Hub.Chats);
        Assert.Equal("Bearer " + TestAiHub.Key, call.Headers["Authorization"]);
        Assert.False(call.Headers.ContainsKey("Cookie"));
        var messages = call.Json.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()).ToArray();
        Assert.Contains("- Item <1> & more", messages[1]);
        Assert.Contains("- Item <2> & more", messages[1]);
        Assert.DoesNotContain("Item <3>", messages[1]);                                         // that one is done
        Assert.Contains("Question: " + Question, messages[1]);
        Assert.Equal(400, call.Json.GetProperty("maxTokens").GetInt32());
        Assert.Equal(1L, await w.CountedAsync());

        // nothing of it is kept: a new visit shows no answer, the database holds only the count, and the log only the purpose and the code
        Assert.DoesNotContain("ANSWER-MARK", (await w.Kit.VisitAsync("/ask", w.Member)).Html);
        Assert.False(await w.Db.ScalarAsync<bool>("select exists (select 1 from sk_items where title ilike '%ANSWER-MARK%' or note ilike '%ANSWER-MARK%')"));
        Assert.Contains("AI items-ask: ok", w.Logs);
        foreach (var secret in new[] { "QUESTION-OF-THE-PERSON", "ANSWER-MARK", TestAiHub.Key, "Item <1>" })
            Assert.DoesNotContain(secret, w.Logs);
        // an empty question or one that is too long stands at its field and asks nothing
        var empty = await w.AskAsync("   ");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.Response.StatusCode);
        Assert.Contains("Please fill this in.", StartAppKit.Plain(empty.Html));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.AskAsync(new string('a', 501))).Response.StatusCode);
        Assert.Single(w.Hub.Chats);
    }

    [Fact]
    public async Task A_call_is_counted_before_it_is_made_and_every_fixed_code_is_its_words()
    {
        await using var w = await World.CreateAsync();
        await w.SwitchAsync(true, 4);
        var seenInside = -1L;
        string Words(string html) => StartAppKit.Plain(html);

        // the count is in the table while the hub is still working on the call
        w.Hub!.Answer = async ctx => { seenInside = await w.CountedAsync(); return TestAiHub.Error(401, "invalid_key"); };
        var unavailable = await w.AskAsync();
        Assert.Equal(1L, seenInside);
        Assert.Equal(HttpStatusCode.OK, unavailable.Response.StatusCode);
        Assert.Contains("The AI is not available now. Please try again later.", Words(unavailable.Html));
        Assert.DoesNotContain(TestAiHub.HubMessage, unavailable.Html);                          // what the hub writes never reaches the person

        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(429, "budget_exceeded", resetsAt: "2026-12-01T06:30:00Z", scope: "day"));
        var usedUp = await w.AskAsync();
        Assert.Contains("The AI is used up for now. It works again when the budget of the centre resets.", Words(usedUp.Html));
        Assert.Contains("It comes back at 1 Dec 2026, 06:30.", Words(usedUp.Html));          // with its reset time
        Assert.DoesNotContain(TestAiHub.HubMessage, usedUp.Html);

        w.Hub.Answer = _ => Task.FromResult(TestAiHub.Error(400, "bad_request"));
        Assert.Contains("The AI did not give a usable answer. Nothing was changed.", Words((await w.AskAsync()).Html));

        // a hub that is away
        w.Hub.Answer = null;
        await w.Hub.StopAsync();
        Assert.Contains("The AI is not available now.", Words((await w.AskAsync()).Html));
        Assert.Equal(4L, await w.CountedAsync());                                               // every try counted, a failed one too

        // the limit of the person is reached: nothing goes to the hub any more
        var before = w.Hub.Chats.Count;
        var limited = await w.AskAsync();
        Assert.Contains("The limit of AI calls for today is reached. It starts again tomorrow.", Words(limited.Html));
        Assert.Equal(before, w.Hub.Chats.Count);
        Assert.Equal(4L, await w.CountedAsync());
        // the log has the purpose and the code, never the hub's words
        Assert.Contains("AI items-ask: ai_unavailable", w.Logs);
        Assert.Contains("AI items-ask: ai_used_up (hub: budget_exceeded)", w.Logs);
        Assert.Contains("AI items-ask: ai_limit", w.Logs);
        Assert.DoesNotContain(TestAiHub.HubMessage, w.Logs);
        Assert.DoesNotContain("QUESTION-OF-THE-PERSON", w.Logs);
    }

    [Fact]
    public async Task The_question_page_needs_a_session_and_the_permission_of_the_list_and_the_service_a_session()
    {
        await using var w = await World.CreateAsync();
        var guest = await w.Kit.AddPersonAsync("gus", "guest");                                 // a role the app's table does not know has no permission
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.VisitAsync("/ask", null)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync("/ask", guest)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.SendFormAsync("/ask", guest, ("question", "x"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(w.Kit.Post("/ask", w.Member, null, [new("question", "x")]), TestContext.Current.CancellationToken)).StatusCode);       // no form token
        Assert.Empty(w.Hub!.Chats);
    }

    // ---- the person's card ----

    [Fact]
    public async Task The_card_without_a_hub_says_not_available_and_with_one_shows_the_switch_the_limit_and_today()
    {
        await using var none = await World.CreateAsync(connect: false, enable: false);
        var (_, html) = await none.Kit.VisitAsync(AiCard.Address, none.Member);
        var text = StartAppKit.Plain(html);
        Assert.Contains("The AI is not available: no centre is connected. Everything else works without it.", text);
        Assert.DoesNotContain("name=\"ai_enabled\"", html);

        await using var w = await World.CreateAsync(enable: false);
        var (response, shown) = await w.Kit.VisitAsync(AiCard.Address, w.Member);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("calls=1, trips=2, statements=4", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        var plain = StartAppKit.Plain(shown);
        foreach (var part in new[] { "Use the AI for me", "Off until you switch it on.", "Calls a day", "Today: 0 of 20 calls" }) Assert.Contains(part, plain);
        Assert.DoesNotMatch("name=\"ai_enabled\"[^>]*checked", shown);
        Assert.Contains("value=\"20\"", shown);

        // on, with a limit of 5: stored through the rules of the settings, back to the page that showed the card, with a hint
        var saved = await w.Kit.SendFormAsync(AiCard.Address, w.Member, ("next", "/settings"), ("ai_enabled", "1"), ("ai_limit", "5"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Response.StatusCode);
        Assert.Equal("/settings", StartAppKit.Location(saved.Response));
        Assert.Equal("settings.saved", StartAppKit.SetCookie(saved.Response, "startapp_hint").Value);
        Assert.Equal("true", await w.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'ai.enabled'", w.Member.Id));
        Assert.Equal("5", await w.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'ai.daily_calls'", w.Member.Id));
        var again = (await w.Kit.VisitAsync(AiCard.Address, w.Member)).Html;
        Assert.Matches("name=\"ai_enabled\"[^>]*checked", again);
        Assert.Contains("Today: 0 of 5 calls", StartAppKit.Plain(again));
        // the switch off posts nothing: off; a way on that leaves this server is dropped
        var off = await w.Kit.SendFormAsync(AiCard.Address, w.Member, ("next", "https://evil.example/"), ("ai_limit", "5"));
        Assert.Equal(AiCard.Address, StartAppKit.Location(off.Response));
        Assert.Equal("false", await w.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'ai.enabled'", w.Member.Id));

        // a limit outside 1 to 100 stands at its field in words and changes nothing
        foreach (var bad in new[] { "0", "101", "ten", "-3", "1.5" })
        {
            var r = await w.Kit.SendFormAsync(AiCard.Address, w.Member, ("ai_enabled", "1"), ("ai_limit", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.Response.StatusCode);
            Assert.Contains("Out of the allowed range.", StartAppKit.Plain(r.Html));
        }
        Assert.Equal("5", await w.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'ai.daily_calls'", w.Member.Id));
        // the card is every signed-in person's, whatever the role, and only about themselves
        var viewer = await w.Kit.AddPersonAsync("vic", "viewer", "en");
        Assert.Equal(HttpStatusCode.OK, (await w.Kit.VisitAsync(AiCard.Address, viewer)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.VisitAsync(AiCard.Address, null)).Response.StatusCode);
    }

    [Fact]
    public async Task The_AI_area_of_the_skeleton_carries_the_card_and_the_menu_the_question()      // since decision 859 the card is a tab of the AI area, not a block of /settings
    {
        await using var w = await World.CreateAsync();
        var (response, html) = await w.Kit.VisitAsync(AiCard.Address, w.Member);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("action=\"/settings/ai\"", html);
        Assert.Contains("name=\"next\" value=\"" + AiCard.Address + "\"", html);
        Assert.Equal("calls=1, trips=2, statements=4", System.Text.RegularExpressions.Regex.Match(StartAppKit.Counts(response), "calls=\\d+, trips=\\d+, statements=\\d+").Value);
        Assert.Contains("href=\"/ask\"", html);
    }
}
