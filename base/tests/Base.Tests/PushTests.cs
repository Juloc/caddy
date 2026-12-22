using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Web;
using Base.Web.Notifications;
using Base.Web.Push;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Base.Tests;

/// <summary>
/// The phone push (decision 403, SHELL-05, security critical): the subscriptions of the people (whose they are, how many, when they die), the sealed key of the app, the message that is encrypted for the device and signed for the service, the sink that
/// never holds up or fails the write that told the person, the three doors and the card on the account page. Against a fake push service in memory (a message handler that reads the message as the browser does): no network.
/// </summary>
public class PushTests
{
    private const string Site = "https://app.example.test";           // the address of the app: the setting site.address, the VAPID subject

    /// <summary>The "device": the keys a browser makes for a subscription.</summary>
    private sealed class Device
    {
        public byte[] Private, Public, Auth = RandomNumberGenerator.GetBytes(16);
        public string Endpoint = "https://push.example.test/v2/" + Guid.NewGuid().ToString("N");
        public Device()
        {
            using var k = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var p = k.ExportParameters(true);
            Private = p.D!;
            Public = [4, .. Pad(p.Q.X!), .. Pad(p.Q.Y!)];
        }
        private static byte[] Pad(byte[] b) => b.Length == 32 ? b : [.. new byte[32 - b.Length], .. b];
        public object Json(string? label = null) => new { endpoint = Endpoint, p256dh = WebPush.B64(Public), auth = WebPush.B64(Auth), label };
    }

    private sealed record Call(Uri Url, string Authorization, string Encoding, string Ttl, string Urgency, byte[] Body);

    /// <summary>The fake service: answers with the given codes in turn (then 201), notes every call, can hold an answer back or fail the connection.</summary>
    private sealed class FakePushService(params int[] codes) : HttpMessageHandler
    {
        private readonly List<Call> _calls = [];
        public IReadOnlyList<Call> Calls { get { lock (_calls) return [.. _calls]; } }
        public TaskCompletionSource? Hold { get; set; }
        public bool Fails { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int n;
            lock (_calls)
            {
                _calls.Add(new(request.RequestUri!, string.Join("", request.Headers.GetValues("Authorization")), string.Join(",", request.Content!.Headers.ContentEncoding), request.Headers.GetValues("TTL").Single(),
                    request.Headers.GetValues("Urgency").Single(), request.Content.ReadAsByteArrayAsync(ct).Result));
                n = _calls.Count;
            }
            if (Hold is not null) await Hold.Task.WaitAsync(ct);
            if (Fails) throw new HttpRequestException("the push service is not there");
            return new HttpResponseMessage((HttpStatusCode)(n <= codes.Length ? codes[n - 1] : 201));
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required TestDb Db;
        public required StartAppKit Kit;
        public required FakePushService Fake;
        public required TestPerson Ann, Bob;
        public PushStore Store => Kit.App.Services.GetRequiredService<PushStore>();
        public PushDispatcher Dispatcher => Kit.App.Services.GetRequiredService<PushDispatcher>();
        public Notifier Notifier => Kit.App.Services.GetRequiredService<Notifier>();

        /// <param name="address">The setting <c>site.address</c>; null: none (no push).</param>
        public static async Task<Rig> CreateAsync(string? address = Site, int[]? codes = null, string? webRoot = null)
        {
            var db = await TestDb.CreateAsync();
            if (address is not null) await db.ExecAsync("insert into instance_settings (key, value) values ('site.address', $1::text::jsonb)", JsonSerializer.Serialize(address));
            var fake = new FakePushService(codes ?? []);
            var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton(new PushHttp(new HttpClient(fake))), webRoot: webRoot);
            return new Rig { Db = db, Kit = kit, Fake = fake, Ann = await kit.AddPersonAsync("Test Ann", "member", "en"), Bob = await kit.AddPersonAsync("Test Bob", "member", "en") };
        }

