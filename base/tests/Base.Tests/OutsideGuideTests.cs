using System.Net;
using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// The guided client setup of an outside provider: the strict reader of Google's client file, the service that stores it (an administrator only, a fresh proof as for the hand-entered client), the guide page, the upload,
/// the ready step of the guided setup and the warning when the file's return addresses lack this app's callback. Throwaway values only.
/// </summary>
public class OutsideGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Id = "guide-test-1234567890abcdef.apps.googleusercontent.com";
    private const string Secret = "GOCSPX-guide-test-only-0001";
    private const string Callback = "http://localhost/outside/google/callback";
    private const string Tasks = "https://www.googleapis.com/auth/tasks";

    private static string Good(string uris = $"[\"{Callback}\"]") => $$$"""{"web":{"client_id":"{{{Id}}}","project_id":"p","client_secret":"{{{Secret}}}","redirect_uris":{{{uris}}}}}""";

    private sealed class World : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required TestPerson Anna, Ben;

        public static async Task<World> CreateAsync(IReadOnlyList<SetupStep>? setup = null, string[]? scopes = null)
        {
            var db = await TestDb.CreateAsync(migrate: false);
            var kit = await StartAppKit.StartAsync(db, options: o => o with
            {
                Outside = new OutsideOptions([OutsideProviders.Google(scopes ?? [Tasks], "/settings/google", (_, _) => Task.FromResult<OutsideIdentity?>(null), "items.write")]),
                Setup = setup ?? o.Setup,
            });
            return new World { Db = db, Kit = kit, Anna = await kit.AddPersonAsync("anna", "admin"), Ben = await kit.AddPersonAsync("ben", "member") };
        }

        public T Svc<T>() where T : class => Kit.App.Services.GetRequiredService<T>();

        /// <summary>A service as a person's request calls it; <paramref name="press"/> false leaves out the press of the confirming button (AUTH-15).</summary>
        public async Task<Result<TOut>> RunAsync<TIn, TOut>(TestPerson who, Service<TIn, TOut> service, TIn input, bool press = true)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo(TestAccounts.Ip, "test agent"));
            await rs.ResolveCallerAsync(who.Token, Ct);
            if (press && service.Info.StepUp is { } purpose) rs.ConfirmByButton(purpose);
            return await rs.Run(service, input, Ct);
        }

        public Task<Result<None>> SaveFileAsync(TestPerson who, string content, string name = "client.json", bool press = true) =>
            RunAsync(who, Svc<SaveOutsideClientFile>(), new OutsideClientFileInput("google", name, content), press);

        public Task<OutsideClientRow?> StoredAsync() => Svc<OutsideStore>().GetClientAsync("google", Ct);

        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    [Theory]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["https://x.example.com/cb"]}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"}} trailing""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"} /* comment */}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":[1]}}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["http://evil.example.com/cb"]}}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["http://localhost:8080/outside/google/callback"]}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["ftp://x.example.com/cb"]}}""", false)]
    [InlineData("""{"installed":{"client_id":"a","client_secret":"b"}}""", false)]                                  // a desktop client is not a web client
    [InlineData("""{"web":{"client_id":"a b","client_secret":"b"}}""", false)]
    [InlineData("""{"web":{"client_id":"a"}}""", false)]
    [InlineData("""{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"web":{}}}}}}}}}}}""", false)]                // deeper than the file is
    public void The_reader_takes_only_what_it_needs(string json, bool ok) =>
        Assert.Equal(ok, OutsideClientFile.Parse(Encoding.UTF8.GetBytes(json)).Content is not null);

    [Fact]
    public void The_reader_refuses_a_file_over_the_cap_an_empty_one_and_a_name_that_is_not_json_and_keeps_only_three_fields()
    {
        Assert.Equal("outside.file_too_big", OutsideClientFile.Parse(new byte[OutsideClientFile.MaxBytes + 1]).Error);
        Assert.Equal("outside.file_missing", OutsideClientFile.Parse([]).Error);
        Assert.Equal("outside.file_json", OutsideClientFile.Parse("[1]"u8).Error);
        Assert.Equal("outside.file_fields", OutsideClientFile.Parse("""{"web":{}}"""u8).Error);
        Assert.Null(OutsideClientFile.RefuseName("client_secret_1.JSON"));
        Assert.Equal("outside.file_type", OutsideClientFile.RefuseName("client.txt"));
        Assert.Equal("outside.file_type", OutsideClientFile.RefuseName(null));
        var (content, _) = OutsideClientFile.Parse(Encoding.UTF8.GetBytes(Good()));
        Assert.Equal((Id, Secret), (content!.ClientId, content.ClientSecret));
        Assert.Equal([Callback], content.RedirectUris);
    }

    [Fact]
    public void The_callback_is_held_by_an_address_as_written_without_regard_to_case_or_a_last_slash_and_the_id_is_shortened()
    {
        Assert.True(OutsideClientFile.HoldsCallback(["https://other.example.com/x", "HTTPS://App.Example.com/outside/google/callback/"], "https://app.example.com/outside/google/callback"));
        Assert.False(OutsideClientFile.HoldsCallback(["https://app.example.com/outside/google/callback2", "http://app.example.com/other"], "https://app.example.com/outside/google/callback"));
        Assert.False(OutsideClientFile.HoldsCallback([], "https://app.example.com/outside/google/callback"));
        // Google matches the path exactly: another case of the path is another address; the default port may be written out
        Assert.False(OutsideClientFile.HoldsCallback(["https://app.example.com/Outside/Google/Callback"], "https://app.example.com/outside/google/callback"));
        Assert.True(OutsideClientFile.HoldsCallback(["https://app.example.com:443/outside/google/callback"], "https://app.example.com/outside/google/callback"));
        Assert.False(OutsideClientFile.HoldsCallback(["https://app.example.com:8443/outside/google/callback"], "https://app.example.com/outside/google/callback"));
        Assert.Equal("guid…cdef.apps.googleusercontent.com", OutsideClientFile.Shorten(Id));
        Assert.Equal("short", OutsideClientFile.Shorten("short"));
    }

    [Fact]
    public async Task Only_an_administrator_with_the_press_stores_the_file_and_nothing_of_it_comes_back()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(403, (await w.SaveFileAsync(w.Ben, Good())).Error!.Status);
        Assert.Null(await w.StoredAsync());
        // without the press of the confirming button the step is refused before anything is read or written (AUTH-15)
        Assert.Equal(StepUpRule.NeededCode, (await w.SaveFileAsync(w.Anna, Good(), press: false)).Error!.Code);
        Assert.Null(await w.StoredAsync());
        Assert.True((await w.SaveFileAsync(w.Anna, Good())).Ok);
        var stored = (await w.StoredAsync())!;
        Assert.Equal((Id, Secret), (stored.ClientId, stored.ClientSecret));
        Assert.DoesNotContain(Secret, await w.Db.ScalarAsync<string>("select secret_sealed from outside_clients"));      // at rest only sealed
        Assert.Equal([Callback], await w.Db.ScalarAsync<string[]>("select redirect_uris from outside_clients"));
        // a bad name, a file too big for the cap, a web client without a secret, an unknown provider: a code, nothing stored
        Assert.Equal("outside.file_type", (await w.SaveFileAsync(w.Anna, Good(), "client.txt")).Error!.Code);
        Assert.Equal("outside.file_too_big", (await w.SaveFileAsync(w.Anna, Good() + new string(' ', OutsideClientFile.MaxBytes))).Error!.Code);
        Assert.Equal("outside.file_fields", (await w.SaveFileAsync(w.Anna, """{"web":{"client_id":"x"}}""")).Error!.Code);
        Assert.Equal("outside.unknown_provider", (await w.RunAsync(w.Anna, w.Svc<SaveOutsideClientFile>(), new OutsideClientFileInput("other", "client.json", Good()))).Error!.Code);
        Assert.Equal(Id, (await w.StoredAsync())!.ClientId);
    }

    [Fact]
    public async Task A_client_entered_by_hand_has_no_known_return_addresses_and_the_file_sets_them()
    {
        await using var w = await World.CreateAsync();
        var store = w.Svc<OutsideStore>();
        await store.SetClientAsync("google", "hand-id", "hand-secret", Ct);
        Assert.Null(await w.Db.ScalarAsync<string[]>("select redirect_uris from outside_clients"));
        Assert.True((await w.SaveFileAsync(w.Anna, Good())).Ok);
        Assert.NotNull(await w.Db.ScalarAsync<string[]>("select redirect_uris from outside_clients"));
        await store.SetClientAsync("google", "hand-id", "hand-secret", Ct);                         // by hand again: unknown again
        Assert.Null(await w.Db.ScalarAsync<string[]>("select redirect_uris from outside_clients"));
        var view = (await w.RunAsync(w.Anna, w.Svc<ReadOutsideClients>(), new None())).Value.Providers.Single();
        Assert.Null(view.RedirectUris);
        Assert.Null(view.HoldsCallback("http://localhost"));
    }

    private const string Guide = "/settings/outside/google/setup";

    [Fact]
    public void The_apis_of_the_guide_come_from_the_scopes_and_an_unknown_scope_adds_nothing()
    {
        static OutsideProvider Google(string[] scopes, IEnumerable<string>? apis = null) => OutsideProviders.Google(scopes, "/x", (_, _) => Task.FromResult<OutsideIdentity?>(null), guideApis: apis);
        Assert.Equal(["tasks.googleapis.com"], Google([Tasks, "https://www.googleapis.com/auth/tasks.readonly"]).GuideApis);
        Assert.Equal(["calendar-json.googleapis.com", "tasks.googleapis.com"], Google(["https://www.googleapis.com/auth/calendar.events", "https://www.googleapis.com/auth/calendar", Tasks]).GuideApis);
        Assert.Empty(Google(["https://scope.example/a", "https://www.googleapis.com/auth/userinfo.email", "openid"]).GuideApis);
        Assert.Equal(["x.googleapis.com"], Google([Tasks], ["x.googleapis.com"]).GuideApis);                       // the app may name them itself
        Assert.True(Google([Tasks]).HasGuide);
        Assert.False((Google([Tasks]) with { Name = "other" }).HasGuide);
    }

    [Fact]
    public async Task The_guide_is_for_an_administrator_and_shows_the_links_of_the_apis_and_the_callback()
    {
        await using var w = await World.CreateAsync(scopes: [Tasks, "https://www.googleapis.com/auth/calendar"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.VisitAsync(Guide, w.Ben)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync("/settings/outside/other/setup", w.Anna)).Response.StatusCode);
        var (page, html) = await w.Kit.VisitAsync(Guide, w.Anna);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("https://console.cloud.google.com/projectcreate", html);
        Assert.Contains("https://console.cloud.google.com/apis/library/tasks.googleapis.com", html);
        Assert.Contains("https://console.cloud.google.com/apis/library/calendar-json.googleapis.com", html);
        Assert.Contains("https://console.cloud.google.com/auth/branding", html);
        Assert.Contains("https://console.cloud.google.com/auth/audience", html);
        Assert.Contains("https://console.cloud.google.com/auth/clients/create", html);
        Assert.Contains("http://localhost/outside/google/callback", html);
        Assert.Contains("action=\"/settings/outside/google/client?from=guide\"", html);                                  // the drop posts to the upload, with the press of its button as the confirmation
        Assert.Contains("name=\"_confirms\" value=\"outside.client\"", html);
        Assert.Contains("href=\"/settings/outside\"", html);                                                              // the fallback: by hand
        Assert.DoesNotContain("value=\"skip\"", html);                                                                    // no Skip outside the guided setup
        Assert.DoesNotContain("tasks.googleapis.com", (await w.Kit.VisitAsync(Guide, w.Anna)).Html.Replace("apis/library/tasks.googleapis.com", "").Replace("<code>tasks.googleapis.com</code>", ""));
    }

    [Fact]
    public async Task Opened_by_the_guided_setup_the_guide_brings_the_skip_and_keeps_the_key_in_the_drop()
    {
        await using var w = await World.CreateAsync();
        var (_, html) = await w.Kit.VisitAsync(Guide + "?setup=outside-google", w.Anna);
        Assert.Contains("value=\"skip\"", html);
        Assert.Contains("name=\"key\" value=\"outside-google\"", html);
        Assert.Contains("action=\"/setup/steps\"", html);
        Assert.Contains("action=\"/settings/outside/google/client?from=guide&amp;setup=outside-google\"", html);
        // a key that is no key is not taken
        var (_, odd) = await w.Kit.VisitAsync(Guide + "?setup=%22%3E%3Cb%3E", w.Anna);
        Assert.DoesNotContain("value=\"skip\"", odd);
        // an error code that is none of ours is never echoed
        var (_, shown) = await w.Kit.VisitAsync(Guide + "?outside_error=zzprobe9", w.Anna);
        Assert.DoesNotContain("zzprobe9", shown);
        Assert.DoesNotContain("notice danger", shown);
        Assert.Contains("notice danger", (await w.Kit.VisitAsync(Guide + "?outside_error=outside.file_fields", w.Anna)).Html);
    }

    [Fact]
    public async Task With_a_client_stored_the_guide_says_so_shows_the_short_id_and_warns_when_the_return_addresses_lack_the_callback()
    {
        await using var w = await World.CreateAsync();
        Assert.True((await w.SaveFileAsync(w.Anna, Good())).Ok);
        var (_, ok) = await w.Kit.VisitAsync(Guide, w.Anna);
        Assert.Contains("notice ok", ok);
        Assert.Contains("guid…cdef.apps.googleusercontent.com", ok);
        Assert.DoesNotContain(Id, ok);
        Assert.DoesNotContain(Secret, ok);
        Assert.DoesNotContain("notice warn", ok);                                                                       // the file holds the callback
        Assert.DoesNotContain("console.cloud.google.com", ok);
        // a file that names another address: the warning, with the address to enter
        Assert.True((await w.SaveFileAsync(w.Anna, Good("""["https://app.example.com/outside/google/callback"]"""))).Ok);
        var (_, warn) = await w.Kit.VisitAsync(Guide, w.Anna);
        Assert.Contains("notice warn", warn);
        Assert.Contains("http://localhost/outside/google/callback", warn);
        // and the two cards that fix it come back: the client at Google and the drop of the new file
        Assert.Contains("id=\"og-4\"", warn);
        Assert.Contains("id=\"og-5\"", warn);
        Assert.DoesNotContain("id=\"og-1\"", warn);
        Assert.DoesNotContain("id=\"og-4\"", ok);
        // opened by the guided setup, the way on is the frame's
        Assert.Contains("href=\"/setup/steps?after=outside-google\"", (await w.Kit.VisitAsync(Guide + "?setup=outside-google", w.Anna)).Html);
        // a client entered by hand has no known return addresses: no warning
        await w.Svc<OutsideStore>().SetClientAsync("google", "hand-id", "hand-secret", Ct);
        Assert.DoesNotContain("notice warn", (await w.Kit.VisitAsync(Guide, w.Anna)).Html);
    }

    private const string Upload = "/settings/outside/google/client";

    /// <summary>The drop of the guide as the browser sends it: the token first, the confirming field of the send button, then the file.</summary>
    private static HttpRequestMessage Drop(World w, TestPerson who, string query, byte[] bytes, string fileName = "client.json", bool press = true)
    {
        var content = new MultipartFormDataContent("----base-test-boundary");
        content.Add(new StringContent(who.FormToken), "_token");
        if (press) content.Add(new StringContent("outside.client"), StepUpRule.ButtonField);
        content.Add(new ByteArrayContent(bytes), "file", fileName);
        var req = new HttpRequestMessage(HttpMethod.Post, Upload + query) { Content = content };
        req.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
        req.Headers.Add("Origin", w.Kit.Origin);
        return req;
    }

    private static string Where(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    [Fact]
    public async Task The_upload_from_the_guide_stores_the_file_and_leads_on_in_the_guided_setup_and_a_bad_file_leads_back_with_the_code()
    {
        await using var w = await World.CreateAsync();
        var bad = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide&setup=outside-google", Encoding.UTF8.GetBytes("not json")), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, bad.StatusCode);
        Assert.Equal("/settings/outside/google/setup?outside_error=outside.file_json&setup=outside-google", Where(bad));
        Assert.Null(await w.StoredAsync());
        var named = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide", Encoding.UTF8.GetBytes(Good()), "client.txt"), Ct);
        Assert.Equal("/settings/outside/google/setup?outside_error=outside.file_type", Where(named));
        var notUtf8 = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide", [0xff, 0xfe, 0x7b]), Ct);
        Assert.Contains("outside.file_json", Where(notUtf8));
        var big = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide", Encoding.UTF8.GetBytes(Good() + new string(' ', OutsideClientFile.MaxBytes))), Ct);
        Assert.Contains("outside.file_too_big", Where(big));
        Assert.Null(await w.StoredAsync());

        var ok = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide&setup=outside-google", Encoding.UTF8.GetBytes(Good())), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/setup/steps?after=outside-google", Where(ok));
        Assert.Equal(Id, (await w.StoredAsync())!.ClientId);
        Assert.DoesNotContain(Secret, await ok.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(Secret, string.Join(';', ok.Headers.SelectMany(h => h.Value)));
        // without the setup key it comes back to the guide, which says so
        Assert.Equal("/settings/outside/google/setup", Where(await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide", Encoding.UTF8.GetBytes(Good())), Ct)));
    }

    [Fact]
    public async Task The_upload_is_for_an_administrator_needs_the_press_and_takes_only_a_known_provider()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(Drop(w, w.Ben, "?from=guide", Encoding.UTF8.GetBytes(Good())), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Kit.Client.SendAsync(w.Kit.Get(Upload, w.Anna.Token), Ct)).StatusCode);
        Assert.Null(await w.StoredAsync());
        // a drop whose send button did not confirm is not run
        var unpressed = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide", Encoding.UTF8.GetBytes(Good()), press: false), Ct);
        Assert.Null(await w.StoredAsync());
        Assert.True(StartAppKit.IsReally(unpressed, await unpressed.Content.ReadAsStringAsync(Ct)));                   // the page asks "Really?" instead
        var other = Drop(w, w.Anna, "?from=guide", Encoding.UTF8.GetBytes(Good()));
        other.RequestUri = new Uri("/settings/outside/other/client?from=guide", UriKind.Relative);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.Client.SendAsync(other, Ct)).StatusCode);
        Assert.Null(await w.StoredAsync());
    }

    [Fact]
    public async Task The_page_of_the_clients_links_to_the_guide_and_warns_when_the_return_addresses_lack_the_callback()
    {
        await using var w = await World.CreateAsync();
        var (_, plain) = await w.Kit.VisitAsync("/settings/outside", w.Anna);
        Assert.Contains("href=\"" + Guide + "\"", plain);
        Assert.DoesNotContain("notice warn", plain);
        Assert.True((await w.SaveFileAsync(w.Anna, Good())).Ok);
        Assert.DoesNotContain("notice warn", (await w.Kit.VisitAsync("/settings/outside", w.Anna)).Html);
        Assert.True((await w.SaveFileAsync(w.Anna, Good("""["https://app.example.com/outside/google/callback"]"""))).Ok);
        var (_, warn) = await w.Kit.VisitAsync("/settings/outside", w.Anna);
        Assert.Contains("notice warn", warn);
        Assert.Contains("href=\"" + Guide + "\"", warn);
    }

    /// <summary>The base builds a SetupCall for a check (its constructor is the base's own); a test builds the same one, as the system.</summary>
    private static async Task<bool> DoneAsync(World w, SetupStep step)
    {
        var call = (SetupCall)Activator.CreateInstance(typeof(SetupCall), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [w.Kit.App.Services, CancellationToken.None, null], null)!;
        await using (call) return await step.Done!(call);
    }

    [Fact]
    public async Task The_ready_step_is_declared_as_asked_and_is_done_only_with_a_client_stored()
    {
        var step = OutsideSetup.ClientStep("google");
        Assert.Equal("outside-google", step.Key);
        Assert.Equal("/settings/outside/google/setup", step.Link);
        Assert.True(step.MaySkip);
        Assert.True(step.HasForm);
        Assert.Equal(SetupScope.App, step.Scope);
        SetupPlan.Check([step]);                                                                                      // a declaration the start accepts
        var own = OutsideSetup.ClientStep("google", new Localized("Mine", "Meins"), new Localized("Text", "Text"));
        Assert.Equal(("Mine", "Text"), (own.Title.En, own.Text!.En));
        Assert.Throws<ArgumentException>(() => OutsideSetup.ClientStep("other"));

        await using var w = await World.CreateAsync([step]);
        Assert.False(await DoneAsync(w, step));
        await w.Svc<OutsideStore>().SetClientAsync("google", "hand-id", "hand-secret", Ct);                          // by hand counts
        Assert.True(await DoneAsync(w, step));
        await w.Svc<OutsideStore>().RemoveClientAsync("google", Ct);
        Assert.False(await DoneAsync(w, step));
        Assert.True((await w.SaveFileAsync(w.Anna, Good())).Ok);                                                      // by the file counts
        Assert.True(await DoneAsync(w, step));
    }

    [Fact]
    public async Task The_guided_setup_leads_to_the_guide_and_on_after_the_drop()
    {
        await using var w = await World.CreateAsync([OutsideSetup.ClientStep("google")]);
        var first = await w.Kit.VisitAsync("/setup/steps", w.Anna);
        Assert.Equal(HttpStatusCode.SeeOther, first.Response.StatusCode);
        Assert.Equal("/settings/outside/google/setup?setup=outside-google", StartAppKit.Location(first.Response));
        var ok = await w.Kit.Client.SendAsync(Drop(w, w.Anna, "?from=guide&setup=outside-google", Encoding.UTF8.GetBytes(Good())), Ct);
        Assert.Equal("/setup/steps?after=outside-google", Where(ok));
        var end = await w.Kit.VisitAsync("/setup/steps?after=outside-google", w.Anna);
        Assert.NotEqual(HttpStatusCode.SeeOther, end.Response.StatusCode);                                            // nothing is left: the end page, not the guide again
        Assert.DoesNotContain("/settings/outside/google/setup", end.Response.Headers.Location?.OriginalString ?? "");
    }
}
