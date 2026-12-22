using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Base.Web.Notifications;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// Notifications (2.0, slice 11, decision 399, SHELL-05): a table of the person's own (<c>019_notifications.sql</c>), the logic an app's code calls (<see cref="Notifier"/>), the services that read and change them, the bell on every page, the page that works
/// without script, the part for the centre of the desk and the toast that arrives over the live channel. The seam for the phone's push (<see cref="INotificationSink"/>) and for a hub that reads them (<see cref="ConnectScope.NotifyKey"/>) is only an interface.
/// </summary>
public class NotificationTests
{
    private static readonly AppEntry[] Apps = [new("todo", "Todo", "/icon.svg", "/")];

    private sealed class Spy : INotificationSink
    {
        public List<(Guid Person, long Id, string Title)> Seen { get; } = [];
        public ValueTask SentAsync(NotificationSent sent, CancellationToken ct) { Seen.Add((sent.Person, sent.Row.Id, sent.Row.Title)); return ValueTask.CompletedTask; }
    }

    private static Task<StartAppKit> StartAsync(TestDb db, Spy? spy = null, bool desk = false) => StartAppKit.StartAsync(db,
        options: o => desk ? o with { Desk = new DeskOptions { Apps = _ => Apps }, Connect = StartAppHost.ConnectDemo } : o,
        configure: b => { if (spy is not null) b.Services.AddSingleton<INotificationSink>(spy); });

    private static Notifier Of(StartAppKit kit) => kit.App.Services.GetRequiredService<Notifier>();

    private static async Task<string> Get(StartAppKit kit, TestPerson who, string path, bool part = false, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var req = kit.Get(path, who.Token);
        req.Headers.Add("Accept", "text/html");
        if (part) req.Headers.Add("X-Base-Part", "1");
        var response = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(expect, response.StatusCode);
        return await StartAppKit.Html(response);
    }

    private static async Task<HttpResponseMessage> Post(StartAppKit kit, TestPerson who, string path, params KeyValuePair<string, string>[] fields) =>
        await kit.Client.SendAsync(kit.Post(path, who, who.FormToken, fields), TestContext.Current.CancellationToken);

    private static async Task<IReadOnlyList<NotificationRow>> List(StartAppKit kit, TestPerson who, NotificationQuery? q = null)
    {
        // what the service gives, asked as the page asks: through the request's scope with the caller of the person
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        request.Enter();
        var caller = await request.ResolveCallerAsync(who.Token, TestContext.Current.CancellationToken);
        Assert.NotNull(caller);
        var result = await request.Run(scope.ServiceProvider.GetRequiredService<ReadNotifications>(), q ?? new NotificationQuery(), TestContext.Current.CancellationToken);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value.Items;
    }

    // ---- the data and the logic ----

    [Fact]
    public async Task An_app_sends_a_notification_to_a_person_and_only_that_person_reads_it_newest_first()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        var notifier = Of(kit);
        await notifier.SendAsync(ann.Id, new NotificationDraft("disk.full", "Disk nearly full", "94 % used", "/settings", "danger"), TestContext.Current.CancellationToken);
        await notifier.SendAsync(ann.Id, new NotificationDraft("backup.done", "Backup finished"), TestContext.Current.CancellationToken);
        await notifier.SendAsync(bob.Id, new NotificationDraft("x", "Only for Bob"), TestContext.Current.CancellationToken);