        public async Task<(PushSubscribeResult Result, Guid Id)> SubscribeAsync(TestPerson who, Device d) =>
            await Store.SubscribeAsync(who.Id, d.Endpoint, d.Public, d.Auth, "Phone", TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<PushSubscription>> ListAsync(TestPerson who) => Store.SubscriptionsAsync(who.Id, TestContext.Current.CancellationToken);

        public Task NotifyAsync(TestPerson who, string title = "Disk nearly full", string body = "94 % used", string? link = "/settings", string level = "danger") =>
            Notifier.SendAsync(who.Id, new NotificationDraft("disk.full", title, body, link, level), TestContext.Current.CancellationToken);

        public Task IdleAsync() => Dispatcher.IdleAsync(TimeSpan.FromSeconds(10));

        public HttpRequestMessage Req(string url, object? body, string? token, bool scriptHeader = true, string? origin = "default")
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body ?? new { }), Encoding.UTF8, "application/json") };
            if (token is not null) req.Headers.Add("Cookie", StartAppKit.Cookie + "=" + token);
            if (origin is not null) req.Headers.Add("Origin", origin == "default" ? Kit.Origin : origin);
            if (scriptHeader) req.Headers.Add("X-Base", "1");
            return req;
        }

        public Task<HttpResponseMessage> Send(string url, object? body = null, TestPerson? who = null) => Kit.Client.SendAsync(Req(url, body, who?.Token), TestContext.Current.CancellationToken);

        public static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Db.DisposeAsync(); }
    }

    private static async Task<int> Count(TestDb db, string sql, params object[] args) => (int)await db.ScalarAsync<long>(sql, args);

    private const string Key = "/api/push/key", Subscribe = "/api/push/subscribe", Unsubscribe = "/api/push/unsubscribe";

    // ---- the subscriptions: whose they are ----

    [Fact]
    public async Task A_subscription_belongs_to_one_person_and_nobody_else_can_see_take_or_remove_it()
    {
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var d = new Device();
        var (made, id) = await r.SubscribeAsync(r.Ann, d);
        Assert.Equal(PushSubscribeResult.Created, made);

        Assert.Empty(await r.ListAsync(r.Bob));                                                              // another person does not see it
        Assert.Equal(PushSubscribeResult.Taken, (await r.SubscribeAsync(r.Bob, d)).Result);                  // and cannot take the endpoint
        Assert.Null(await r.Store.RemoveAsync(r.Bob.Id, id, ct));                                            // nor remove it by its id
        Assert.Null(await r.Store.RemoveEndpointAsync(r.Bob.Id, d.Endpoint, ct));                            // nor by its endpoint
        await r.Store.RemoveDeadAsync(r.Bob.Id, id, ct);                                                     // nor as a dead one
        await r.Store.MarkOkAsync(r.Bob.Id, id, DateTimeOffset.UtcNow, ct);                                  // nor touch it
        var kept = Assert.Single(await r.ListAsync(r.Ann));
        Assert.Equal(d.Endpoint, kept.Endpoint);
        Assert.Equal(0, await Count(r.Db, "select count(*) from push_subscriptions where user_id = $1 and last_ok is not null", r.Bob.Id));
        Assert.Equal(1, await Count(r.Db, "select count(*) from push_subscriptions where last_ok is null"));

        Assert.Equal("Phone", await r.Store.RemoveAsync(r.Ann.Id, id, ct));                                  // the owner can
        Assert.Empty(await r.ListAsync(r.Ann));
    }

    [Fact]
    public async Task At_most_ten_devices_per_person_and_the_same_endpoint_only_updates_its_keys()
    {
        await using var r = await Rig.CreateAsync();
        var first = new Device();
        var (_, id) = await r.SubscribeAsync(r.Ann, first);
        for (var i = 1; i < PushStore.MaxPerPerson; i++) Assert.Equal(PushSubscribeResult.Created, (await r.SubscribeAsync(r.Ann, new Device())).Result);
        Assert.Equal(PushSubscribeResult.TooMany, (await r.SubscribeAsync(r.Ann, new Device())).Result);
        Assert.Equal(PushStore.MaxPerPerson, (await r.ListAsync(r.Ann)).Count);
        Assert.Equal(PushSubscribeResult.Created, (await r.SubscribeAsync(r.Bob, new Device())).Result);           // the cap is per person

        // the same device again (the browser renewed its keys): updated in place, not a second row, also at the cap
        var renewed = new Device { Endpoint = first.Endpoint };
        var (result, again) = await r.SubscribeAsync(r.Ann, renewed);
        Assert.Equal((PushSubscribeResult.Updated, id), (result, again));
        Assert.Equal(renewed.Public, (await r.ListAsync(r.Ann)).Single(s => s.Id == id).P256dh);
    }

    [Fact]
    public async Task A_person_who_is_deleted_takes_the_devices_with_them()
    {
        await using var r = await Rig.CreateAsync();
        await r.SubscribeAsync(r.Ann, new Device());
        await r.SubscribeAsync(r.Bob, new Device());
        await r.Db.ExecAsync("delete from users where id = $1", r.Ann.Id);
        Assert.Equal(1, await Count(r.Db, "select count(*) from push_subscriptions"));
    }

    // ---- the key of the app ----

    [Fact]
    public async Task The_auth_secret_of_a_device_is_stored_sealed_and_an_old_plain_one_is_sealed_at_the_start()
    {
        // decision 449: with the endpoint and p256dh beside it, a plain auth secret in a dump would let anyone push in the app's name
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var phone = new Device();
        await r.SubscribeAsync(r.Ann, phone);
        Assert.True(await r.Db.ScalarAsync<bool>("select auth is null and auth_sealed is not null from push_subscriptions where user_id = $1", r.Ann.Id));      // nothing plain
        var sealedAuth = await r.Db.ScalarAsync<byte[]>("select auth_sealed from push_subscriptions where user_id = $1", r.Ann.Id);
        Assert.DoesNotContain(Convert.ToBase64String(phone.Auth), System.Text.Encoding.Latin1.GetString(sealedAuth));
        Assert.Equal(phone.Auth, (await r.Store.SubscriptionsAsync(r.Ann.Id, ct)).Single().Auth);            // the sender still gets it
        // a row from before: read as it is, then sealed once by the start
        var old = new Device();
        await r.Db.ExecAsync("insert into push_subscriptions (user_id, endpoint, p256dh, auth, label) values ($1, 'https://push.example.test/old', $2, $3, 'Old phone')", r.Bob.Id, old.Public, old.Auth);
        Assert.Equal(old.Auth, (await r.Store.SubscriptionsAsync(r.Bob.Id, ct)).Single().Auth);
        Assert.Equal(1, await r.Store.SealOldAsync(ct));
        Assert.Equal(0, await r.Store.SealOldAsync(ct));
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from push_subscriptions where auth is not null"));
        Assert.Equal(old.Auth, (await r.Store.SubscriptionsAsync(r.Bob.Id, ct)).Single().Auth);
    }

    [Fact]
    public async Task The_private_key_of_the_app_is_made_once_and_stored_sealed()
    {
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(0, await Count(r.Db, "select count(*) from push_vapid"));
        var (priv, pub) = await r.Store.VapidAsync(ct);
        var again = await r.Store.VapidAsync(ct);
        Assert.Equal(pub, again.Public);                                                                   // one pair for the app
        Assert.Equal(priv, again.Private);
        Assert.True(WebPush.IsPublicKey(pub));
        Assert.Equal(1, await Count(r.Db, "select count(*) from push_vapid"));

        var sealedKey = await r.Db.ScalarAsync<byte[]>("select private_sealed from push_vapid");
        Assert.DoesNotContain(WebPush.B64(priv), Encoding.UTF8.GetString(sealedKey));
        Assert.DoesNotContain(Convert.ToBase64String(priv), Encoding.UTF8.GetString(sealedKey));
        Assert.True(sealedKey.AsSpan().IndexOf(priv) < 0);                                                 // not the raw key, not the text of it
        // sealed with the secret key: another key cannot open it
        Assert.Null(new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))).Decrypt(sealedKey, new Guid("6a756c6f-7300-4000-8000-707573680001")));
        // and bound to its place: it does not open with another id
        Assert.Null(new SecretBox(TestKeys.Key).Decrypt(sealedKey, Guid.NewGuid()));
    }

    // ---- the sending ----

    private static PushSender Sender(Rig r, FakePushService fake, out PushStore store)
    {
        store = r.Store;
        return new PushSender(store, new PushHttp(new HttpClient(fake)), r.Kit.App.Services.GetRequiredService<PasskeySite>(), r.Kit.Accounts.Clock, NullLogger<PushSender>.Instance) { Wait = (_, _) => Task.CompletedTask };
    }

    [Fact]
    public async Task A_dead_subscription_is_removed_on_404_and_410_and_kept_on_other_faults_which_are_tried_again_at_most_twice()
    {
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var payload = PushPayload.Build("Title", "Body", "/", "n1");
        var gone = new Device(); var missing = new Device(); var bad = new Device(); var flaky = new Device(); var down = new Device();
        foreach (var d in new[] { gone, missing, bad, flaky, down }) await r.SubscribeAsync(r.Ann, d);
        // in the order of the subscriptions: 410, 404, 400 (once, no retry), 503 then 201 (a retry), 503 three times (given up)
        var fake = new FakePushService(410, 404, 400, 503, 201, 503, 503, 503);
        var outcome = await Sender(r, fake, out _).SendAsync(r.Ann.Id, payload, "normal", ct);

        Assert.Equal((1, 2, 2, 5), (outcome.Sent, outcome.Failed, outcome.Removed, outcome.Devices));
        Assert.Equal(8, fake.Calls.Count);                                                                   // 1 + 1 + 1 + 2 + 3
        var left = (await r.ListAsync(r.Ann)).Select(s => s.Endpoint).ToHashSet();
        Assert.DoesNotContain(gone.Endpoint, left);                                                          // 410: gone
        Assert.DoesNotContain(missing.Endpoint, left);                                                       // 404: gone
        Assert.Contains(bad.Endpoint, left);                                                                 // 400: the request's fault, kept
        Assert.Contains(flaky.Endpoint, left);
        Assert.Contains(down.Endpoint, left);                                                                // the service is down: kept for the next time
        Assert.True(await r.Db.ScalarAsync<bool>("select last_ok is not null from push_subscriptions where endpoint = $1", flaky.Endpoint));
        Assert.False(await r.Db.ScalarAsync<bool>("select last_ok is not null from push_subscriptions where endpoint = $1", down.Endpoint));
    }

    [Fact]
    public async Task A_stored_endpoint_that_is_not_allowed_is_never_called_and_is_removed()
    {
        await using var r = await Rig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var d = new Device();
        // a row that got round the check of the door (an old one, an edit of the database): the sender checks again, before it connects
        foreach (var bad in new[] { "http://push.example.test/x", "https|//169_254_169_254/latest/meta-data", "https://localhost/x", "https|//user:pw@push.example.test/x", "https://push.example.test:8443/x" })
            await r.Db.ExecAsync("insert into push_subscriptions (user_id, endpoint, p256dh, auth, label) values ($1, $2, $3, $4, 'x')", r.Ann.Id, WebPushTests.Dotted(bad), d.Public, d.Auth);
        var fake = new FakePushService();
        var outcome = await Sender(r, fake, out _).SendAsync(r.Ann.Id, PushPayload.Build("T", "B", null, "n1"), "low", ct);
        Assert.Empty(fake.Calls);                                                                            // not one request left the server
        Assert.Equal((0, 0, 5, 5), (outcome.Sent, outcome.Failed, outcome.Removed, outcome.Devices));
        Assert.Empty(await r.ListAsync(r.Ann));
    }

    [Fact]
    public async Task A_notification_goes_to_every_device_of_that_person_encrypted_signed_and_with_a_ttl_and_an_urgency_by_its_level()
    {
        await using var r = await Rig.CreateAsync();
        var phone = new Device(); var tablet = new Device(); var other = new Device();
        await r.SubscribeAsync(r.Ann, phone); await r.SubscribeAsync(r.Ann, tablet); await r.SubscribeAsync(r.Bob, other);
        await r.NotifyAsync(r.Ann, "Disk nearly full", "94 % used", "/settings", "danger");
        await r.IdleAsync();

        Assert.Equal(new[] { phone.Endpoint, tablet.Endpoint }.Order(), r.Fake.Calls.Select(c => c.Url.ToString()).Order());          // Ann's two devices, not Bob's
        var call = r.Fake.Calls.Single(c => c.Url.ToString() == phone.Endpoint);
        Assert.Equal("aes128gcm", call.Encoding);
        Assert.Equal("43200", call.Ttl);
        Assert.Equal("high", call.Urgency);                                                                  // a danger wakes the phone
        Assert.StartsWith("vapid t=", call.Authorization);
        Assert.DoesNotContain("Disk", Encoding.UTF8.GetString(call.Body));                                   // the push service sees no text
        var message = JsonDocument.Parse(WebPushTests.Decrypt(call.Body, phone.Private, phone.Public, phone.Auth)).RootElement;
        Assert.Equal("Disk nearly full", message.GetProperty("t").GetString());
        Assert.Equal("94 % used", message.GetProperty("b").GetString());
        Assert.Equal("/settings", message.GetProperty("u").GetString());

        // the token is for the origin of the service and names the app's address as its subject; it verifies with the public key of the app
        var jwt = Regex.Match(call.Authorization, @"t=([^,]+), k=(.+)$");
        var parts = jwt.Groups[1].Value.Split('.');
        var claims = JsonDocument.Parse(WebPush.FromB64(parts[1])!).RootElement;
        Assert.Equal("https://push.example.test", claims.GetProperty("aud").GetString());
        Assert.Equal(Site, claims.GetProperty("sub").GetString());
        var (_, pub) = await r.Store.VapidAsync(TestContext.Current.CancellationToken);
        Assert.Equal(WebPush.B64(pub), jwt.Groups[2].Value);
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = pub[1..33], Y = pub[33..65] } });
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), WebPush.FromB64(parts[2])!, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var before = r.Fake.Calls.Count;
        await r.NotifyAsync(r.Bob, "Backup finished", "", null, "ok");
        await r.IdleAsync();
        Assert.Equal(other.Endpoint, r.Fake.Calls[before].Url.ToString());
        Assert.Equal("low", r.Fake.Calls[before].Urgency);
    }

    [Fact]
    public async Task A_failing_push_service_never_fails_the_notification_nor_holds_up_the_write()
    {
        await using var r = await Rig.CreateAsync();
        await r.SubscribeAsync(r.Ann, new Device());

        // the service holds its answer back: the call that told the person returns at once, the notification is stored
        r.Fake.Hold = new TaskCompletionSource();
        var sent = r.NotifyAsync(r.Ann);
        Assert.Same(sent, await Task.WhenAny(sent, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)));
        await sent;
        Assert.Equal(1, await Count(r.Db, "select count(*) from notifications where user_id = $1", r.Ann.Id));
        r.Fake.Hold.SetResult();
        await r.IdleAsync();

        // the connection fails: still no fault for the sender, and the next notification is delivered as usual
        r.Fake.Hold = null; r.Fake.Fails = true;
        await r.NotifyAsync(r.Ann);
        await r.IdleAsync();
        Assert.Equal(2, await Count(r.Db, "select count(*) from notifications where user_id = $1", r.Ann.Id));
        r.Fake.Fails = false;
        var before = r.Fake.Calls.Count;
        await r.NotifyAsync(r.Ann);
        await r.IdleAsync();
        Assert.True(r.Fake.Calls.Count > before);
    }

    [Fact]
    public async Task The_push_is_registered_as_a_sink_of_the_notifications_and_a_notification_is_stored_with_it()
    {
        // the seam of decision 399: the push is one sink among others (the failing of a sink is tested with the notifications)
        await using var db = await TestDb.CreateAsync();
        await using var kit = await StartAppKit.StartAsync(db, configure: b => b.Services.AddSingleton(new PushHttp(new HttpClient(new FakePushService()))));
        var ann = await kit.AddPersonAsync("Test Ann", "member", "en");
        var notifier = kit.App.Services.GetRequiredService<Notifier>();
        Assert.Contains(kit.App.Services.GetServices<INotificationSink>(), s => s is PushSink);
        await notifier.SendAsync(ann.Id, new NotificationDraft("x", "Hello"), TestContext.Current.CancellationToken);
        Assert.Equal(1, await Count(db, "select count(*) from notifications where user_id = $1", ann.Id));
    }

    [Fact]
    public async Task Without_an_address_of_the_app_nothing_is_queued_or_sent()
    {
        await using var r = await Rig.CreateAsync(address: null);
        await r.SubscribeAsync(r.Ann, new Device());
        await r.NotifyAsync(r.Ann);
        await r.IdleAsync();
        Assert.Empty(r.Fake.Calls);
        Assert.Equal(1, await Count(r.Db, "select count(*) from notifications"));                // it is in the bell
    }

    [Fact]
    public async Task A_person_gets_at_most_sixty_messages_an_hour_and_the_rest_stays_in_the_bell()
    {
        await using var r = await Rig.CreateAsync();
        await r.SubscribeAsync(r.Ann, new Device());
        for (var i = 0; i < PushDispatcher.PerPersonPerHour + 5; i++)
            await r.Notifier.SendAsync(r.Ann.Id, new NotificationDraft("spam", "Message " + i, Key: "k" + i), TestContext.Current.CancellationToken);
        await r.IdleAsync();
        Assert.Equal(PushDispatcher.PerPersonPerHour, r.Fake.Calls.Count);
        Assert.Equal(PushDispatcher.PerPersonPerHour + 5, await Count(r.Db, "select count(*) from notifications"));
        r.Kit.Accounts.Clock.Advance(TimeSpan.FromHours(1));                                                // the next hour starts again
        await r.NotifyAsync(r.Ann);
        await r.IdleAsync();
        Assert.Equal(PushDispatcher.PerPersonPerHour + 1, r.Fake.Calls.Count);
    }

    [Fact]
    public void The_payload_stays_below_the_limit_names_only_a_path_of_this_server_and_the_urgency_follows_the_level()
    {
        var huge = new string('ä', 5000) + "\u0001\"\\";
        var bytes = PushPayload.Build(huge, huge, "/settings?a=1", "n7");
        Assert.True(bytes.Length <= WebPush.MaxPayload, bytes.Length.ToString());
        var m = JsonDocument.Parse(bytes).RootElement;
        Assert.Equal(1, m.GetProperty("v").GetInt32());
        Assert.Equal("/settings?a=1", m.GetProperty("u").GetString());
        Assert.Equal("n7", m.GetProperty("g").GetString());
        Assert.True(m.GetProperty("t").GetString()!.Length <= PushPayload.TitleMax);
        Assert.True(m.GetProperty("b").GetString()!.Length <= PushPayload.BodyMax);
        // a link to another origin is left out: the worker follows only links of this site
        foreach (var link in new[] { "https://example.com/x", "//example.com/x", "javascript:alert(1)", "http://example.com", "\\\\example.com", null })
            Assert.Null(JsonDocument.Parse(PushPayload.Build("T", "B", link, "n1")).RootElement.GetProperty("u").GetString());
        Assert.Equal(["high", "normal", "low", "low"], new[] { "danger", "warn", "ok", "info" }.Select(PushPayload.Urgency));
    }

    // ---- the doors ----

    [Fact]
    public async Task The_doors_want_the_own_origin_the_script_header_and_a_session_before_they_do_anything()
    {
        await using var r = await Rig.CreateAsync();
        var d = new Device();
        foreach (var path in new[] { Key, Subscribe, Unsubscribe })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Send(path, d.Json())).StatusCode);                                                        // no session
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(path, d.Json(), r.Ann.Token, scriptHeader: false))).StatusCode);   // no header: a foreign page cannot send it
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(path, d.Json(), r.Ann.Token, origin: "https://evil.example"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await r.Kit.Client.SendAsync(r.Req(path, d.Json(), r.Ann.Token, origin: null))).StatusCode);
        }
        Assert.Empty(await r.ListAsync(r.Ann));
        Assert.Equal(0, await Count(r.Db, "select count(*) from push_vapid"));                                                                 // not even the key pair was made
        // a GET is no door
        Assert.NotEqual(HttpStatusCode.OK, (await r.Kit.Client.SendAsync(r.Kit.Get(Key, r.Ann.Token))).StatusCode);
    }

    [Fact]
    public async Task The_key_door_gives_the_public_key_and_never_the_private_one()
    {
        await using var r = await Rig.CreateAsync();
        var response = await r.Send(Key, null, r.Ann);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var (priv, pub) = await r.Store.VapidAsync(TestContext.Current.CancellationToken);
        Assert.Equal(WebPush.B64(pub), JsonDocument.Parse(text).RootElement.GetProperty("key").GetString());
        Assert.DoesNotContain(WebPush.B64(priv), text);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Without_an_address_of_the_app_every_door_says_503_and_nothing_is_stored()
    {
        await using var r = await Rig.CreateAsync(address: null);
        var d = new Device();
        foreach (var path in new[] { Key, Subscribe })
        {
            var response = await r.Send(path, d.Json(), r.Ann);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("push.unavailable", (await Rig.Json(response)).GetProperty("error").GetString());
        }
        Assert.Equal(0, await Count(r.Db, "select count(*) from push_subscriptions"));
        Assert.Equal(0, await Count(r.Db, "select count(*) from push_vapid"));
    }

    [Theory]
    [InlineData("http://push.example.test/x", "endpoint")]                    // not https
    [InlineData("https://127.0.0.1/x", "endpoint")]
    [InlineData("https://[::1]/x", "endpoint")]
    [InlineData("https|//192_168_1_10/x", "endpoint")]
    [InlineData("https|//169_254_169_254/latest/meta-data", "endpoint")]
    [InlineData("https://localhost/x", "endpoint")]
    [InlineData("https://push.example.test:8443/x", "endpoint")]
    [InlineData("https|//user:pw@push.example.test/x", "endpoint")]
    [InlineData("https|//intranet/x", "endpoint")]
    [InlineData("", "endpoint")]
    public async Task Subscribe_refuses_an_endpoint_that_could_lead_into_a_private_network(string endpoint, string field)
    {
        await using var r = await Rig.CreateAsync();
        var d = new Device();
        var response = await r.Send(Subscribe, new { endpoint = WebPushTests.Dotted(endpoint), p256dh = WebPush.B64(d.Public), auth = WebPush.B64(d.Auth) }, r.Ann);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid", (await Rig.Json(response)).GetProperty("error").GetString());
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
        Assert.Empty(await r.ListAsync(r.Ann));
    }

    [Fact]
    public async Task Subscribe_refuses_keys_that_are_no_point_on_the_curve_or_the_wrong_length_and_a_body_that_is_not_an_object()
    {
        await using var r = await Rig.CreateAsync();
        var d = new Device();
        var wrong = new[]
        {
            new { endpoint = d.Endpoint, p256dh = WebPush.B64(new byte[65]), auth = WebPush.B64(d.Auth) },                    // 65 zero bytes: no point
            new { endpoint = d.Endpoint, p256dh = WebPush.B64(d.Public[..64]), auth = WebPush.B64(d.Auth) },                  // too short
            new { endpoint = d.Endpoint, p256dh = WebPush.B64(d.Public), auth = WebPush.B64(d.Auth[..15]) },                  // auth of 15 bytes
            new { endpoint = d.Endpoint, p256dh = "!!not base64!!", auth = WebPush.B64(d.Auth) },
        };
        foreach (var body in wrong) Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(Subscribe, body, r.Ann)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Send(Subscribe, new { }, r.Ann)).StatusCode);
        var notObject = r.Req(Subscribe, new { }, r.Ann.Token);
        notObject.Content = new StringContent("[1,2]", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Kit.Client.SendAsync(notObject)).StatusCode);
        var huge = r.Req(Subscribe, new { endpoint = d.Endpoint, p256dh = new string('A', 10_000), auth = "x" }, r.Ann.Token);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await r.Kit.Client.SendAsync(huge)).StatusCode);
        Assert.Empty(await r.ListAsync(r.Ann));
    }

    [Fact]
    public async Task A_person_subscribes_and_unsubscribes_their_own_device_through_the_doors_and_the_history_says_so_without_the_endpoint()
    {
        await using var r = await Rig.CreateAsync();
        var d = new Device();
        var made = await r.Send(Subscribe, d.Json(), r.Ann);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.True((await Rig.Json(made)).GetProperty("created").GetBoolean());
        Assert.Equal(d.Endpoint, Assert.Single(await r.ListAsync(r.Ann)).Endpoint);
        Assert.False((await Rig.Json(await r.Send(Subscribe, d.Json(), r.Ann))).GetProperty("created").GetBoolean());    // the same device again: updated

        // Bob cannot take Ann's device, and cannot remove it by sending its endpoint (it is "not found" for him)
        var taken = await r.Send(Subscribe, d.Json(), r.Bob);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("push.taken", (await Rig.Json(taken)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await r.Send(Unsubscribe, new { endpoint = d.Endpoint }, r.Bob)).StatusCode);
        Assert.Single(await r.ListAsync(r.Ann));

        Assert.Equal(HttpStatusCode.OK, (await r.Send(Unsubscribe, new { endpoint = d.Endpoint }, r.Ann)).StatusCode);
        Assert.Empty(await r.ListAsync(r.Ann));
        Assert.Equal(HttpStatusCode.NotFound, (await r.Send(Unsubscribe, new { endpoint = d.Endpoint }, r.Ann)).StatusCode);

        var history = await r.Db.ScalarAsync<string>("select string_agg(event || ' ' || coalesce(detail, ''), '|' order by id) from account_audit where event like 'push.%'");
        Assert.Contains("push.added", history);
        Assert.Contains("push.removed", history);
        Assert.DoesNotContain("push.example.test", history);                                                             // never the endpoint
        Assert.DoesNotContain(WebPush.B64(d.Auth), history);
    }

    [Fact]
    public async Task The_eleventh_device_of_a_person_is_refused_with_its_own_code()
    {
        await using var r = await Rig.CreateAsync();
        for (var i = 0; i < PushStore.MaxPerPerson; i++) Assert.Equal(HttpStatusCode.OK, (await r.Send(Subscribe, new Device().Json(), r.Ann)).StatusCode);
        var over = await r.Send(Subscribe, new Device().Json(), r.Ann);
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Equal("push.limit", (await Rig.Json(over)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_doors_are_throttled_per_address()
    {
        await using var r = await Rig.CreateAsync();
        HttpStatusCode last = default;
        for (var i = 0; i < 31; i++) last = (await r.Send(Key, null, r.Ann)).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    // ---- the card on the account page ----

    [Fact]
    public async Task The_account_page_has_the_switch_hidden_until_script_and_lists_only_the_own_devices_with_a_form_to_remove_each()
    {
        await using var r = await Rig.CreateAsync();
        var (_, annId) = await r.SubscribeAsync(r.Ann, new Device());
        await r.SubscribeAsync(r.Bob, new Device());
        var page = (await r.Kit.VisitAsync("/account", r.Ann)).Html;
        Assert.Contains("Push to the phone", page);
        Assert.Matches(@"<b-push [^>]*class=""push""", page);
        Assert.Matches(@"<label class=""switch reverse"" hidden>", page);                       // not shown without script (PAGE-01)
        Assert.Contains("Push on this device", page);
        Assert.Contains($"href=\"/account/push/{annId}/remove\"", page);                         // the way to remove works without script
        Assert.Single(Regex.Matches(page, @"/account/push/[0-9a-f-]{36}/remove"));               // Bob's device is not in Ann's list
        Assert.DoesNotContain("push.example.test", page);                                        // no endpoint, no key
        Assert.Contains("data-key=\"/api/push/key\"", page);
        Assert.Contains("Push.js", page);                                                        // the one script of the switch, linked because the page used the part
        // the other pages carry no script of it
        Assert.DoesNotContain("Push.js", (await r.Kit.VisitAsync("/notifications", r.Ann)).Html);
    }

    [Fact]
    public async Task A_person_of_no_device_and_an_app_without_address_gets_no_card_and_one_with_devices_is_told()
    {
        await using var none = await Rig.CreateAsync(address: null);
        Assert.DoesNotContain("Push to the phone", (await none.Kit.VisitAsync("/account", none.Ann)).Html);
        // devices from before the address was removed: listed (so they can be removed), the switch is not written, the card says what is missing
        await none.Db.ExecAsync("insert into push_subscriptions (user_id, endpoint, p256dh, auth, label) values ($1, 'https://push.example.test/x', $2, $3, 'Old phone')", none.Ann.Id, new Device().Public, new byte[16]);
        var page = (await none.Kit.VisitAsync("/account", none.Ann)).Html;
        Assert.Contains("Old phone", page);
        Assert.DoesNotContain("<b-push", page);
        Assert.Contains("Push needs the address of this app", page);
    }

    [Fact]
    public async Task An_app_with_a_worker_of_its_own_gets_no_switch_because_that_worker_would_have_to_handle_the_push()
    {
        var root = Directory.CreateTempSubdirectory("base-webroot-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "sw.js"), "// the app's own worker");
            await using var r = await Rig.CreateAsync(webRoot: root.FullName);
            Assert.DoesNotContain("<b-push", (await r.Kit.VisitAsync("/account", r.Ann)).Html);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Removing_a_device_is_a_question_page_that_works_without_script_and_another_persons_device_is_a_404()
    {
        await using var r = await Rig.CreateAsync();
        var (_, annId) = await r.SubscribeAsync(r.Ann, new Device());
        var (_, bobId) = await r.SubscribeAsync(r.Bob, new Device());

        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync($"/account/push/{bobId}/remove", r.Ann)).Response.StatusCode);               // Bob's id for Ann: as if it did not exist
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.SendFormAsync($"/account/push/{bobId}/remove", r.Ann)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Kit.VisitAsync($"/account/push/{Guid.NewGuid()}/remove", r.Ann)).Response.StatusCode);
        Assert.Single(await r.ListAsync(r.Bob));

        var question = await r.Kit.VisitAsync($"/account/push/{annId}/remove", r.Ann);
        Assert.Equal(HttpStatusCode.OK, question.Response.StatusCode);
        Assert.Contains("Remove this device?", question.Html);
        Assert.Contains("Phone", question.Html);
        var done = await r.Kit.SendFormAsync($"/account/push/{annId}/remove", r.Ann);
        Assert.Equal(HttpStatusCode.SeeOther, done.Response.StatusCode);
        Assert.Equal("/account", StartAppKit.Location(done.Response).Split('?')[0]);
        Assert.Empty(await r.ListAsync(r.Ann));
        Assert.Single(await r.ListAsync(r.Bob));
        // a form without the token of the session is refused (SEC-04), the device stays
        var (_, again) = await r.SubscribeAsync(r.Ann, new Device());
        var bare = await r.Kit.Client.SendAsync(r.Kit.Post($"/account/push/{again}/remove", r.Ann, formToken: null, []));
        Assert.Equal(HttpStatusCode.Forbidden, bare.StatusCode);
        Assert.Single(await r.ListAsync(r.Ann));
    }

    // ---- the worker ----

    private static async Task<string> WorkerAsync()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        return await kit.Client.GetStringAsync("/sw.js", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_worker_made_by_the_base_shows_every_push_and_opens_only_links_of_this_site()
    {
        var worker = await WorkerAsync();
        Assert.Contains("self.addEventListener('push'", worker);
        Assert.Contains("self.addEventListener('notificationclick'", worker);
        Assert.Contains("showNotification(", worker);                                                      // every push shows one (a browser wants it)
        Assert.Contains("x.origin === self.location.origin ? x.pathname + x.search + x.hash : LIST", worker);    // the link is followed only on this origin
        Assert.Contains("const APP = \"Start App\";", worker);                                              // the name of the app, as JSON text
        Assert.DoesNotContain("/api", worker);                                                              // the worker still names no door and keeps no answer of the API (SEC-08)
        Assert.Single(Regex.Matches(worker, @"\.put\("));                                         // and still writes the cache in one place only
        Assert.DoesNotContain("importScripts", worker);
    }

    [Fact]
    public async Task The_worker_runs_in_node_a_message_becomes_plain_text_and_a_link_to_another_origin_goes_to_the_list()
    {
        var node = new[] { "/usr/bin/node", "/usr/local/bin/node" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "node is not installed here; the worker's text is still checked by the test beside this one");
        var dir = Directory.CreateTempSubdirectory("base-sw-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "sw.js"), await WorkerAsync());
            File.WriteAllText(Path.Combine(dir.FullName, "run.cjs"), Harness);
            var cases = new object?[]
            {
                new { t = "Disk nearly full", b = "94 % used", u = "/settings?a=1#x", g = "n1" },               // 0: a plain one
                new { t = "Hi", b = "x", u = "https://evil.example/phish", g = "n2" },                        // 1: another origin
                new { t = "Hi", b = "x", u = "//evil.example/phish", g = "n3" },                              // 2: protocol-relative
                new { t = "Hi", b = "x", u = "javascript:alert(1)", g = "n4" },                               // 3: a script address
                new { t = "Hi", b = "x", u = "\\\\evil.example\\x", g = "n5" },                               // 4: backslashes, which a URL reads as slashes
                new { t = "A\u202Eb\u200Bc\u0007d", b = "line\r\nbreak\u2028here", g = "n6" },                 // 5: bidi, zero width and control characters
                new { t = new string('x', 500), b = new string('y', 900), g = new string('z', 200) },         // 6: long
                new { b = "no title", u = "/a" },                                                             // 7: no title: the name of the app
                "NOT-JSON",                                                                                   // 8: the data is no JSON
                null,                                                                                         // 9: no data at all
                new { t = "In a window", u = "/open" },                                                       // 10: with an open window of this site
            };
            var json = JsonSerializer.Serialize(cases);
            var start = new System.Diagnostics.ProcessStartInfo(node!, [Path.Combine(dir.FullName, "run.cjs"), Path.Combine(dir.FullName, "sw.js"), json]) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var proc = System.Diagnostics.Process.Start(start)!;
            var output = await proc.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await proc.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await proc.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(proc.ExitCode == 0, error);
            var r = JsonDocument.Parse(output).RootElement;
            string Field(int i, string name) => r[i].GetProperty(name).GetString()!;

            Assert.Equal(("Disk nearly full", "94 % used", "n1", "/settings?a=1#x"), (Field(0, "title"), Field(0, "body"), Field(0, "tag"), Field(0, "url")));
            Assert.Equal("/settings?a=1#x", Field(0, "opened"));                                            // a click with no window open opens one at the link
            foreach (var i in new[] { 1, 2, 3, 4 }) { Assert.Equal("/notifications", Field(i, "url")); Assert.Equal("/notifications", Field(i, "opened")); }
            Assert.Equal("A b c d", Field(5, "title"));                                                     // nothing invisible, nothing that reorders
            Assert.Equal("line break here", Field(5, "body"));
            Assert.Equal((100, 300, 60), (Field(6, "title").Length, Field(6, "body").Length, Field(6, "tag").Length));
            Assert.Equal("Start App", Field(7, "title"));
            Assert.Equal("/a", Field(7, "url"));
            foreach (var i in new[] { 8, 9 }) { Assert.Equal("Start App", Field(i, "title")); Assert.Equal("/notifications", Field(i, "url")); }   // always a notification, never a silent push
            Assert.Equal(["/open"], r[10].GetProperty("navigated").EnumerateArray().Select(e => e.GetString()));   // an open window of this site is brought forward and sent there
            Assert.Equal(JsonValueKind.Null, r[10].GetProperty("opened").ValueKind);
        }
        finally { dir.Delete(recursive: true); }
    }

    /// <summary>Runs the worker the base made in a bare sandbox: pushes in, notifications out, then a click on each (with no window open, and for the last case with one of this site).</summary>
    private const string Harness = """
        const fs = require('fs'), vm = require('vm');
        const code = fs.readFileSync(process.argv[2], 'utf8');
        const cases = JSON.parse(process.argv[3]);
        const origin = 'https://app.example.test';
        (async () => {
          const results = [];
          for (let i = 0; i < cases.length; i++) {
            const listeners = {}, shown = [], opened = [], navigated = [];
            const windows = i === cases.length - 1 ? [{ url: origin + '/', focus: async function () { return this; }, navigate: async (u) => { navigated.push(u); } }] : [];
            const self = {
              location: { origin }, skipWaiting() {},
              addEventListener: (type, fn) => { listeners[type] = fn; },
              registration: { showNotification: (title, o) => { shown.push({ title, o }); return Promise.resolve(); } },
              clients: { matchAll: async () => windows, openWindow: async (u) => { opened.push(u); }, claim: async () => {} },
            };
            vm.runInNewContext(code, { self, caches: { open: async () => ({}), keys: async () => [], match: async () => undefined }, fetch: async () => ({}), Request: class {}, Response: { error() {} }, URL, Promise });
            const pending = [];
            const raw = cases[i];
            const data = raw === null ? null : { json: () => { if (raw === 'NOT-JSON') throw new SyntaxError('no'); return raw; } };
            listeners.push({ data, waitUntil: (p) => pending.push(p) });
            await Promise.all(pending);
            const n = shown[0];
            let closed = false;
            const clicks = [];
            listeners.notificationclick({ notification: { close: () => { closed = true; }, data: n.o.data }, waitUntil: (p) => clicks.push(p) });
            await Promise.all(clicks);
            results.push({ title: n.title, body: n.o.body, tag: n.o.tag, url: n.o.data.u, opened: opened[0] ?? null, navigated, closed });
          }
          process.stdout.write(JSON.stringify(results));
        })().catch((e) => { console.error(e.stack); process.exit(1); });
        """;
}