        var mine = await List(kit, ann);
        Assert.Equal(["Backup finished", "Disk nearly full"], mine.Select(n => n.Title));
        Assert.Equal("danger", mine[1].Level);
        Assert.Equal("/settings", mine[1].Link);
        Assert.All(mine, n => Assert.False(n.Read));
        Assert.Equal("startapp", mine[0].App);                                               // the id of the app that sent it: a hub groups by it
        Assert.Equal(["Only for Bob"], (await List(kit, bob)).Select(n => n.Title));
    }

    [Fact]
    public async Task A_draft_is_checked_a_title_is_needed_a_link_is_a_path_of_this_server_or_https_and_a_level_is_one_of_four()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var notifier = Of(kit);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("k", " "), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("k", "t", Link: "javascript:alert(1)"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("k", "t", Link: "http://evil.example/"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("k", "t", Level: "loud"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("Bad Kind", "t"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(ann.Id, new NotificationDraft("k", new string('x', NotificationRules.MaxTitle + 1)), ct));
        await notifier.SendAsync(ann.Id, new NotificationDraft("k", "Fine", Link: "https://example.com/x"), ct);
        Assert.Single(await List(kit, ann));
    }

    [Fact]
    public async Task A_person_keeps_the_newest_200_and_a_second_one_with_the_same_kind_and_key_replaces_the_first()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var notifier = Of(kit);
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; i < NotificationRules.Keep + 5; i++) await notifier.SendAsync(ann.Id, new NotificationDraft("n", "No " + i), ct);
        var all = await db.ScalarAsync<long>("select count(*) from notifications where user_id = $1", ann.Id);
        Assert.Equal(NotificationRules.Keep, all);
        Assert.Equal("No " + (NotificationRules.Keep + 4), (await List(kit, ann))[0].Title);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and title = 'No 0'", ann.Id));

        await notifier.SendAsync(ann.Id, new NotificationDraft("disk", "Disk 90 %", Key: "sda"), ct);
        await notifier.SendAsync(ann.Id, new NotificationDraft("disk", "Disk 94 %", Key: "sda"), ct);
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and kind = 'disk' and key = 'sda'", ann.Id));
        Assert.Equal("Disk 94 %", (await List(kit, ann))[0].Title);
    }

    [Fact]
    public async Task Reading_marking_and_dismissing_touch_only_the_persons_own_rows()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        var notifier = Of(kit);
        var a1 = await notifier.SendAsync(ann.Id, new NotificationDraft("a", "A one"), ct);
        var a2 = await notifier.SendAsync(ann.Id, new NotificationDraft("a", "A two"), ct);
        var b1 = await notifier.SendAsync(bob.Id, new NotificationDraft("b", "B one"), ct);

        // Bob cannot mark or dismiss Ann's: the same answer as for an id that does not exist
        Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, bob, "/notifications", new("do", "read"), new("id", a1.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, bob, "/notifications", new("do", "dismiss"), new("id", a1.ToString()))).StatusCode);
        Assert.Equal(2, (await List(kit, ann)).Count);

        var seen = await Post(kit, ann, "/notifications", new("do", "read"), new("id", a1.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, seen.StatusCode);
        Assert.Equal("/notifications", seen.Headers.Location!.OriginalString);
        var rows = await List(kit, ann);
        Assert.True(rows.Single(r => r.Id == a1).Read);
        Assert.False(rows.Single(r => r.Id == a2).Read);

        await Post(kit, ann, "/notifications", new KeyValuePair<string, string>("do", "all"));
        Assert.All(await List(kit, ann), n => Assert.True(n.Read));
        Assert.False((await List(kit, bob)).Single().Read);                              // Bob's stay as they were

        await Post(kit, ann, "/notifications", new("do", "dismiss"), new("id", a2.ToString()));
        Assert.Equal([a1], (await List(kit, ann)).Select(n => n.Id));
        await Post(kit, ann, "/notifications", new KeyValuePair<string, string>("do", "clear"));
        Assert.Empty(await List(kit, ann));
        Assert.Single(await List(kit, bob));
        Assert.True(b1 > 0);

        // a post needs the person's token like every form (SEC-04)
        var noToken = await kit.Client.SendAsync(kit.Post("/notifications", bob, null, [new("do", "clear")]), ct);
        Assert.Equal(HttpStatusCode.Forbidden, noToken.StatusCode);
        Assert.Single(await List(kit, bob));
    }

    // ---- the bell and the page ----

    [Fact]
    public async Task Every_page_of_a_signed_in_person_has_the_profile_with_the_number_of_unread_and_it_leads_to_the_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;

        var none = await Get(kit, ann, "/");
        Assert.Matches(@"<a class=""nav-item person-row"" href=""/notifications""", none);     // owner, 21 Dec: the profile is the one link, no bell button
        Assert.Contains("No new notifications", none);                                   // its line is always there
        Assert.DoesNotContain("bell-count", none);                                       // nothing unread: no number

        await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "One"), ct);
        var second = await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "Two"), ct);
        var two = await Get(kit, ann, "/");
        Assert.Matches(@"class=""[^""]*bell-count[^""]*""[^>]*>2<", two);
        Assert.Contains("2 new notifications", two);
        await Post(kit, ann, "/notifications", new("do", "read"), new("id", second.ToString()));
        Assert.Matches(@"class=""[^""]*bell-count[^""]*""[^>]*>1<", await Get(kit, ann, "/"));
        // a number above 99 is "99+"
        for (var i = 0; i < 100; i++) await Of(kit).SendAsync(ann.Id, new NotificationDraft("n", "x" + i), ct);
        Assert.Matches(@"bell-count[^>]*>99\+<", await Get(kit, ann, "/"));
    }

    [Fact]
    public async Task The_page_lists_them_grouped_by_app_works_without_script_and_writes_a_title_as_text()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        var one = await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "Title <b>bold</b>", "Body & more", "/settings", "warn"), ct);
        var html = await Get(kit, ann, "/notifications");
        Assert.Contains("Title &lt;b&gt;bold&lt;/b&gt;", html);                          // text, never markup (SEC-05)
        Assert.Contains("Body &amp; more", html);
        Assert.DoesNotContain("<b>bold</b>", html);
        Assert.Contains("data-np=\"tray\"", html);                                       // one tray; the cards are the notifications by day (decision 868)
        Assert.Matches(@"<a class=""np-card note unread"" href=""/settings"" data-id=""" + one + @"""", html);
        Assert.Contains("<span class=\"badge accent\">", html);                           // the tag with its icon, never a dot
        Assert.DoesNotContain("notice-group", html);
        // "Mark all read" is the page's key (the dock or the top bar), a form with the token; the page works without script
        Assert.Matches(@"<form[^>]*method=""post""[^>]*action=""/notifications""[^>]*id=""read-all""|<form[^>]*id=""read-all""[^>]*action=""/notifications""", html);
        Assert.Matches(@"name=""do""[^>]*value=""all""", html);
        Assert.Contains("name=\"_token\"", html);
        Assert.DoesNotContain("<script", Regex.Replace(html, @"<script[^>]*src=""/a/[0-9a-f]{16}/[^""]+""[^>]*></script>", ""));
        // the tray part is the caller's own only
        Assert.Contains("Title &lt;b&gt;bold&lt;/b&gt;", await Get(kit, ann, "/notifications/tray", part: true));
        Assert.DoesNotContain("Title", await Get(kit, await kit.AddPersonAsync("Test Cy", "member", "en"), "/notifications/tray", part: true));
        // empty: says so
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        Assert.Contains("No notifications", await Get(kit, bob, "/notifications"));
    }

    [Fact]
    public async Task The_panel_part_is_the_list_alone_and_the_toast_part_is_one_own_notification_and_nothing_of_anyone_else()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        var a = await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "For Ann", Link: "/settings"), ct);
        var panel = await Get(kit, ann, "/notifications/panel", part: true);
        Assert.DoesNotContain("<html", panel);
        Assert.Contains("For Ann", panel);
        var toast = await Get(kit, ann, "/notifications/toast?id=" + a, part: true);
        Assert.DoesNotContain("<html", toast);
        Assert.Matches(@"class=""[^""]*toast", toast);
        Assert.Contains("For Ann", toast);
        Assert.Contains("href=\"/settings\"", toast);
        await Get(kit, bob, "/notifications/toast?id=" + a, part: true, expect: HttpStatusCode.NotFound);
        Assert.DoesNotContain("For Ann", await Get(kit, bob, "/notifications/panel", part: true));
        // a person who opens the address gets a page
        Assert.Contains("<html", await Get(kit, ann, "/notifications/panel"));
    }

    // ---- live: the toast, the sinks ----

    [Fact]
    public async Task A_notification_tells_the_live_channel_of_its_person_and_every_sink_after_it_is_stored()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var spy = new Spy();
        await using var kit = await StartAsync(db, spy);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var bob = await kit.AddPersonAsync("Test Bob", "member", "en");
        var hub = kit.App.Services.GetRequiredService<LiveHub>();
        Assert.Contains(("GET", "/api/live/notifications"), kit.App.Services.GetRequiredService<LiveStreams>().Mapped);
        using var ours = hub.Subscribe(Notifier.Topic(ann.Id));
        using var theirs = hub.Subscribe(Notifier.Topic(bob.Id));
        var id = await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "Hello"), TestContext.Current.CancellationToken);
        Assert.True(ours.Reader.TryRead(out var e));
        Assert.Equal("notify", e.Name);
        Assert.Matches($@"^\{{""id"":{id},""unread"":1\}}$", e.Data);                   // the id for the toast, the count for the bell: no text of the notification travels
        Assert.False(theirs.Reader.TryRead(out _));
        Assert.Equal([(ann.Id, id, "Hello")], spy.Seen);
    }

    [Fact]
    public async Task A_sink_that_fails_never_fails_the_send_and_the_live_stream_is_guarded_like_a_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton<INotificationSink, Failing>());
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var id = await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "Still stored"), TestContext.Current.CancellationToken);
        Assert.Equal([id], (await List(kit, ann)).Select(n => n.Id));
        var anonymous = await kit.Client.SendAsync(kit.Get("/api/live/notifications"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private sealed class Failing : INotificationSink
    {
        public ValueTask SentAsync(NotificationSent sent, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    // ---- the desk and the phone ----

    [Fact]
    public async Task The_desk_shows_the_number_on_its_bell_and_has_the_centre_for_the_desk_and_the_sheet_for_the_phone_outside_the_desk_element()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, desk: true);
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var ct = TestContext.Current.CancellationToken;
        await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "One"), ct);
        await Of(kit).SendAsync(ann.Id, new NotificationDraft("a", "Two"), ct);
        var html = await Get(kit, ann, "/base/catalog/desk");
        Assert.Matches(@"class=""d-cnt""[^>]*>2<", html);
        var centre = html[html.IndexOf("id=\"d-notices\"", StringComparison.Ordinal)..];
        Assert.Contains("<b-notify", centre);
        Assert.Matches(@"data-src=""/notifications/panel""", centre);
        Assert.Matches(@"href=""/notifications""", centre);                              // without script: the way to the page
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/Notify\.js""", html);
        // outside <b-desk>: the desk element is not displayed on a phone, and the sheet is the same panel
        Assert.True(html.IndexOf("id=\"d-notices\"", StringComparison.Ordinal) > html.IndexOf("</b-desk>", StringComparison.Ordinal));
        // the phone's launcher has the bell too
        Assert.Matches(@"<button[^>]*class=""[^""]*l-bell[^""]*""[^>]*popovertarget=""d-notices""|<button[^>]*popovertarget=""d-notices""[^>]*class=""[^""]*l-bell", html);
    }

    [Fact]
    public void The_script_is_one_element_that_makes_no_markup_follows_the_one_stream_and_the_texts_are_in_both_languages()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "Notify", "Notify.js");
        Assert.Contains("customElements.define('b-notify'", script);
        foreach (var part in new[] { "subscribe(", "'notify'", "X-Base-Part", "AbortController", "fragment(" }) Assert.Contains(part, script);
        Assert.DoesNotContain("innerHTML", script);
        Assert.DoesNotContain("import(", script);
        foreach (var (file, key) in new[] { "en.txt", "de.txt" }.SelectMany(f => new[] { "notif.title", "notif.bell", "notif.open", "notif.none", "notif.none_text", "notif.read_all", "notif.clear", "notif.mark_read", "notif.dismiss", "notif.toast_open", "notif.unread" }.Select(k => (f, k))))
        {
            var text = Repo.Read("src", "Base.Ui", "Texts", file) + Repo.Read("src", "Base.Web", "Texts", file);
            Assert.Matches("(?m)^" + Regex.Escape(key) + " = .+$", text);
        }
    }

    [Fact]
    public void A_hub_will_read_them_with_a_connect_key_of_the_scope_notify_the_seam_is_a_name_and_a_text_only()
    {
        Assert.Equal("notify", ConnectScope.NotifyKey);
        Assert.Equal("connect.scope.notify", ConnectScope.Notify.TextKey);
        foreach (var file in new[] { "en.txt", "de.txt" })
            Assert.Matches("(?m)^connect\\.scope\\.notify = .+$", Repo.Read("src", "Base.Web", "Texts", file) + Repo.Read("src", "Base.Ui", "Texts", file));
    }
}
